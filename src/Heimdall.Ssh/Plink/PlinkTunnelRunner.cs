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

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.Core.Configuration;
using Heimdall.Core.Network;
using Heimdall.Core.Security;

namespace Heimdall.Ssh.Plink;

/// <summary>
/// Result of a plink tunnel establishment attempt.
/// </summary>
/// <param name="Success">Whether the tunnel was established and is forwarding traffic.</param>
/// <param name="ErrorMessage">Error description on failure; null on success.</param>
/// <param name="FailureCode">Structured failure code on failure; null on success.</param>
public sealed record PlinkTunnelResult(bool Success, string? ErrorMessage, SshFailureCode? FailureCode)
{
    /// <summary>
    /// Locale key of the failure sentence when the runner composed it; the application
    /// formats it with <see cref="MessageArguments"/>. <see cref="ErrorMessage"/> keeps
    /// the English detail for the log.
    /// </summary>
    public string? MessageKey { get; init; }

    /// <summary>Format arguments for <see cref="MessageKey"/>.</summary>
    public IReadOnlyList<object?> MessageArguments { get; init; } = [];
}

internal interface IPlinkProcess : IDisposable
{
    event EventHandler? Exited;

    int Id { get; }

    bool HasExited { get; }

    int ExitCode { get; }

    StreamReader StandardError { get; }

    bool Start();

    void Kill();

    bool WaitForExit(int milliseconds);

    Task WaitForExitAsync(CancellationToken cancellationToken = default);
}

internal static class PlinkProcessReaper
{
    private static readonly ConcurrentDictionary<IPlinkProcess, byte> PendingProcesses =
        new(ReferenceEqualityComparer.Instance);

    internal static int PendingCount => PendingProcesses.Count;

    internal static void Track(IPlinkProcess process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (!PendingProcesses.TryAdd(process, 0))
        {
            return;
        }

        _ = ObserveExitAsync(process);
    }

    private static async Task ObserveExitAsync(IPlinkProcess process)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[PlinkProcessReaper] Exit observation failed for pid={TryGetProcessId(process)}: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }
        finally
        {
            PendingProcesses.TryRemove(process, out _);
            try
            {
                process.Dispose();
            }
            catch (Exception ex)
            {
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"[PlinkProcessReaper] Process disposal failed: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
            }
        }
    }

    private static string TryGetProcessId(IPlinkProcess process)
    {
        try
        {
            return process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return "unknown";
        }
    }
}

/// <summary>
/// Fallback tunnel implementation using an external plink.exe process.
/// Used when SSH.NET cannot handle the authentication method, such as
/// PuTTY/Pageant-specific agent flows where plink.exe can use the key
/// through its own compatible agent integration.
/// </summary>
/// <remarks>
/// This is a temporary bridge for Plink-specific fallback paths.
/// The legacy Heimdall (PowerShell) used plink exclusively for all tunnels.
/// </remarks>
public sealed class PlinkTunnelRunner : IDisposable
{
    private static readonly int PortCheckMaxAttempts = 15;
    private readonly TimeSpan _portCheckInterval;
    private readonly TimeSpan _processKillGracePeriod;
    private readonly ITcpListenerOwnershipProbe _listenerOwnershipProbe;
    private readonly Func<ProcessStartInfo, IPlinkProcess> _processFactory;
    private readonly Func<string> _passwordFileDirectory;
    private readonly TimeProvider _timeProvider;

    private IPlinkProcess? _process;
    private string? _pwFilePath;
    private PlinkPasswordPipe? _passwordPipe;
    private Task? _drainTask;

    // The last lines plink wrote to stderr, sanitized; what it said before it exited is the
    // only account of why. Room for its longest message, the host key warning, whose telling
    // lines come first.
    private readonly ConcurrentQueue<string> _recentStderr = new();
    private const int RecentStderrCapacity = 20;
    private CancellationTokenSource? _drainCts;
    private bool _disposed;

    /// <summary>
    /// How long <see cref="Stop"/> waits for the stderr drain task to finish
    /// before forcibly killing the process. Kept conservative to avoid
    /// blocking application shutdown on a stuck pipe read.
    /// </summary>
    private static readonly TimeSpan DrainJoinTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long a start waits for the stderr drain of a plink that has already exited. The pipe
    /// closes with the process, so the drain ends on its own, but on a loaded machine reading the
    /// last lines, the ones that say why plink exited, can take far longer than
    /// <see cref="DrainJoinTimeout"/>: a refused sign-in was then reported as a port nobody
    /// listened on. Bounded all the same, for a pipe another process still holds open.
    /// </summary>
    internal static readonly TimeSpan ExitedDrainTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a password pipe waits for the launcher to connect before it closes unwritten.
    /// </summary>
    internal static readonly TimeSpan PasswordPipeServeTimeout = TimeSpan.FromSeconds(30);

    public PlinkTunnelRunner(
        int portCheckIntervalMs = AppSettings.DefaultPlinkPortCheckIntervalMs,
        int killGracePeriodMs = AppSettings.DefaultPlinkKillGracePeriodMs)
        : this(new PlinkTunnelRunnerOptions(portCheckIntervalMs, killGracePeriodMs))
    {
    }

    public PlinkTunnelRunner(PlinkTunnelRunnerOptions options)
        : this(options, WindowsTcpListenerOwnershipProbe.Instance)
    {
    }

    internal PlinkTunnelRunner(
        PlinkTunnelRunnerOptions options,
        ITcpListenerOwnershipProbe listenerOwnershipProbe)
        : this(options, listenerOwnershipProbe, CreateProcess)
    {
    }

    internal PlinkTunnelRunner(
        PlinkTunnelRunnerOptions options,
        ITcpListenerOwnershipProbe listenerOwnershipProbe,
        Func<ProcessStartInfo, IPlinkProcess> processFactory)
        : this(options, listenerOwnershipProbe, processFactory, Path.GetTempPath)
    {
    }

    /// <summary>
    /// Initialises a runner that writes its password file somewhere other than the user's
    /// temporary directory.
    /// </summary>
    /// <param name="passwordFileDirectory">
    /// Where the <c>-pwfile</c> argument is materialised. Production passes
    /// <see cref="Path.GetTempPath"/>.
    /// </param>
    /// <remarks>
    /// A test that has to observe the file cannot observe a directory it shares with every other
    /// process on the machine: the file it is looking for and a file some concurrent test happens
    /// to create are indistinguishable there, and a run of the whole solution runs those tests in
    /// parallel. Given its own directory a test observes an exact count instead of a difference
    /// against a baseline, which is both stronger and unraceable.
    /// </remarks>
    internal PlinkTunnelRunner(
        PlinkTunnelRunnerOptions options,
        ITcpListenerOwnershipProbe listenerOwnershipProbe,
        Func<ProcessStartInfo, IPlinkProcess> processFactory,
        Func<string> passwordFileDirectory)
        : this(options, listenerOwnershipProbe, processFactory, passwordFileDirectory, TimeProvider.System)
    {
    }

    /// <summary>
    /// Initialises a runner whose wait for the stderr drain of an exited plink is measured by the given clock.
    /// </summary>
    /// <param name="timeProvider">
    /// The clock that bounds the wait for the stderr drain of an exited plink. Production passes
    /// <see cref="TimeProvider.System"/>.
    /// </param>
    /// <remarks>
    /// A test that proves what the runner does while that wait is open cannot do it against the
    /// wall clock: a loaded machine can let the bound expire before the stand-in stderr is read.
    /// With a controlled clock the test decides when the bound passes.
    /// </remarks>
    internal PlinkTunnelRunner(
        PlinkTunnelRunnerOptions options,
        ITcpListenerOwnershipProbe listenerOwnershipProbe,
        Func<ProcessStartInfo, IPlinkProcess> processFactory,
        Func<string> passwordFileDirectory,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(listenerOwnershipProbe);
        ArgumentNullException.ThrowIfNull(processFactory);
        ArgumentNullException.ThrowIfNull(passwordFileDirectory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _portCheckInterval = TimeSpan.FromMilliseconds(options.PortCheckIntervalMs);
        _processKillGracePeriod = TimeSpan.FromMilliseconds(options.KillGracePeriodMs);
        _listenerOwnershipProbe = listenerOwnershipProbe;
        _processFactory = processFactory;
        _passwordFileDirectory = passwordFileDirectory;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Creates the password pipe for a start that uses one, in place of
    /// <see cref="PlinkPasswordPipe.Create"/> when set. Production leaves it null; a test sets a
    /// factory that fails, to drive the refusal a start must give when the pipe cannot be created.
    /// </summary>
    internal Func<string, PlinkPasswordPipe>? PasswordPipeFactory { get; init; }

    /// <summary>Whether the underlying plink process is running.</summary>
    public bool IsRunning => _process is { HasExited: false };

    /// <summary>Process ID of the plink tunnel process, or null if not running.</summary>
    public int? ProcessId => IsRunning ? _process!.Id : null;

    /// <summary>
    /// Starts a plink.exe process that establishes an SSH tunnel
    /// with local port forwarding to the specified remote endpoint.
    /// </summary>
    /// <param name="plinkPath">Absolute path to plink.exe.</param>
    /// <param name="gatewayHost">SSH gateway hostname or IP.</param>
    /// <param name="gatewayPort">SSH gateway port.</param>
    /// <param name="username">SSH username.</param>
    /// <param name="keyPath">Path to private key file (PPK format). Optional.</param>
    /// <param name="password">
    /// SSH password. Optional. Handed over through a named pipe when <paramref name="usePasswordPipe"/>
    /// is set, otherwise written to a temporary file for -pwfile.
    /// </param>
    /// <param name="remoteHost">Target host on the remote network.</param>
    /// <param name="remotePort">Target port on the remote network.</param>
    /// <param name="localPort">Local port to bind for forwarding.</param>
    /// <param name="cancellationToken">Cancellation support.</param>
    /// <param name="puttySessionName">
    /// Name of a clean saved PuTTY session passed with <c>-load</c>, or null to launch without one.
    /// The caller owns the session and deletes it once this method returns.
    /// </param>
    /// <param name="requireCleanSession">
    /// When true, the runner refuses to launch plink without <paramref name="puttySessionName"/>:
    /// a launch without <c>-load</c> would inherit the user's PuTTY "Default Settings". A real input
    /// validation failure is still reported first, under its own key.
    /// </param>
    /// <param name="usePasswordPipe">
    /// When true, and a password is given on Windows, the password reaches plink through a named pipe
    /// served only to the process that was started, so it never exists as a file. Only set for a
    /// launcher whose <c>-pwfile</c> handling was measured. A pipe that cannot be created fails the
    /// start and never falls back to the file. Default false keeps the temporary file.
    /// </param>
    /// <returns>Result indicating success or structured failure.</returns>
    public async Task<PlinkTunnelResult> StartAsync(
        string plinkPath,
        string gatewayHost,
        int gatewayPort,
        string username,
        string? keyPath,
        string? password,
        string remoteHost,
        int remotePort,
        int localPort,
        string? hostKeyFingerprint = null,
        CancellationToken cancellationToken = default,
        string? keyPassphrase = null,
        string? passphraseUnsupportedMessage = null,
        string localBindHost = LoopbackBinding.DefaultHost,
        string? puttySessionName = null,
        bool requireCleanSession = false,
        bool usePasswordPipe = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        localBindHost = LoopbackBinding.NormalizeHost(localBindHost);

        if (_process is not null)
        {
            throw new InvalidOperationException("A plink tunnel is already running. Call Stop() first.");
        }

        if (!string.IsNullOrWhiteSpace(keyPath) && !string.IsNullOrEmpty(keyPassphrase))
        {
            return new PlinkTunnelResult(
                false,
                passphraseUnsupportedMessage
                    ?? "Plink fallback cannot unlock a passphrase-protected key file. Load the key in Pageant instead.",
                SshFailureCode.PassphraseRequired);
        }

        if (!File.Exists(plinkPath))
        {
            return new PlinkTunnelResult(false, $"Plink executable not found: {plinkPath}", SshFailureCode.Unknown)
            {
                MessageKey = TunnelMessageKeys.MessageKeyPlinkExecutableNotFound,
                MessageArguments = [plinkPath]
            };
        }

        List<string> args;
        ProcessStartInfo startInfo;
        try
        {
            // Validation first, so a rejected input never creates a pipe and keeps its own key.
            ValidateConnectionInputs(gatewayHost, gatewayPort, username, keyPath, remoteHost, remotePort, localPort, localBindHost);

            if (usePasswordPipe && OperatingSystem.IsWindows() && !string.IsNullOrEmpty(password))
            {
                try
                {
                    _passwordPipe = PasswordPipeFactory is { } createPipe
                        ? createPipe(password)
                        : PlinkPasswordPipe.Create(password);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    // Fail closed: the password is never written to a file instead.
                    Core.Logging.FileLogger.Error(
                        $"[PlinkTunnelRunner] Password pipe could not be created: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
                    return new PlinkTunnelResult(
                        false,
                        "Plink was not launched: the password could not be handed over through a pipe.",
                        SshFailureCode.Unknown)
                    {
                        MessageKey = TunnelMessageKeys.MessageKeyPlinkLaunchPreparationFailed
                    };
                }

                // A leftover file of an earlier start is deleted if possible and its reference is
                // dropped: the pipe path never uses it, and BuildArguments refuses a file and a pipe
                // together. A file that could not be deleted is swept by PlinkPasswordFileJanitor
                // while the app runs, once it is older than ten minutes.
                CleanupPasswordFile();
                _pwFilePath = null;
            }

            // Build argument list
            args = BuildArguments(gatewayHost, gatewayPort, username, keyPath, password,
                remoteHost, remotePort, localPort, hostKeyFingerprint, localBindHost, puttySessionName,
                passwordPipePath: OperatingSystem.IsWindows() ? _passwordPipe?.PipePath : null);
            startInfo = CreateStartInfo(plinkPath, args);
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or ArgumentOutOfRangeException)
        {
            // The exception texts carry no value, and the key is chosen by the parameter that was
            // rejected, never by the text, so the application can localize the sentence.
            ReleasePasswordPipe();
            return new PlinkTunnelResult(false, ex.Message, SshFailureCode.Unknown)
            {
                MessageKey = ClassifyValidationFailure(ex),
                MessageArguments = ex is FileNotFoundException ? [keyPath] : []
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Writing the password file failed: a temp directory that cannot be written, or a
            // name collision. This used to escape as an exception the caller did not expect, so
            // the loopback alias it had reserved was never released. A partly written file is
            // removed here, since nothing else will know it exists.
            CleanupPasswordFile();
            ReleasePasswordPipe();
            return new PlinkTunnelResult(false, ex.Message, SshFailureCode.Unknown);
        }

        if (requireCleanSession && string.IsNullOrEmpty(puttySessionName))
        {
            // The caller could not (or did not) prepare the clean session: launching now would run
            // plink on the user's saved settings. The password file BuildArguments wrote is not
            // used by anything, so it goes, and so does a password pipe nobody will read.
            CleanupPasswordFile();
            ReleasePasswordPipe();
            Core.Logging.FileLogger.Error("PlinkTunnelRunner: refusing to launch plink without a clean PuTTY session.");
            return new PlinkTunnelResult(
                false,
                "Plink was not launched: the clean PuTTY session it must load is not available.",
                SshFailureCode.Unknown)
            {
                MessageKey = TunnelMessageKeys.MessageKeyPlinkCleanSessionUnavailable
            };
        }

        IPlinkProcess? process = null;
        int expectedProcessId;
        try
        {
            IPlinkProcess newProcess = _processFactory(startInfo);
            process = newProcess;
            newProcess.Exited += (_, _) => LogProcessExit(newProcess, localPort);
            if (!newProcess.Start())
            {
                throw new InvalidOperationException("Process.Start returned without starting plink.");
            }

            _process = newProcess;
            expectedProcessId = newProcess.Id;

            // Served only once the process exists: the pipe writes to the process whose id it
            // compares, and to nobody else.
            if (OperatingSystem.IsWindows())
            {
                _passwordPipe?.Serve(expectedProcessId, PasswordPipeServeTimeout);
            }
        }
        catch (Exception ex)
        {
            process?.Dispose();
            _process = null;
            CleanupPasswordFile();
            ReleasePasswordPipe();
            return new PlinkTunnelResult(false, $"Failed to start plink process: {ex.Message}", SshFailureCode.Unknown)
            {
                MessageKey = TunnelMessageKeys.MessageKeyPlinkProcessStartFailed,
                MessageArguments = [ex.Message]
            };
        }

        // Continuously drain stderr in the background to prevent buffer saturation.
        // The drain is owned by an internal CTS so Stop() can both cancel and
        // synchronously join it, eliminating "fire and forget" thread-pool
        // exceptions when the process is killed before the pipe drains. It is
        // deliberately NOT linked to the caller's token: that token scopes the
        // connect, and the tunnel outlives it. A drain that followed it would stop
        // reading while plink kept running, and plink blocks on its next stderr
        // line once the pipe buffer is full, which silently ends the forwarding.
        _drainCts = new CancellationTokenSource();
        var drainToken = _drainCts.Token;
        _drainTask = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    // Read to the end of the pipe rather than stopping once the process has
                    // exited: the lines it wrote just before exiting say why it did.
                    var proc = _process;
                    if (proc is null)
                    {
                        break;
                    }

                    drainToken.ThrowIfCancellationRequested();
                    var line = await proc.StandardError.ReadLineAsync(drainToken).ConfigureAwait(false);
                    if (line is null) break;
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        string sanitized = SanitizeForLog(line);
                        Core.Logging.FileLogger.Info($"Plink stderr line received (port {localPort}, {sanitized.Length} chars)");
                        _recentStderr.Enqueue(sanitized);
                        while (_recentStderr.Count > RecentStderrCapacity && _recentStderr.TryDequeue(out _))
                        {
                        }
                    }
                }
            }
            catch (OperationCanceledException) { /* Clean shutdown */ }
            catch (Exception ex) { Heimdall.Core.Logging.FileLogger.Warn($"[PlinkTunnelRunner] stderr drain: {ex.GetType().Name} HResult 0x{ex.HResult:X8}"); }
        }, drainToken);

        try
        {
            // Wait until the process we started owns the forwarded listener.
            TcpListenerOwnership ownership = await WaitForPortBindAsync(
                    localPort,
                    localBindHost,
                    expectedProcessId,
                    cancellationToken)
                .ConfigureAwait(false);

            if (ownership != TcpListenerOwnership.OwnedByExpectedProcess)
            {
                if (ownership == TcpListenerOwnership.ListeningBeyondBindAddress)
                {
                    // No host or port: the tunnel answers on every interface, so it must not
                    // register as healthy.
                    Core.Logging.FileLogger.Error(
                        "Plink listener is bound to every interface instead of the loopback address; refusing the tunnel.");
                }

                // Process may have already exited with an error
                bool exited = _process is { HasExited: true };
                int? exitCode = exited ? _process!.ExitCode : null;
                var exitInfo = exited
                    ? $"(exit code {exitCode})"
                    : "(still running but port not bound)";
                if (exited)
                {
                    // The pipe closes with the process, so the drain ends on its own once it
                    // has read the last lines; Stop would cancel it before it got there.
                    await WaitForExitedDrainAsync(cancellationToken).ConfigureAwait(false);
                }

                Stop();

                // A port another process holds is the clearer account, and plink exiting is then
                // its consequence; the ownership failure below says so. So it does when plink
                // said nothing that names a cause.
                if (exited
                    && ownership != TcpListenerOwnership.OwnedByDifferentProcess
                    && TryBuildExitedEarlyResult(exitCode!.Value) is PlinkTunnelResult exitedEarly)
                {
                    return exitedEarly;
                }

                SshFailureCode failureCode = ToFailureCode(ownership);
                var message = ownership == TcpListenerOwnership.ListeningBeyondBindAddress
                    ? $"Configured Plink executable '{plinkPath}' opened forwarded port " +
                      $"{localPort}, but it is listening on every interface instead of {localBindHost} {exitInfo}."
                    : $"Configured Plink executable '{plinkPath}' did not open forwarded port " +
                      $"{localBindHost}:{localPort} itself within the startup timeout {exitInfo}.";
                Core.Logging.FileLogger.Error(
                    $"Plink did not open its forwarded port as the expected process: failure code {failureCode} {exitInfo}.");
                return new PlinkTunnelResult(false, message, failureCode);
            }

            // Plink consumes -pwfile during process startup. Once the local
            // forwarding port is bound, the plaintext file is no longer needed, and a password
            // pipe has been read or is not going to be.
            CleanupPasswordFile();
            ReleasePasswordPipe();
            return new PlinkTunnelResult(true, null, null);
        }
        catch (OperationCanceledException)
        {
            Stop();
            return new PlinkTunnelResult(false, "Tunnel establishment was cancelled.", SshFailureCode.Cancelled)
            {
                MessageKey = TunnelMessageKeys.MessageKeyEstablishmentCancelled
            };
        }
        catch (Exception ex)
        {
            Stop();
            return new PlinkTunnelResult(false, $"Failed to start plink process: {ex.Message}", SshFailureCode.Unknown)
            {
                MessageKey = TunnelMessageKeys.MessageKeyPlinkProcessStartFailed,
                MessageArguments = [ex.Message]
            };
        }
    }

    /// <summary>
    /// Logs that a plink tunnel process exited. Best-effort diagnostics: the
    /// <see cref="Process"/> may already have been disposed by a concurrent
    /// <see cref="Stop"/>, so reading its id is guarded.
    /// </summary>
    internal static void LogProcessExit(Process process, int localPort)
    {
        ArgumentNullException.ThrowIfNull(process);

        try
        {
            Core.Logging.FileLogger.Warn(
                $"Plink tunnel process exited (pid={process.Id}, port={localPort})");
        }
        catch (Exception ex)
        {
            // The Process was disposed (or never started) by the time the
            // Exited callback ran on its thread-pool thread. The exit
            // notification is diagnostics-only; never let it escape.
            Core.Logging.FileLogger.Debug(
                $"[PlinkTunnelRunner] exit-log suppressed (port={localPort}): {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }
    }

    private static void LogProcessExit(IPlinkProcess process, int localPort)
    {
        try
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"Plink tunnel process exited (pid={process.Id}, port={localPort})");
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Debug(
                $"[PlinkTunnelRunner] exit-log suppressed (port={localPort}): {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// Stops the plink tunnel process and cleans up temporary files.
    /// Cancels the stderr drain task and joins it (with a short timeout)
    /// before killing the process so background reads don't outlive the
    /// pipe they were attached to.
    /// </summary>
    public void Stop()
    {
        // Signal the drain to stop and wait briefly for it to release the pipe.
        try
        {
            _drainCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The CTS may have been disposed by an earlier Stop() / Dispose();
            // safe to ignore - the drain task is already gone.
        }

        if (_drainTask is not null)
        {
            try
            {
                _drainTask.Wait(DrainJoinTimeout);
            }
            catch (AggregateException)
            {
                // Drain failures are already logged inside the drain Task itself.
            }
            _drainTask = null;
        }

        _drainCts?.Dispose();
        _drainCts = null;

        IPlinkProcess? process = _process;
        bool exitConfirmed = false;
        try
        {
            if (process is not null)
            {
                if (process.HasExited)
                {
                    exitConfirmed = true;
                }
                else
                {
                    process.Kill();
                    exitConfirmed = process.WaitForExit(
                        (int)_processKillGracePeriod.TotalMilliseconds);
                }
            }
        }
        catch (InvalidOperationException ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn($"[PlinkTunnelRunner] Stop: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }
        catch (Win32Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn($"[PlinkTunnelRunner] Stop: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }
        finally
        {
            CleanupPasswordFile();
            ReleasePasswordPipe();
        }

        if (process is null)
        {
            return;
        }

        _process = null;
        if (exitConfirmed)
        {
            process.Dispose();
            return;
        }

        Heimdall.Core.Logging.FileLogger.Warn(
            $"[PlinkTunnelRunner] Process exit was not confirmed; retaining pid={TryGetProcessId(process)} until exit.");
        PlinkProcessReaper.Track(process);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private static IPlinkProcess CreateProcess(ProcessStartInfo startInfo)
    {
        return new SystemPlinkProcess(startInfo);
    }

    private static string TryGetProcessId(IPlinkProcess process)
    {
        try
        {
            return process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    private sealed class SystemPlinkProcess : IPlinkProcess
    {
        private readonly Process _inner;

        public SystemPlinkProcess(ProcessStartInfo startInfo)
        {
            _inner = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };
        }

        public event EventHandler? Exited
        {
            add => _inner.Exited += value;
            remove => _inner.Exited -= value;
        }

        public int Id => _inner.Id;

        public bool HasExited => _inner.HasExited;

        public int ExitCode => _inner.ExitCode;

        public StreamReader StandardError => _inner.StandardError;

        public bool Start()
        {
            if (!_inner.Start())
            {
                return false;
            }

            // Accepted window: plink runs for a moment before it joins the job, and a Heimdall crash
            // inside that window leaves this one plink behind. A suspended launch would close it
            // and is deferred.
            Heimdall.Core.Ssh.PlinkProcessJob.TryAssign(_inner);
            return true;
        }

        public void Kill()
        {
            _inner.Kill();
        }

        public bool WaitForExit(int milliseconds)
        {
            return _inner.WaitForExit(milliseconds);
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            return _inner.WaitForExitAsync(cancellationToken);
        }

        public void Dispose()
        {
            _inner.Dispose();
        }
    }

    /// <summary>
    /// Builds the plink command-line argument list for tunnel mode.
    /// Uses -N (no shell), -ssh (force SSH), -L (local forwarding).
    /// Password is passed via -pwfile to avoid exposing it on the command line: the path of a
    /// named pipe when <c>passwordPipePath</c> is given, otherwise a temporary file written here.
    /// </summary>
    internal List<string> BuildArguments(
        string gatewayHost,
        int gatewayPort,
        string username,
        string? keyPath,
        string? password,
        string remoteHost,
        int remotePort,
        int localPort,
        string? hostKeyFingerprint = null,
        string localBindHost = LoopbackBinding.DefaultHost,
        string? puttySessionName = null,
        string? passwordPipePath = null)
    {
        ValidateConnectionInputs(gatewayHost, gatewayPort, username, keyPath, remoteHost, remotePort, localPort, localBindHost);
        if (passwordPipePath is not null && !(OperatingSystem.IsWindows() && IsPasswordPipePath(passwordPipePath)))
        {
            throw new ArgumentException("The password pipe path is not a Heimdall pipe path.", nameof(passwordPipePath));
        }

        if (passwordPipePath is not null && _pwFilePath is not null)
        {
            throw new InvalidOperationException("A password file and a password pipe cannot both be used.");
        }

        localBindHost = LoopbackBinding.NormalizeHost(localBindHost);

        var args = new List<string>();
        if (!string.IsNullOrEmpty(puttySessionName))
        {
            // First, so the session settings are in place before any other option is read: the
            // session carries no value copied from "Default Settings", only the safe set.
            args.Add("-load");
            args.Add(puttySessionName);
        }

        args.AddRange(
        [
            "-ssh",
            "-batch", // non-interactive: fail instead of prompting
            "-N", // no shell, tunnel only
            "-a", // never forward an agent, whatever the saved settings say
            "-x", // never forward X11, whatever the saved settings say
            "-L", BuildLocalForwardArgument(localBindHost, localPort, remoteHost, remotePort),
            "-P", gatewayPort.ToString()
        ]);

        // Use TOFU host key fingerprint if available to prevent interactive prompts
        if (!string.IsNullOrEmpty(hostKeyFingerprint))
        {
            args.Add("-hostkey");
            args.Add(hostKeyFingerprint);
        }
        else
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                "PlinkTunnelRunner: launching without -hostkey. " +
                "This should never happen in production paths after the fail-closed refactor.");
        }

        if (!string.IsNullOrEmpty(keyPath))
        {
            args.Add("-i");
            args.Add(keyPath);
        }

        if (passwordPipePath is not null)
        {
            // Emitted raw: the path is built from a fixed prefix and a lower-case hexadecimal name,
            // checked above, so it holds nothing the command line could misread. No file is written.
            args.Add("-pwfile");
            args.Add(passwordPipePath);
        }
        else if (!string.IsNullOrEmpty(password))
        {
            // Write password to a temporary file and use -pwfile.
            // This avoids exposing the password on the command line.
            // Create the file with restricted ACL atomically to eliminate
            // the TOCTOU window between creation and permission enforcement.
            CleanupPasswordFile();
            _pwFilePath = Path.Combine(
                _passwordFileDirectory(),
                $"{PlinkPasswordFileNaming.Prefix}{Guid.NewGuid():N}");

            if (OperatingSystem.IsWindows())
            {
                Heimdall.Core.Security.SecureFileWriter.WriteAndProtect(_pwFilePath, password);
            }
            else
            {
                File.WriteAllText(_pwFilePath, password);
                // Best-effort POSIX permission restriction (mode 0600)
                try
                {
                    File.SetUnixFileMode(_pwFilePath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch (Exception ex)
                {
                    Heimdall.Core.Logging.FileLogger.Warn(
                        $"[PlinkTunnelRunner] Unix file mode restriction failed: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
                }
            }

            args.Add("-pwfile");
            args.Add(_pwFilePath);
        }

        args.Add($"{username}@{gatewayHost}");

        return args;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool IsPasswordPipePath(string path)
    {
        const string fullPrefix = PlinkPasswordPipe.PathPrefix + PlinkPasswordPipe.NamePrefix;
        if (path.Length != fullPrefix.Length + PlinkPasswordPipe.NameHexLength
            || !path.StartsWith(fullPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in path.AsSpan(fullPrefix.Length))
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    private static string BuildLocalForwardArgument(
        string localBindHost,
        int localPort,
        string remoteHost,
        int remotePort)
    {
        // Always explicit: without a bind host, plink binds according to the saved settings
        // (LocalPortAcceptAll), which can mean every interface.
        // An IPv6 target needs brackets, or its colons are read as field separators.
        string target = remoteHost.Contains(':') && !remoteHost.StartsWith('[')
            ? $"[{remoteHost}]"
            : remoteHost;
        return $"{localBindHost}:{localPort}:{target}:{remotePort}";
    }

    private static string ClassifyValidationFailure(Exception ex)
    {
        // ArgumentOutOfRangeException derives from ArgumentException: it is matched first.
        if (ex is ArgumentOutOfRangeException)
        {
            return TunnelMessageKeys.MessageKeyPlinkInvalidPort;
        }

        if (ex is FileNotFoundException)
        {
            return TunnelMessageKeys.MessageKeyPlinkKeyFileNotFound;
        }

        return (ex as ArgumentException)?.ParamName switch
        {
            "gatewayHost" => TunnelMessageKeys.MessageKeyPlinkInvalidGatewayHost,
            "username" => TunnelMessageKeys.MessageKeyPlinkInvalidUsername,
            "remoteHost" => TunnelMessageKeys.MessageKeyPlinkInvalidRemoteHost,
            "keyPath" => TunnelMessageKeys.MessageKeyPlinkInvalidKeyPath,
            _ => TunnelMessageKeys.MessageKeyPlinkValidationFailed
        };
    }

    public static void ValidateConnectionInputs(
        string gatewayHost,
        int gatewayPort,
        string username,
        string? keyPath,
        string remoteHost,
        int remotePort,
        int localPort,
        string localBindHost = LoopbackBinding.DefaultHost)
    {
        if (!IsValidHost(gatewayHost))
        {
            throw new ArgumentException("Invalid gateway host.", nameof(gatewayHost));
        }

        if (!InputValidator.Validate(username, "SshUser"))
        {
            throw new ArgumentException("Invalid SSH username.", nameof(username));
        }

        // IPAddress.TryParse accepts "[::1]:22" and drops the port, so a target that carries
        // one is refused here.
        if (!IsValidHost(remoteHost) || remoteHost.Contains("]:", StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid remote host.", nameof(remoteHost));
        }

        if (!InputValidator.ValidatePortRange(gatewayPort))
        {
            throw new ArgumentOutOfRangeException(nameof(gatewayPort));
        }

        if (!InputValidator.ValidatePortRange(remotePort))
        {
            throw new ArgumentOutOfRangeException(nameof(remotePort));
        }

        if (!InputValidator.ValidatePortRange(localPort))
        {
            throw new ArgumentOutOfRangeException(nameof(localPort));
        }

        LoopbackBinding.NormalizeHost(localBindHost);
        ValidateKeyPath(keyPath);
    }

    internal static void ValidateKeyPath(string? keyPath)
    {
        if (string.IsNullOrWhiteSpace(keyPath))
        {
            return;
        }

        if (keyPath.Contains('\0') || keyPath.Contains('"'))
        {
            throw new ArgumentException("Invalid SSH key path.", nameof(keyPath));
        }

        if (!Path.IsPathRooted(keyPath))
        {
            throw new ArgumentException("SSH key path must be absolute.", nameof(keyPath));
        }

        if (!File.Exists(keyPath))
        {
            throw new FileNotFoundException("SSH key file not found.");
        }
    }

    internal ProcessStartInfo CreateStartInfo(string plinkPath, IReadOnlyList<string> args)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = plinkPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            RedirectStandardOutput = false
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        return startInfo;
    }

    /// <summary>
    /// Match credential-like assignments where the secret is a single token
    /// (<c>password=...</c>, <c>passphrase: ...</c>, <c>secret=...</c>).
    /// </summary>
    private static readonly Regex SingleTokenCredentialPattern = new(
        @"(?i)\b(password|passphrase|secret)\b\s*[:=]?\s*\S+",
        RegexOptions.Compiled);

    /// <summary>
    /// Match credential-like assignments where the secret can span multiple
    /// tokens (<c>token ...</c>, <c>Authorization: Bearer ...</c>). Greedy
    /// to end-of-line so trailing words are not leaked.
    /// </summary>
    private static readonly Regex EndOfLineCredentialPattern = new(
        @"(?i)\b(token|bearer)\b\s*[:=]?\s*.+",
        RegexOptions.Compiled);

    /// <summary>
    /// Match Plink-style credential CLI flags (<c>-pw</c>, <c>-pwfile</c>) and
    /// the value that follows.
    /// </summary>
    private static readonly Regex PlinkCredentialFlagPattern = new(
        @"(?i)-pw(?:file)?\s+\S+",
        RegexOptions.Compiled);

    /// <summary>
    /// Match the line plink prints on every start (<c>Using username "name".</c>): the name is the
    /// account the user signs in with and does not belong in a log.
    /// </summary>
    private static readonly Regex PlinkUsernameLinePattern = new(
        @"(?i)(Using username\s+"")[^""]*("")",
        RegexOptions.Compiled);

    private const string RedactedMarker = "[REDACTED]";

    internal static string SanitizeForLog(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(line.Length);
        foreach (var c in line)
        {
            // Replace non-tab control characters to preserve log readability and structure.
            if ((c < 32 && c != '\t') || c == 127)
            {
                builder.Append('?');
            }
            else
            {
                builder.Append(c);
            }
        }

        // Redact known secret-bearing patterns. Done after the control-char
        // pass so attackers cannot smuggle a regex break via embedded \0 etc.
        var redacted = PlinkCredentialFlagPattern.Replace(builder.ToString(), RedactedMarker);
        redacted = PlinkUsernameLinePattern.Replace(redacted, "$1" + RedactedMarker + "$2");
        redacted = EndOfLineCredentialPattern.Replace(redacted, RedactedMarker);
        redacted = SingleTokenCredentialPattern.Replace(redacted, RedactedMarker);

        const int maxLength = 256;
        if (redacted.Length <= maxLength)
        {
            return redacted;
        }

        return $"{redacted[..maxLength]} [...]";
    }

    private static bool IsValidHost(string host)
    {
        return !string.IsNullOrWhiteSpace(host)
            && (InputValidator.ValidateDomain(host) || IPAddress.TryParse(host, out _));
    }

    /// <summary>
    /// Waits for the local forwarded port to be owned by the process Heimdall started.
    /// Uses a retry loop with configurable attempts and interval. The port is probed
    /// before the first wait, not after it: plink binds its listener within a few
    /// milliseconds of starting, and a loop that slept first charged every fallback
    /// connect a full interval (two seconds by default) during which the plaintext
    /// password file, already consumed by plink, still sat on disk.
    /// </summary>
    private async Task<TcpListenerOwnership> WaitForPortBindAsync(
        int localPort,
        string localBindHost,
        int expectedProcessId,
        CancellationToken cancellationToken)
    {
        TcpListenerOwnership ownership = TcpListenerOwnership.NothingListening;
        for (int attempt = 0; attempt < PortCheckMaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (attempt > 0)
            {
                await Task.Delay(_portCheckInterval, cancellationToken).ConfigureAwait(false);
            }

            ownership = _listenerOwnershipProbe.Probe(
                localBindHost,
                localPort,
                expectedProcessId);
            Core.Logging.FileLogger.Info(
                $"Plink listener ownership bind={localBindHost}:{localPort} expectedPid={expectedProcessId} outcome={ownership}");
            if (ownership is TcpListenerOwnership.OwnedByExpectedProcess
                or TcpListenerOwnership.ListeningBeyondBindAddress)
            {
                return ownership;
            }

            // A plink that has exited will never bind the port. Waiting out the remaining
            // attempts cost every refused sign-in about half a minute.
            if (_process is { HasExited: true })
            {
                return ownership;
            }
        }

        return ownership;
    }

    /// <summary>
    /// Waits, without blocking a thread, for the stderr drain of a plink that has exited to read
    /// to the end of the pipe, at most <see cref="ExitedDrainTimeout"/>.
    /// </summary>
    private async Task WaitForExitedDrainAsync(CancellationToken cancellationToken)
    {
        if (_drainTask is not Task drain)
        {
            return;
        }

        try
        {
            await drain.WaitAsync(ExitedDrainTimeout, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Core.Logging.FileLogger.Debug("[PlinkTunnelRunner] stderr drain still reading after plink exited");
        }
    }

    /// <summary>
    /// Builds the result for a plink that exited before it opened the tunnel, named from what it
    /// wrote to stderr, or null when what it wrote names no cause. Called after
    /// <see cref="Stop"/>, which has joined the stderr drain.
    /// </summary>
    private PlinkTunnelResult? TryBuildExitedEarlyResult(int exitCode)
    {
        List<string> stderr = [.. _recentStderr];
        SshFailureCode code = PlinkStderrClassifier.Classify(stderr);
        if (code == SshFailureCode.Unknown)
        {
            return null;
        }

        string lastLine = stderr.Count > 0 ? stderr[^1] : string.Empty;
        string message = $"Plink exited with code {exitCode} before opening the tunnel: {lastLine}";
        Core.Logging.FileLogger.Error(
            $"Plink exited with code {exitCode} before opening the tunnel: failure code {code}.");
        return new PlinkTunnelResult(false, message, code)
        {
            MessageKey = TunnelMessageKeys.MessageKeyPlinkExitedEarly,
            MessageArguments = [exitCode, lastLine]
        };
    }

    private static SshFailureCode ToFailureCode(TcpListenerOwnership ownership)
    {
        return ownership switch
        {
            TcpListenerOwnership.OwnedByDifferentProcess =>
                SshFailureCode.TunnelPortOwnedByDifferentProcess,
            TcpListenerOwnership.NothingListening =>
                SshFailureCode.TunnelPortNotListening,
            TcpListenerOwnership.Indeterminate or TcpListenerOwnership.ListeningBeyondBindAddress =>
                SshFailureCode.TunnelPortOwnershipIndeterminate,
            _ => throw new ArgumentOutOfRangeException(nameof(ownership), ownership, null)
        };
    }

    /// <summary>
    /// Closes the password pipe of this start, if one was created. Each start creates its own pipe
    /// and a pipe is never served twice.
    /// </summary>
    private void ReleasePasswordPipe()
    {
        PlinkPasswordPipe? pipe = _passwordPipe;
        _passwordPipe = null;
        if (pipe is not null && OperatingSystem.IsWindows())
        {
            pipe.Dispose();
        }
    }

    /// <summary>
    /// Deletes the temporary password file if one was created.
    /// </summary>
    private void CleanupPasswordFile()
    {
        string? passwordFilePath = _pwFilePath;
        if (passwordFilePath is null)
        {
            return;
        }

        try
        {
            File.Delete(passwordFilePath);
            _pwFilePath = null;
        }
        catch (IOException ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn($"[PlinkTunnelRunner] CleanupPasswordFile: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn($"[PlinkTunnelRunner] CleanupPasswordFile: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }
    }
}
