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

using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Heimdall.Core.Logging;

namespace Heimdall.Ssh.Plink;

/// <summary>
/// Hands one password to the launcher through a named pipe instead of a file on disk, so the
/// secret never exists as a file.
/// </summary>
/// <remarks>
/// <para>The pipe has a single instance created with <see cref="PipeOptions.FirstPipeInstance"/>, so a
/// process that already owns the name makes creation fail instead of being served. Its security
/// descriptor is protected and grants the current user read access only, with an explicit deny for
/// the network logon group. Read access is what the launcher needs to open it (measured against the
/// bundled build); the missing right to create another instance also keeps a second server of the
/// same name out.</para>
/// <para>The password is written only to the process whose id was given to <see cref="Serve"/>: the
/// client's process id is read from the connection and compared before a single byte is written.
/// A different client, or no id to compare with, gets nothing and the pipe is never offered again.</para>
/// <para>Logs carry no path, name or message: only fixed lines.</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class PlinkPasswordPipe : IDisposable
{
    /// <summary>Prefix of every pipe name, followed by <see cref="NameHexLength"/> hexadecimal characters.</summary>
    public const string NamePrefix = "heimdall-pw-";

    /// <summary>Number of hexadecimal characters of the random part of the name.</summary>
    public const int NameHexLength = 32;

    /// <summary>Prefix that turns a pipe name into the path the launcher opens.</summary>
    public const string PathPrefix = @"\\.\pipe\";

    private const int MaxInstances = 1;
    private const int RandomBytes = NameHexLength / 2;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _gate = new();
    private readonly NamedPipeServerStream _server;
    private string? _password;
    private bool _served;
    private bool _disposed;

    private PlinkPasswordPipe(string name, string password, NamedPipeServerStream server)
    {
        Name = name;
        _password = password;
        _server = server;
    }

    /// <summary>The pipe name without the pipe namespace prefix.</summary>
    public string Name { get; }

    /// <summary>The path to give the launcher.</summary>
    public string PipePath => PathPrefix + Name;

    /// <summary>
    /// Creates the pipe. It exists, and refuses every other server of the same name, from here.
    /// </summary>
    /// <param name="password">The password to hand over. Must not be empty.</param>
    /// <exception cref="IOException">The name is already taken, or the pipe cannot be created.</exception>
    public static PlinkPasswordPipe Create(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);

        string name = NamePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RandomBytes));
        NamedPipeServerStream server = NamedPipeServerStreamAcl.Create(
            name,
            PipeDirection.Out,
            MaxInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            0,
            0,
            BuildSecurity());
        return new PlinkPasswordPipe(name, password, server);
    }

    /// <summary>
    /// Waits in the background for the launcher to connect and hands the password to it, once.
    /// </summary>
    /// <param name="clientPid">The id of the launcher process, or <see langword="null"/> when unknown.</param>
    /// <param name="connectTimeout">How long the whole hand-over may take, from this call: waiting for a client
    /// to connect and for it to read the password. When it passes, the pipe is disconnected and closed and
    /// whatever was not read is discarded.</param>
    public void Serve(int? clientPid, TimeSpan connectTimeout)
    {
        lock (_gate)
        {
            if (_disposed || _served)
            {
                return;
            }

            _served = true;
        }

        if (clientPid is null)
        {
            FileLogger.Warn("[PlinkPasswordPipe] Launcher process id unknown: pipe closed without a write.");
            Dispose();
            return;
        }

        int expectedPid = clientPid.Value;

        // The deadline starts here, not when the pool gets to the task: a starved thread pool must
        // not push it back.
        CancellationTokenSource timeout = new(connectTimeout);
        _ = Task.Run(() => ServeCoreAsync(expectedPid, timeout));
    }

    /// <summary>Closes the pipe and forgets the password. Safe to call more than once.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _password = null;
        }

        try
        {
            _server.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            FileLogger.Warn($"[PlinkPasswordPipe] Dispose failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    private static PipeSecurity BuildSecurity()
    {
        SecurityIdentifier me = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("The current user has no security identifier.");
        SecurityIdentifier network = new(WellKnownSidType.NetworkSid, null);

        PipeSecurity security = new();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.Read, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(network, PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }

    private async Task ServeCoreAsync(int expectedPid, CancellationTokenSource timeout)
    {
        byte[]? bytes = null;
        try
        {
            using CancellationTokenSource deadline = timeout;
            try
            {
                await _server.WaitForConnectionAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                FileLogger.Warn("[PlinkPasswordPipe] No client within the timeout: pipe closed without a write.");
                return;
            }

            if (!GetNamedPipeClientProcessId(_server.SafePipeHandle, out uint clientPid)
                || clientPid != (uint)expectedPid)
            {
                FileLogger.Warn("[PlinkPasswordPipe] Client is not the launcher: pipe closed without a write.");
                DisconnectQuietly();
                return;
            }

            string? password;
            lock (_gate)
            {
                password = _disposed ? null : _password;
            }

            if (password is null)
            {
                return;
            }

            bytes = Utf8NoBom.GetBytes(password);

            // The same deadline bounds the hand-over: a client that connected and does not read
            // gets its pipe disconnected, which discards the unread bytes and ends a pending write
            // or drain.
            using CancellationTokenRegistration release = deadline.Token.Register(DisconnectQuietly);
            bool drained = false;
            try
            {
                await _server.WriteAsync(bytes, deadline.Token).ConfigureAwait(false);
                // Blocking is fine here: the launcher reads at once, and this runs on a pool thread.
                // The deadline registration above disconnects the pipe if the launcher does not.
                _server.WaitForPipeDrain();
                drained = true;
                // Stop the deadline callback first (this waits for one that is running), so it
                // cannot disconnect a pipe the success path is about to disconnect itself.
                release.Dispose();
                _server.Disconnect();
            }
            catch (Exception ex) when (deadline.IsCancellationRequested
                && ex is OperationCanceledException or IOException or ObjectDisposedException
                    or InvalidOperationException)
            {
                string? line = TimeoutLogLine(drained);
                if (line is not null)
                {
                    FileLogger.Warn(line);
                }
            }
        }
        catch (Exception ex)
        {
            // Nothing may escape this fire-and-forget body as an unobserved task exception.
            FileLogger.Warn($"[PlinkPasswordPipe] Hand-over failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
        finally
        {
            if (bytes is not null)
            {
                Array.Clear(bytes);
            }

            Dispose();
        }
    }

    /// <summary>
    /// The line to log when the deadline ended the hand-over. When the launcher had already read the
    /// whole password (the drain returned) and only the deadline callback won the race to disconnect,
    /// the hand-over succeeded: nothing is logged, so the log never claims an unread password.
    /// </summary>
    internal static string? TimeoutLogLine(bool drained) =>
        drained ? null : "[PlinkPasswordPipe] Client did not read within the timeout: pipe closed.";

    private void DisconnectQuietly()
    {
        try
        {
            _server.Disconnect();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            FileLogger.Warn($"[PlinkPasswordPipe] Disconnect failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(
        Microsoft.Win32.SafeHandles.SafePipeHandle pipe,
        out uint clientProcessId);
}
