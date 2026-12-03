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
using Microsoft.Win32.SafeHandles;

namespace Heimdall.Core.Recipes;

/// <summary>
/// A process created suspended with its three standard streams on pipes, so that the caller can put
/// it in a job object before its first instruction runs. Owns the process handle, the primary thread
/// handle until it is resumed, and the parent ends of the pipes.
/// </summary>
internal sealed class RecipeNativeProcess : IDisposable
{
    /// <summary>The value <c>ResumeThread</c> returns on failure.</summary>
    private const uint ResumeFailed = 0xFFFFFFFF;

    /// <summary>The exit code given to a process that is ended because the launch failed.</summary>
    private const uint TerminatedExitCode = 1;

    private IntPtr _thread;

    private RecipeNativeProcess(
        SafeProcessHandle handle,
        int processId,
        IntPtr thread,
        FileStream standardInput,
        FileStream standardOutput,
        FileStream standardError)
    {
        Handle = handle;
        ProcessId = processId;
        _thread = thread;
        StandardInput = standardInput;
        StandardOutput = standardOutput;
        StandardError = standardError;
    }

    /// <summary>The process handle, owned until <see cref="Dispose"/>.</summary>
    public SafeProcessHandle Handle { get; }

    /// <summary>The process identifier; it cannot be reused while <see cref="Handle"/> is open.</summary>
    public int ProcessId { get; }

    /// <summary>The write end of the child's standard input.</summary>
    public FileStream StandardInput { get; }

    /// <summary>The read end of the child's standard output.</summary>
    public FileStream StandardOutput { get; }

    /// <summary>The read end of the child's standard error.</summary>
    public FileStream StandardError { get; }

    /// <summary>
    /// Creates the process suspended. The child inherits its three pipe ends and nothing else; the
    /// parent keeps its own ends, and the child's ends are closed in the parent before this returns.
    /// </summary>
    /// <param name="program">The absolute path of the program.</param>
    /// <param name="commandLine">The full command line, program token included.</param>
    /// <param name="workingDirectory">The working directory of the child; null or empty keeps ours.</param>
    /// <exception cref="Win32Exception">Windows refused a step; nothing is left open.</exception>
    public static RecipeNativeProcess StartSuspended(string program, string commandLine, string? workingDirectory)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();

        SafeFileHandle? inputRead = null;
        SafeFileHandle? inputWrite = null;
        SafeFileHandle? outputRead = null;
        SafeFileHandle? outputWrite = null;
        SafeFileHandle? errorRead = null;
        SafeFileHandle? errorWrite = null;
        SafeProcessHandle? processHandle = null;
        IntPtr thread = IntPtr.Zero;
        FileStream? standardInput = null;
        FileStream? standardOutput = null;
        FileStream? standardError = null;
        bool succeeded = false;
        try
        {
            CreatePipePair(out inputRead, out inputWrite);
            CreatePipePair(out outputRead, out outputWrite);
            CreatePipePair(out errorRead, out errorWrite);

            RecipeProcessNative.ProcessInformation information;
            try
            {
                information = Launch(program, commandLine, workingDirectory, inputRead, outputWrite, errorWrite);
            }
            finally
            {
                // Closing ends the window in which these ends were inheritable by any process
                // started elsewhere. The child has its copies, or never will: ours must go now, or the child's end of
                // a pipe would stay open here and the parent would never read the end of the output.
                inputRead.Dispose();
                outputWrite.Dispose();
                errorWrite.Dispose();
            }

            processHandle = new SafeProcessHandle(information.Process, ownsHandle: true);
            thread = information.Thread;

            standardInput = new FileStream(inputWrite, FileAccess.Write, RecipeProcessNative.PipeBufferSize, isAsync: false);
            standardOutput = new FileStream(outputRead, FileAccess.Read, RecipeProcessNative.PipeBufferSize, isAsync: false);
            standardError = new FileStream(errorRead, FileAccess.Read, RecipeProcessNative.PipeBufferSize, isAsync: false);

            RecipeNativeProcess started = new(processHandle, checked((int)information.ProcessId), thread, standardInput, standardOutput, standardError);
            succeeded = true;
            return started;
        }
        finally
        {
            if (!succeeded)
            {
                // A process that exists is ended; nothing keeps running unobserved.
                if (processHandle is { IsInvalid: false, IsClosed: false })
                    _ = RecipeProcessNative.TerminateProcess(processHandle, TerminatedExitCode);

                if (thread != IntPtr.Zero)
                    _ = RecipeProcessNative.CloseHandle(thread);

                processHandle?.Dispose();
                standardInput?.Dispose();
                standardOutput?.Dispose();
                standardError?.Dispose();
                inputRead?.Dispose();
                inputWrite?.Dispose();
                outputRead?.Dispose();
                outputWrite?.Dispose();
                errorRead?.Dispose();
                errorWrite?.Dispose();
            }
        }
    }

    /// <summary>Lets the primary thread run, and closes its handle.</summary>
    /// <exception cref="Win32Exception">The thread could not be resumed.</exception>
    public void Resume()
    {
        IntPtr thread = _thread;
        if (thread == IntPtr.Zero)
            throw new InvalidOperationException("The process was already resumed.");

        _thread = IntPtr.Zero;
        uint previous = RecipeProcessNative.ResumeThread(thread);
        int error = Marshal.GetLastWin32Error();
        _ = RecipeProcessNative.CloseHandle(thread);
        if (previous == ResumeFailed)
            throw new Win32Exception(error);
    }

    /// <summary>Ends the process. Best effort; never throws.</summary>
    public void Terminate()
    {
        if (!Handle.IsClosed && !Handle.IsInvalid)
            _ = RecipeProcessNative.TerminateProcess(Handle, TerminatedExitCode);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        IntPtr thread = _thread;
        _thread = IntPtr.Zero;
        if (thread != IntPtr.Zero)
            _ = RecipeProcessNative.CloseHandle(thread);

        Handle.Dispose();
        DisposeStream(StandardInput);
        DisposeStream(StandardOutput);
        DisposeStream(StandardError);
    }

    private static void DisposeStream(FileStream stream)
    {
        try
        {
            stream.Dispose();
        }
        catch (IOException)
        {
            // The pipe is already broken; the handle is closed all the same.
        }
    }

    private static void CreatePipePair(out SafeFileHandle read, out SafeFileHandle write)
    {
        // No security attributes: the pipe ends are not inheritable until the child's own ends are
        // marked, just before the process is created.
        if (!RecipeProcessNative.CreatePipe(out IntPtr readHandle, out IntPtr writeHandle, IntPtr.Zero, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        read = new SafeFileHandle(readHandle, ownsHandle: true);
        write = new SafeFileHandle(writeHandle, ownsHandle: true);
    }

    private static RecipeProcessNative.ProcessInformation Launch(
        string program,
        string commandLine,
        string? workingDirectory,
        SafeFileHandle childInput,
        SafeFileHandle childOutput,
        SafeFileHandle childError)
    {
        // CreateProcessW may write into its command line buffer, so it gets a writable,
        // NUL-terminated copy rather than a string, as .NET's own Process does.
        char[] writableCommandLine = (commandLine + '\0').ToCharArray();
        IntPtr[] inherited = [childInput.DangerousGetHandle(), childOutput.DangerousGetHandle(), childError.DangerousGetHandle()];
        // The child ends are inheritable from here until they are closed in the parent. A process
        // started elsewhere in Heimdall in that window (for example Plink or PuTTY) could inherit
        // them too and hold a pipe open, which costs the readers the drain grace. The window is
        // tiny, and nothing else changes.
        foreach (IntPtr handle in inherited)
        {
            if (!RecipeProcessNative.SetHandleInformation(handle, RecipeProcessNative.HandleFlagInherit, RecipeProcessNative.HandleFlagInherit))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        IntPtr attributeList = IntPtr.Zero;
        IntPtr handleArray = IntPtr.Zero;
        bool initialized = false;
        try
        {
            nint size = 0;

            // The first call only reports the size and is meant to fail.
            _ = RecipeProcessNative.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            if (size <= 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            attributeList = Marshal.AllocHGlobal(size);
            if (!RecipeProcessNative.InitializeProcThreadAttributeList(attributeList, 1, 0, ref size))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            initialized = true;

            // The child inherits exactly these three handles, however many others are inheritable
            // in this process at this instant.
            handleArray = Marshal.AllocHGlobal(inherited.Length * IntPtr.Size);
            for (int i = 0; i < inherited.Length; i++)
                Marshal.WriteIntPtr(handleArray, i * IntPtr.Size, inherited[i]);

            if (!RecipeProcessNative.UpdateProcThreadAttribute(
                attributeList,
                0,
                RecipeProcessNative.ProcThreadAttributeHandleList,
                handleArray,
                (nuint)(inherited.Length * IntPtr.Size),
                IntPtr.Zero,
                IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            RecipeProcessNative.StartupInfoEx startup = default;
            startup.StartupInfo.Size = (uint)Marshal.SizeOf<RecipeProcessNative.StartupInfoEx>();
            startup.StartupInfo.Flags = RecipeProcessNative.UseStandardHandles;
            startup.StartupInfo.StandardInput = inherited[0];
            startup.StartupInfo.StandardOutput = inherited[1];
            startup.StartupInfo.StandardError = inherited[2];
            startup.AttributeList = attributeList;

            uint flags = RecipeProcessNative.CreateSuspended
                | RecipeProcessNative.CreateNoWindow
                | RecipeProcessNative.ExtendedStartupInfoPresent;
            string? directory = string.IsNullOrEmpty(workingDirectory) ? null : workingDirectory;

            // Handles are inherited (the pipes), but only the listed ones; the program is named on
            // its own so the command line never decides which file is run; the environment is ours.
            if (!RecipeProcessNative.CreateProcessW(
                program,
                writableCommandLine,
                IntPtr.Zero,
                IntPtr.Zero,
                true,
                flags,
                IntPtr.Zero,
                directory,
                ref startup,
                out RecipeProcessNative.ProcessInformation information))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            return information;
        }
        finally
        {
            if (initialized)
                RecipeProcessNative.DeleteProcThreadAttributeList(attributeList);

            if (attributeList != IntPtr.Zero)
                Marshal.FreeHGlobal(attributeList);

            if (handleArray != IntPtr.Zero)
                Marshal.FreeHGlobal(handleArray);

            GC.KeepAlive(childInput);
            GC.KeepAlive(childOutput);
            GC.KeepAlive(childError);
        }
    }
}

/// <summary>The Windows calls that create a process suspended on pipes.</summary>
internal static class RecipeProcessNative
{
    internal const uint CreateSuspended = 0x00000004;

    internal const uint ExtendedStartupInfoPresent = 0x00080000;

    internal const uint CreateNoWindow = 0x08000000;

    /// <summary><c>STARTF_USESTDHANDLES</c>.</summary>
    internal const uint UseStandardHandles = 0x00000100;

    /// <summary><c>HANDLE_FLAG_INHERIT</c>.</summary>
    internal const uint HandleFlagInherit = 0x00000001;

    /// <summary><c>PROC_THREAD_ATTRIBUTE_HANDLE_LIST</c>.</summary>
    internal static readonly nuint ProcThreadAttributeHandleList = 0x00020002;

    /// <summary>The buffer size of a parent-side pipe stream, as .NET uses for a redirected stream.</summary>
    internal const int PipeBufferSize = 4096;

    [StructLayout(LayoutKind.Sequential)]
    internal struct StartupInfo
    {
        public uint Size;

        public IntPtr Reserved;

        public IntPtr Desktop;

        public IntPtr Title;

        public int X;

        public int Y;

        public int XSize;

        public int YSize;

        public int XCountChars;

        public int YCountChars;

        public int FillAttribute;

        public uint Flags;

        public short ShowWindow;

        public short Reserved2Size;

        public IntPtr Reserved2;

        public IntPtr StandardInput;

        public IntPtr StandardOutput;

        public IntPtr StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct StartupInfoEx
    {
        public StartupInfo StartupInfo;

        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInformation
    {
        public IntPtr Process;

        public IntPtr Thread;

        public uint ProcessId;

        public uint ThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CreatePipe(out IntPtr readPipe, out IntPtr writePipe, IntPtr attributes, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CreateProcessW(
        string? applicationName,
        [In, Out] char[] commandLine,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        IntPtr environment,
        string? currentDirectory,
        ref StartupInfoEx startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool InitializeProcThreadAttributeList(IntPtr attributeList, uint attributeCount, uint flags, ref nint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UpdateProcThreadAttribute(
        IntPtr attributeList,
        uint flags,
        nuint attribute,
        IntPtr value,
        nuint size,
        IntPtr previousValue,
        IntPtr returnSize);

    [DllImport("kernel32.dll")]
    internal static extern void DeleteProcThreadAttributeList(IntPtr attributeList);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseHandle(IntPtr handle);
}
