/*
 * Copyright 2026 Julien Bombled
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Heimdall.Core.Terminal;
using Microsoft.Win32.SafeHandles;

namespace Heimdall.Terminal.ConPty;

/// <summary>
/// Terminal session backed by the Windows Pseudo Console (ConPTY) API.
/// Manages the full lifecycle: pipe creation, pseudo console allocation,
/// process launch, async output reading, resize, and cleanup.
/// </summary>
public sealed class ConPtySession : ITerminalSession
{
    /// <summary>Buffer size for both the pipe FileStreams and the read loop.</summary>
    private const int PipeBufferBytes = 4096;

    /// <summary>Exit code reported for a child this session terminated itself.</summary>
    private const uint KillExitCode = 1;

    /// <summary>How long the read loop lets a child finalize before reading its exit code.</summary>
    private const uint ExitFinalizeWaitMilliseconds = 1000;

    /// <summary>
    /// Reported when the exit code could not be established. A failed query is not an exit
    /// code, and reporting one would make the terminal announce an end that never happened.
    /// </summary>
    private const int UnknownExitCode = -1;

    /// <summary>
    /// Failure bound on the whole wait in <see cref="Dispose"/>: the console close and both
    /// lifecycle threads together.
    /// </summary>
    private static readonly TimeSpan TeardownTimeout = TimeSpan.FromMilliseconds(500);

    private SafePseudoConsoleHandle? _pseudoConsole;
    private SafeProcessHandle? _processHandle;
    private IntPtr _attrList;
    private int _processId;

    // Pipe endpoints owned by this session:
    // - _pipeInputRead / _pipeOutputWrite are the child-side ends handed to ConPTY. The
    //   pseudo console duplicates them, so our copies are released as soon as it exists;
    //   these fields only carry them far enough for the failure path to clean up.
    // - _pipeInputWrite / _pipeOutputRead own parent-side pipe handles until
    //   FileStream construction succeeds and takes ownership.
    // - _outputReader / _inputWriter are the parent-side FileStreams.
    private SafeFileHandle? _pipeInputRead;
    private SafeFileHandle? _pipeInputWrite;
    private SafeFileHandle? _pipeOutputRead;
    private SafeFileHandle? _pipeOutputWrite;
    private FileStream? _outputReader;
    private FileStream? _inputWriter;

    // Dedicated threads, not pool work items: the output pipe is synchronous, so its read
    // blocks for the whole session, and the exit watch blocks on an infinite wait. Two pool
    // threads parked per open shell is a starvation source this codebase already pays for.
    private Thread? _readLoop;
    private Thread? _exitWatchLoop;

    private volatile bool _disposed;
    private readonly object _disposeLock = new();
    private readonly object _processExitedLock = new();
    private Action<int>? _processExited;
    private bool _processExitedRaised;
    private int _processExitCode;

    // A ConPTY child writes its prompt/banner within milliseconds of launch, before the terminal
    // view subscribes to DataReceived: the gate keeps those bytes for the first subscriber, as an
    // unbroken prefix of the stream, and serializes the replay with the read loop's deliveries.
    private readonly OutputReplayGate _output = new(nameof(ConPtySession));

    /// <summary>
    /// Completes once the bootstrap buffer holds output; lets tests observe that state
    /// instead of waiting a fixed delay.
    /// </summary>
    internal Task BootstrapOutputBuffered => _output.FirstChunkBuffered;

    /// <inheritdoc />
    public event Action<ReadOnlyMemory<byte>>? DataReceived
    {
        add => _output.AddMemory(value);
        remove => _output.RemoveMemory(value);
    }

    /// <inheritdoc />
    public event Action<int>? ProcessExited
    {
        add
        {
            if (value is null)
            {
                return;
            }

            bool invokeImmediately;
            int exitCode;
            lock (_processExitedLock)
            {
                invokeImmediately = _processExitedRaised;
                exitCode = _processExitCode;
                if (!invokeImmediately)
                {
                    _processExited += value;
                }
            }

            if (invokeImmediately)
            {
                SafeInvokeProcessExitedHandler(value, exitCode);
            }
        }
        remove
        {
            if (value is null)
            {
                return;
            }

            lock (_processExitedLock)
            {
                _processExited -= value;
            }
        }
    }

    /// <inheritdoc />
    public bool IsRunning
    {
        get
        {
            SafeProcessHandle? handle = _processHandle;
            if (_disposed || handle is null || handle.IsInvalid)
                return false;

            try
            {
                // A failed query is not evidence of an exit. Reporting "not running" for it
                // made a transient failure indistinguishable from the shell ending.
                return !NativeMethods.GetExitCodeProcess(handle, out uint exitCode)
                    || exitCode == NativeMethods.STILL_ACTIVE;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
    }

    /// <inheritdoc />
    public int? ProcessId => _disposed ? null : _processId == 0 ? null : _processId;

    /// <inheritdoc />
    public Dictionary<string, string>? EnvironmentVariables { get; set; }

    /// <summary>
    /// Returns true if the ConPTY API is available on this Windows version
    /// (Windows 10 1809+ / Windows Server 2019+).
    /// </summary>
    public static bool IsAvailable
    {
        get
        {
            try
            {
                IntPtr module = NativeMethods.GetModuleHandleW("kernel32.dll");
                if (module == IntPtr.Zero)
                    return false;
                return NativeMethods.GetProcAddress(module, "CreatePseudoConsole") != IntPtr.Zero;
            }
            catch (Exception ex)
            {
                Heimdall.Core.Logging.FileLogger.Warn("[ConPtySession] IsAvailable check", ex);
                return false;
            }
        }
    }

    /// <inheritdoc />
    public Task StartAsync(
        string executable,
        string arguments,
        int columns = 80,
        int rows = 24,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        if (_processHandle is not null)
            throw new InvalidOperationException("Session already started. Dispose and create a new instance.");

        cancellationToken.ThrowIfCancellationRequested();

        CreatePipes(out SafeFileHandle inputRead, out SafeFileHandle inputWrite,
                    out SafeFileHandle outputRead, out SafeFileHandle outputWrite);

        // Keep all handles owned from this point; parent-side ownership is
        // transferred to FileStream after pseudo console setup succeeds.
        _pipeInputRead = inputRead;
        _pipeInputWrite = inputWrite;
        _pipeOutputRead = outputRead;
        _pipeOutputWrite = outputWrite;

        try
        {
            CreatePseudoConsole(columns, rows, inputRead, outputWrite);

            // Release our copies of the child-side ends now that the pseudo console owns
            // duplicates. Holding the output write end kept a writer on the pipe alive for
            // the session's whole life, so the read loop could never see EOF and could only
            // ever end at Dispose.
            _pipeInputRead = null;
            inputRead.Dispose();
            _pipeOutputWrite = null;
            outputWrite.Dispose();

            SetupProcessAttributeList();

            // Wrap parent-side pipe ends in FileStreams for managed I/O.
            _inputWriter = new FileStream(inputWrite, FileAccess.Write, PipeBufferBytes);
            _pipeInputWrite = null;
            _outputReader = new FileStream(outputRead, FileAccess.Read, PipeBufferBytes);
            _pipeOutputRead = null;

            LaunchProcess(executable, arguments, workingDirectory);
            StartExitWatchLoop();
            StartReadLoop();
        }
        catch
        {
            Dispose();
            throw;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Write(ReadOnlySpan<byte> data)
    {
        if (_disposed || _inputWriter is null)
            return;

        try
        {
            _inputWriter.Write(data);
            _inputWriter.Flush();
        }
        catch (ObjectDisposedException) { /* Expected when session is being torn down */ }
        catch (IOException) { /* Pipe may be broken if process exited */ }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Encodes <paramref name="text"/> as UTF-8. Prefer the byte overload for
    /// escape sequences and binary payloads.
    /// </remarks>
    public void Write(string text)
    {
        if (_disposed || _inputWriter is null || string.IsNullOrEmpty(text))
            return;

        int maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        Span<byte> buffer = maxBytes <= 1024
            ? stackalloc byte[maxBytes]
            : new byte[maxBytes];

        int written = Encoding.UTF8.GetBytes(text, buffer);
        Write(buffer[..written]);
    }

    /// <inheritdoc />
    public void Resize(int columns, int rows)
    {
        if (_disposed || _pseudoConsole is null || _pseudoConsole.IsInvalid)
            return;

        NativeMethods.COORD size = new NativeMethods.COORD(
            (short)ClampDimension(columns),
            (short)ClampDimension(rows));
        int hr = NativeMethods.ResizePseudoConsole(_pseudoConsole.DangerousGetHandle(), size);
        if (hr != 0)
            Marshal.ThrowExceptionForHR(hr);
    }

    /// <inheritdoc />
    public void Kill()
    {
        if (_disposed)
            return;

        TerminateIfRunning();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Before Windows build 26100, closing a pseudo console does not return until its output
    /// pipe has been drained or closed. The read loop therefore keeps reading, and discards,
    /// until the stream ends; the console is closed away from the caller's thread; and the read
    /// end is closed when the bound expires, which releases a close still waiting on it.
    /// </remarks>
    public void Dispose()
    {
        lock (_disposeLock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        // Release any unreplayed bootstrap output; no subscriber will consume it now.
        _output.Release();

        // End the child first. The handle stays open until the lifecycle threads have been
        // joined below: the exit watch is blocked inside an infinite wait on it, and
        // terminating is what releases that wait.
        TerminateIfRunning();

        DisposeStream(ref _inputWriter);

        // Close the handles left behind if startup failed: parent-side ones before FileStream
        // construction transferred ownership, child-side ones before StartAsync released them.
        _pipeInputWrite?.Dispose();
        _pipeInputWrite = null;
        _pipeInputRead?.Dispose();
        _pipeInputRead = null;
        _pipeOutputWrite?.Dispose();
        _pipeOutputWrite = null;

        // With no read loop nothing will ever drain the pipe, so it is closed first.
        if (_readLoop is null)
        {
            CloseOutputReadEnd();
        }

        Thread? consoleClose = StartConsoleClose();

        System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
        JoinLoopThread(consoleClose, "console close", waited);
        JoinLoopThread(_readLoop, "read loop", waited);
        JoinLoopThread(_exitWatchLoop, "exit watch", waited);
        _readLoop = null;
        _exitWatchLoop = null;

        CloseOutputReadEnd();
        FreeAttributeList();

        // The SafeProcessHandle defers the close for a call still in flight, which is the
        // point of carrying one: a raw handle closed here could be reused by Windows for an
        // unrelated object while another thread still held its numeric value.
        _processHandle?.Dispose();
        _processHandle = null;

        RaiseDisposed();
    }

    /// <summary>
    /// Raised exactly once, at the end of <see cref="Dispose"/>, after the child process was
    /// terminated. The console may still be closing in the background when the wait expired.
    /// Disposal can end a session whose exit notification
    /// is never delivered, so an owner holding a temporary file for the process listens to this
    /// event as well as to <see cref="ProcessExited"/>.
    /// </summary>
    public event Action? Disposed;

    private void RaiseDisposed()
    {
        Action? subscribers = Disposed;
        if (subscribers is null)
        {
            return;
        }

        // Each subscriber in its own try: one that throws must not skip the next.
        foreach (Action subscriber in subscribers.GetInvocationList().Cast<Action>())
        {
            try
            {
                subscriber();
            }
            catch (Exception ex)
            {
                Heimdall.Core.Logging.FileLogger.Warn("[ConPtySession] Disposed subscriber", ex);
            }
        }
    }

    // ========================================================================
    // Private helpers
    // ========================================================================

    private static void CreatePipes(
        out SafeFileHandle inputRead, out SafeFileHandle inputWrite,
        out SafeFileHandle outputRead, out SafeFileHandle outputWrite)
    {
        // Non-inheritable: CreateProcessW is called with bInheritHandles = false, so marking
        // them inheritable bought nothing and leaked all four ends into every unrelated child
        // the application starts with inheritance on. One such child holding the output write
        // end keeps this session's pipe alive long after its shell has died.
        var sa = new NativeMethods.SECURITY_ATTRIBUTES
        {
            nLength = (uint)Marshal.SizeOf<NativeMethods.SECURITY_ATTRIBUTES>(),
            bInheritHandle = 0 // FALSE
        };

        if (!NativeMethods.CreatePipe(out inputRead, out inputWrite, ref sa, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create input pipe.");

        if (!NativeMethods.CreatePipe(out outputRead, out outputWrite, ref sa, 0))
        {
            inputRead.Dispose();
            inputWrite.Dispose();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create output pipe.");
        }
    }

    private void CreatePseudoConsole(
        int columns, int rows, SafeFileHandle inputRead, SafeFileHandle outputWrite)
    {
        NativeMethods.COORD size = new NativeMethods.COORD(
            (short)ClampDimension(columns),
            (short)ClampDimension(rows));
        int hr = NativeMethods.CreatePseudoConsole(size, inputRead, outputWrite, 0, out IntPtr hPC);
        if (hr != 0)
            Marshal.ThrowExceptionForHR(hr);

        _pseudoConsole = new SafePseudoConsoleHandle(hPC);
    }

    private static int ClampDimension(int value)
        => Math.Clamp(value, 1, short.MaxValue);

    private void SetupProcessAttributeList()
    {
        nint attrSize = 0;
        // First call: query required buffer size (expected to fail).
        NativeMethods.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);

        _attrList = Marshal.AllocHGlobal((int)attrSize);
        if (!NativeMethods.InitializeProcThreadAttributeList(_attrList, 1, 0, ref attrSize))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList failed.");

        if (!NativeMethods.UpdateProcThreadAttribute(
            _attrList,
            0,
            NativeMethods.PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
            _pseudoConsole!.DangerousGetHandle(),
            (nuint)IntPtr.Size,
            IntPtr.Zero,
            IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute failed.");
        }
    }

    private void LaunchProcess(string executable, string arguments, string? workingDirectory = null)
    {
        // A Windows path cannot contain a quote, so one here only ever arrives from a profile
        // trying to close the quoted program token and append its own command.
        if (executable.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Executable path must not contain a quote character.", nameof(executable));
        }

        string cmdLine = string.IsNullOrEmpty(arguments)
            ? $"\"{executable}\""
            : $"\"{executable}\" {arguments}";

        var si = new NativeMethods.STARTUPINFOEX
        {
            lpAttributeList = _attrList
        };
        si.StartupInfo.cb = (uint)Marshal.SizeOf<NativeMethods.STARTUPINFOEX>();

        // Declare the standard handles, and declare them empty. Without STARTF_USESTDHANDLES,
        // CreateProcessW propagates the parent's own standard handles into the child, and the
        // pseudo console attribute does not override them. When the parent's handles are pipes
        // rather than console handles - a redirected host, a test runner, a service - the shell
        // takes the pipes, reads end-of-file on its input and exits cleanly. That is the
        // "Local shell started ... [Session ended: Process exited with code 0]" report: the
        // session received exactly the sixteen bytes conhost emits on its own account and
        // nothing the shell wrote, because the shell was never on the other end of it.
        //
        // Measured 2026-09-20 in such a host: without the flag, four starts out of four exited
        // with code 0 after roughly 750 ms having delivered 16 bytes; with it, four out of four
        // stayed alive and delivered the full 121-byte prompt. Leaving the three handles null
        // is what makes conhost hand the child the pseudo console's own.
        si.StartupInfo.dwFlags = NativeMethods.STARTF_USESTDHANDLES;
        si.StartupInfo.hStdInput = IntPtr.Zero;
        si.StartupInfo.hStdOutput = IntPtr.Zero;
        si.StartupInfo.hStdError = IntPtr.Zero;

        uint flags = NativeMethods.EXTENDED_STARTUPINFO_PRESENT
                   | NativeMethods.CREATE_UNICODE_ENVIRONMENT;

        string? cwd = !string.IsNullOrWhiteSpace(workingDirectory) ? workingDirectory : null;

        // Build environment block with injected variables (merged with current process environment)
        IntPtr envBlock = IntPtr.Zero;
        if (EnvironmentVariables is { Count: > 0 })
        {
            envBlock = BuildEnvironmentBlock(EnvironmentVariables);
        }

        try
        {
            if (!NativeMethods.CreateProcessW(
                null, cmdLine, IntPtr.Zero, IntPtr.Zero,
                false, flags, envBlock, cwd,
                ref si, out NativeMethods.PROCESS_INFORMATION pi))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessW failed.");
            }

            _processHandle = new SafeProcessHandle(pi.hProcess, ownsHandle: true);
            _processId = (int)pi.dwProcessId;

            // Nothing resumes or waits on the primary thread, so close it here rather than
            // carry a second raw handle for the session's lifetime.
            if (pi.hThread != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(pi.hThread);
            }
        }
        finally
        {
            if (envBlock != IntPtr.Zero)
                Marshal.FreeHGlobal(envBlock);
        }
    }

    /// <summary>
    /// Builds a Unicode environment block for CreateProcessW.
    /// Merges the current process environment with the additional variables.
    /// Format: VAR1=val1\0VAR2=val2\0...\0\0
    /// </summary>
    private static IntPtr BuildEnvironmentBlock(Dictionary<string, string> additional)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Start with current process environment
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string val)
            {
                env[key] = val;
            }
        }

        // Merge additional variables (overwrite if conflict)
        foreach (var kvp in additional)
        {
            env[kvp.Key] = kvp.Value;
        }

        // Build the null-terminated Unicode block.
        // Format: KEY1=val1\0KEY2=val2\0...\0\0
        // Sort by Ordinal (strict Win32 requirement for environment blocks).
        var sb = new System.Text.StringBuilder();
        foreach (var kvp in env.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            sb.Append(kvp.Key).Append('=').Append(kvp.Value).Append('\0');
        }
        sb.Append('\0'); // Double null terminator

        // Marshal.StringToHGlobalUni stops at the first \0.
        // Must manually copy the full UTF-16 byte array including embedded nulls.
        byte[] envBytes = System.Text.Encoding.Unicode.GetBytes(sb.ToString());
        IntPtr block = Marshal.AllocHGlobal(envBytes.Length);
        Marshal.Copy(envBytes, 0, block, envBytes.Length);
        return block;
    }

    private void StartReadLoop()
    {
        FileStream reader = _outputReader!;

        _readLoop = StartLoopThread("Heimdall ConPTY read", () =>
        {
            byte[] buffer = new byte[PipeBufferBytes];
            try
            {
                // Not stopped by disposal: see Dispose.
                while (true)
                {
                    // A blocking read on purpose: the pipe handle is synchronous, so the
                    // async overload would block a pool thread just the same, only less
                    // visibly. This thread exists to be blocked.
                    int bytesRead = reader.Read(buffer, 0, buffer.Length);
                    if (bytesRead <= 0)
                        break;

                    if (_disposed)
                        continue;

                    // Deliver a copy to subscribers so the buffer can be reused.
                    byte[] copy = new byte[bytesRead];
                    Buffer.BlockCopy(buffer, 0, copy, 0, bytesRead);
                    _output.Deliver(copy);
                }
            }
            catch (ObjectDisposedException) { /* Expected when disposing during read */ }
            catch (IOException) { /* Pipe broken after process exit */ }

            // Raise ProcessExited with the child's exit code.
            if (!_disposed)
            {
                SafeInvokeProcessExitedOnce(ReadExitCode(ExitFinalizeWaitMilliseconds));
            }
        });
    }

    private void StartExitWatchLoop()
    {
        SafeProcessHandle? handle = _processHandle;
        if (handle is null || handle.IsInvalid)
        {
            return;
        }

        // No duplicate is needed any more: the SafeProcessHandle keeps the underlying handle
        // alive for the whole of the interop call below, so a concurrent Dispose defers the
        // close rather than pulling the handle out from under this wait.
        _exitWatchLoop = StartLoopThread("Heimdall ConPTY exit watch", () =>
        {
            try
            {
                uint waitResult = NativeMethods.WaitForSingleObject(handle, NativeMethods.INFINITE);
                if (waitResult == NativeMethods.WAIT_FAILED)
                {
                    Heimdall.Core.Logging.FileLogger.Warn(
                        $"[ConPtySession] Process wait failed: {Marshal.GetLastWin32Error()}");
                    return;
                }

                if (!_disposed)
                {
                    SafeInvokeProcessExitedOnce(ReadExitCode(0));
                }
            }
            catch (ObjectDisposedException) { /* Expected when disposing during the wait */ }
            catch (Exception ex)
            {
                Heimdall.Core.Logging.FileLogger.Warn("[ConPtySession] Exit watch", ex);
            }
        });
    }

    /// <summary>
    /// Starts a background thread for one of the session's lifecycle loops.
    /// </summary>
    private static Thread StartLoopThread(string name, Action body)
    {
        Thread thread = new Thread(() => body())
        {
            IsBackground = true,
            Name = name
        };
        thread.Start();
        return thread;
    }

    private Thread? StartConsoleClose()
    {
        SafePseudoConsoleHandle? console = _pseudoConsole;
        _pseudoConsole = null;
        if (console is null)
        {
            return null;
        }

        return StartLoopThread("Heimdall ConPTY close", () =>
        {
            try
            {
                console.Dispose();
            }
            catch (Exception ex)
            {
                Heimdall.Core.Logging.FileLogger.Warn("[ConPtySession] Console close", ex);
            }
        });
    }

    private void CloseOutputReadEnd()
    {
        DisposeStream(ref _outputReader);
        _pipeOutputRead?.Dispose();
        _pipeOutputRead = null;
    }

    /// <summary>
    /// Waits for a teardown thread for what is left of <see cref="TeardownTimeout"/> since
    /// <paramref name="waited"/> started. The bound is a failure bound: on the normal path the
    /// child is already terminated and every thread returns at once.
    /// </summary>
    private static void JoinLoopThread(Thread? thread, string what, System.Diagnostics.Stopwatch waited)
    {
        if (thread is null)
        {
            return;
        }

        try
        {
            TimeSpan remaining = TeardownTimeout - waited.Elapsed;
            if (!thread.Join(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero))
            {
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"[ConPtySession] Dispose {what} did not finish within {TeardownTimeout.TotalMilliseconds} ms.");
            }
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn($"[ConPtySession] Dispose {what} join", ex);
        }
    }

    /// <summary>
    /// Reads the child's exit code, first giving it <paramref name="finalizeWaitMilliseconds"/>
    /// to finalize. Returns <see cref="UnknownExitCode"/> when the query fails or the child is
    /// still running: neither is an exit code, and passing one off as a code made the terminal
    /// announce an end that had not happened.
    /// </summary>
    private int ReadExitCode(uint finalizeWaitMilliseconds)
    {
        SafeProcessHandle? handle = _processHandle;
        if (handle is null || handle.IsInvalid)
        {
            return UnknownExitCode;
        }

        try
        {
            if (finalizeWaitMilliseconds > 0)
            {
                NativeMethods.WaitForSingleObject(handle, finalizeWaitMilliseconds);
            }

            if (!NativeMethods.GetExitCodeProcess(handle, out uint exitCode)
                || exitCode == NativeMethods.STILL_ACTIVE)
            {
                return UnknownExitCode;
            }

            return (int)exitCode;
        }
        catch (ObjectDisposedException)
        {
            return UnknownExitCode;
        }
    }

    private void SafeInvokeProcessExitedOnce(int exitCode)
    {
        Action<int>? handlers;
        lock (_processExitedLock)
        {
            if (_processExitedRaised)
            {
                return;
            }

            _processExitedRaised = true;
            _processExitCode = exitCode;
            handlers = _processExited;
        }

        SafeInvokeProcessExitedHandlers(handlers, exitCode);
    }

    private static void SafeInvokeProcessExitedHandlers(Action<int>? handlers, int exitCode)
    {
        if (handlers is null)
        {
            return;
        }

        foreach (Action<int> handler in handlers.GetInvocationList())
        {
            SafeInvokeProcessExitedHandler(handler, exitCode);
        }
    }

    private static void SafeInvokeProcessExitedHandler(Action<int> handler, int exitCode)
    {
        try
        {
            handler(exitCode);
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn("[ConPtySession] ProcessExited subscriber", ex);
        }
    }

    /// <summary>
    /// Terminates the child if it is still running, leaving the handle open for the callers
    /// that still need it. A failed exit-code query is treated as "still running": skipping
    /// the terminate on a query failure orphaned the child.
    /// </summary>
    private void TerminateIfRunning()
    {
        SafeProcessHandle? handle = _processHandle;
        if (handle is null || handle.IsInvalid)
        {
            return;
        }

        try
        {
            if (!NativeMethods.GetExitCodeProcess(handle, out uint exitCode)
                || exitCode == NativeMethods.STILL_ACTIVE)
            {
                NativeMethods.TerminateProcess(handle, KillExitCode);
            }
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn("[ConPtySession] TerminateIfRunning", ex);
        }
    }

    private void FreeAttributeList()
    {
        if (_attrList != IntPtr.Zero)
        {
            NativeMethods.DeleteProcThreadAttributeList(_attrList);
            Marshal.FreeHGlobal(_attrList);
            _attrList = IntPtr.Zero;
        }
    }

    private static void DisposeStream<T>(ref T? stream) where T : Stream
    {
        if (stream is null)
            return;

        try { stream.Dispose(); }
        catch (Exception ex) { Heimdall.Core.Logging.FileLogger.Warn("[ConPtySession] DisposeStream", ex); }
        stream = null;
    }
}
