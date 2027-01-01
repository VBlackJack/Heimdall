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

using System.IO;
using Heimdall.App.Services;
using Heimdall.App.Views.EmbeddedRdp;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;

namespace Heimdall.App.Services.Handlers;

/// <summary>
/// Handles RDP connection logic.
/// </summary>
internal sealed class RdpHandler : IProtocolHandler
{
    private readonly ITunnelService _tunnelService;
    private readonly ConnectionStateMachine _connectionSm;
    private readonly LocalizationManager _localizer;
    private readonly IRdpExternalClientLauncher _externalClientLauncher;
    private readonly ICredentialGuardService _credentialGuardService;
    private readonly IRdpCredentialManager _credentialManager;
    private readonly Func<string?, string?> _decryptPassword;
    private readonly RdpCredentialAutofillOperation _credentialAutofill;
    private readonly Action<string> _deleteRdpFile;
    private readonly Func<TimeSpan, Task> _artifactCleanupDelay;
    private readonly Action _sweepStaleRdpArtifacts;
    private readonly Action<string, string> _writeProtectedRdpFile;
    private readonly Func<bool> _sessionSignOnMayApply;

    /// <summary>
    /// The deferred cleanups that have not run yet, keyed by artifact path. Consulted by
    /// <see cref="FlushPendingCleanups"/> so an application exit inside the cleanup window does
    /// not strand the credential the way a crash would.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PendingRdpCleanup> _pendingCleanups =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Prefix of every temporary .rdp artifact this handler creates.</summary>
    internal const string RdpArtifactFileNamePrefix = "heimdall_";

    /// <summary>Extension of every temporary .rdp artifact this handler creates.</summary>
    internal const string RdpArtifactFileExtension = ".rdp";

    /// <summary>
    /// Search pattern for the launch-time sweep. Derived from the same two constants the
    /// artifact name is built from, so producer and janitor cannot drift apart.
    /// </summary>
    internal const string RdpArtifactSearchPattern =
        RdpArtifactFileNamePrefix + "*" + RdpArtifactFileExtension;

    /// <summary>Upper bound on the number of files one launch-time sweep may examine.</summary>
    internal const int MaxSweptRdpArtifactsPerLaunch = 256;

    /// <summary>
    /// Age at which the launch-time sweep treats a temporary .rdp artifact as orphaned.
    /// Well above the 60 s ceiling the settings schema allows for
    /// RdpArtifactCleanupDelayMs, so a deferred cleanup still in flight is never raced.
    /// </summary>
    internal static readonly TimeSpan StaleRdpArtifactMaxAge = TimeSpan.FromHours(1);

    /// <summary>
    /// Log reason shared by both in-flight refusals, so the log does not reveal whether the
    /// account or the password differed.
    /// </summary>
    private const string EarlierLaunchInFlightLogReason =
        "an earlier launch to this host is still in flight";

    public RdpHandler(
        ITunnelService tunnelService,
        ConnectionStateMachine connectionSm,
        LocalizationManager localizer,
        IRdpExternalClientLauncher externalClientLauncher,
        ICredentialGuardService? credentialGuardService = null,
        IRdpCredentialManager? credentialManager = null,
        Func<string?, string?>? decryptPassword = null,
        RdpCredentialAutofillOperation? credentialAutofill = null,
        Action<string>? deleteRdpFile = null,
        Func<TimeSpan, Task>? artifactCleanupDelay = null,
        Action? sweepStaleRdpArtifacts = null,
        Action<string, string>? writeProtectedRdpFile = null,
        Func<bool>? sessionSignOnMayApply = null)
    {
        _tunnelService = tunnelService;
        _connectionSm = connectionSm;
        _localizer = localizer;
        _externalClientLauncher = externalClientLauncher;
        _credentialGuardService = credentialGuardService ?? new CredentialGuardService();
        _credentialManager = credentialManager ?? new RdpCredentialManager();
        _decryptPassword = decryptPassword ?? ConnectionHelpers.DecryptPassword;
        _credentialAutofill = credentialAutofill
            ?? ((processId, host, secret, timeout, cancellationToken) =>
                Heimdall.Rdp.CredentialAutofill.WaitAndFillAsync(processId, host, secret, timeout, cancellationToken));
        _deleteRdpFile = deleteRdpFile ?? File.Delete;
        _artifactCleanupDelay = artifactCleanupDelay ?? (delay => Task.Delay(delay));
        _sweepStaleRdpArtifacts = sweepStaleRdpArtifacts ?? SweepStaleArtifactsBeforeLaunch;
        _writeProtectedRdpFile = writeProtectedRdpFile ?? Core.Security.SecureFileWriter.WriteAndProtect;
        _sessionSignOnMayApply = sessionSignOnMayApply ?? new Heimdall.Rdp.WindowsSessionSignOnPolicy().MayApply;
    }

    /// <summary>Formats a locale key for the neutral failure sentence of <see cref="RdpFailureDetail"/>.</summary>
    private string FormatFailureDetail(string key, object[] args) => _localizer.Format(key, args);

    /// <summary>
    /// Reclaims what earlier processes left behind: the temporary .rdp files in the temp
    /// directory and the Credential Manager entries written for them. Never throws.
    /// </summary>
    /// <remarks>
    /// Called at application startup, off the startup path, as well as before every external
    /// launch. The deferred cleanup only runs while Heimdall lives, and both halves of a launch
    /// outlive a crash; a stranded credential is the more expensive of the two, since it stays
    /// readable until the Windows session ends.
    /// </remarks>
    public static void SweepStaleArtifactsAtStartup()
    {
        SweepStaleRdpArtifactsInTempDirectory();
        SweepStaleOwnedCredentials();
    }

    private void SweepStaleArtifactsBeforeLaunch()
    {
        SweepStaleRdpArtifactsInTempDirectory();
        try
        {
            int deleted = _credentialManager.SweepStaleCredentials(Core.Logging.FileLogger.Warn);
            if (deleted > 0)
            {
                Core.Logging.FileLogger.Info($"Stale RDP launch sweep removed {deleted} orphaned Windows store entr{(deleted == 1 ? "y" : "ies")}");
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"Stale RDP credential sweep threw: {ex.GetType().FullName}");
        }
    }

    /// <summary>
    /// The account name the Windows credential is stored under. The client looks the entry up with
    /// the domain it reads from the .rdp file, so a domain kept in its own field has to be part of it.
    /// </summary>
    private static string QualifyUserName(string userName, string? domain) =>
        string.IsNullOrWhiteSpace(domain) || userName.Contains('\\') || userName.Contains('@')
            ? userName
            : $"{domain.Trim()}\\{userName}";

    /// <summary>
    /// The native error number of a failed process start, which tells apart the causes that share
    /// one HResult. A number only, never the text of the exception.
    /// </summary>
    private static string NativeErrorCodeSuffix(Exception ex)
        => ex is System.ComponentModel.Win32Exception win32 ? $" native={win32.NativeErrorCode}" : string.Empty;

    private static void SweepStaleOwnedCredentials()
    {
        try
        {
            int deleted = Heimdall.Rdp.CredentialManagerHelper.SweepStaleOwnedCredentials(Core.Logging.FileLogger.Warn);
            if (deleted > 0)
            {
                Core.Logging.FileLogger.Info($"Stale RDP launch sweep removed {deleted} orphaned Windows store entr{(deleted == 1 ? "y" : "ies")}");
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"Stale RDP credential sweep threw: {ex.GetType().FullName}");
        }
    }

    /// <summary>
    /// Runs every deferred cleanup now, for an application that is exiting.
    /// </summary>
    /// <remarks>
    /// The delayed cleanup is a task nobody awaits, so it dies with the process. Running it here
    /// costs the client that is still negotiating its credential, which the delay exists to
    /// protect; but the process is leaving and the alternative is a password left in the
    /// Credential Manager until logoff. Each entry is released once: the delayed task finds it
    /// gone and does nothing.
    /// </remarks>
    /// <returns>The number of cleanups run.</returns>
    public int FlushPendingCleanups()
    {
        int flushed = 0;
        foreach (string artifactPath in _pendingCleanups.Keys)
        {
            if (_pendingCleanups.TryRemove(artifactPath, out PendingRdpCleanup? pending))
            {
                RunCleanup(pending);
                flushed++;
            }
        }

        if (flushed > 0)
        {
            Core.Logging.FileLogger.Info($"RDP cleanup flushed {flushed} pending launch artifact(s) at exit");
        }

        return flushed;
    }

    public string Protocol => "RDP";

    /// <summary>
    /// Establishes an RDP connection, optionally through an SSH tunnel.
    /// Returns a result containing the tunnel local port (for embedded RDP)
    /// or null on failure.
    /// </summary>
    public async Task<ConnectionResult> ConnectAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct,
        RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(settings);

        // Log lines name the connection by its profile's short id, never by its display name,
        // host or gateway host (see LogIdentity).
        string profileTag = Core.Logging.LogIdentity.Profile(server.InventoryProfileId);
        Core.Logging.FileLogger.Info(
            $"ConnectRdpAsync: {profileTag} {Core.Logging.LogIdentity.Gateway(server.SshGatewayId)}");
        _connectionSm.TryTransition(server.Id, ConnectionState.ValidatingConfig);

        var rdpMode = ResolveEffectiveMode(server, rdpModeOverride);
        var isEmbedded = string.Equals(rdpMode, "Embedded", StringComparison.OrdinalIgnoreCase);
        Core.Logging.FileLogger.Info($"RDP mode: {rdpMode}");

        // Every launch is checked, embedded or through mstsc: an external launch that skipped
        // the check would walk around the setting with one click.
        if (settings.RequireCredentialGuard)
        {
            CredentialGuardStatus credentialGuard =
                await _credentialGuardService.GetStatusAsync(ct).ConfigureAwait(false);
            if (credentialGuard.State is not CredentialGuardState.Active)
            {
                if (credentialGuard.State is CredentialGuardState.Indeterminate)
                {
                    Core.Logging.FileLogger.Warn(
                        _localizer.Format(
                            "LogCredentialGuardCheckFailed",
                            credentialGuard.FailureReason ?? "unknown error"));
                }

                Core.Logging.FileLogger.Warn(
                    _localizer.Format("LogEmbeddedCredentialGuardBlocked", profileTag));
                return new ConnectionResult(
                    false,
                    _localizer["ErrorEmbeddedCredentialGuardRequired"],
                    null);
            }
        }

        TunnelSetupOutcome tunnelOutcome = await _tunnelService.SetupTunnelIfNeededAsync(
                server,
                server.RemotePort,
                settings,
                ct,
                preferDistinctLoopback: !isEmbedded)
            .ConfigureAwait(false);
        var (tunnelOk, usesTunnel, targetHost, targetPort, tunnelError) = tunnelOutcome;
        long tunnelLeaseId = tunnelOutcome.TunnelLeaseId;

        if (!tunnelOk)
        {
            return new ConnectionResult(
                false,
                tunnelError,
                null,
                RdpSessionDiagnosticFactory.CreateTunnelFailure(tunnelError));
        }

        _connectionSm.TryTransition(server.Id, ConnectionState.LaunchingRdp);

        if (isEmbedded)
        {
            int? effectiveTunnelPort = usesTunnel ? targetPort : null;

            // The route travels as text the tunnel layer composed when the tunnel was dialled,
            // not as a settings instance to be read later. The pane otherwise reads the gateway
            // list at materialisation time, which is a later instant and a different clone: a
            // gateway edited during the establishment delay then names one machine in the
            // certificate question while the certificate arrived from another.
            //
            // It is equally the answer for a REUSED tunnel, which an earlier connection opened
            // and this one only borrows. Carrying the settings this connection read would name
            // its own chain for a wire it did not dial; carrying nothing - which is what shipped
            // - left two identically named profiles reaching two different sites with no line at
            // all to tell them apart, which is the confusion the line exists to end.
            return new ConnectionResult(
                true,
                null,
                new RdpSessionResult(server, effectiveTunnelPort, tunnelOutcome.GatewayRoute));
        }

        string? rdpPassword = null;
        bool releaseTunnel = usesTunnel;
        string? warning = null;
        string? credentialCleanupTarget = null;
        string? credentialOwnershipMarker = null;
        string? rdpArtifactPath = null;
        bool deferredCleanupScheduled = false;
        try
        {
            string rdpHost = targetHost;
            int rdpPort = targetPort;

            // Resolved before the credential is staged: the same options decide both the
            // server-authentication level the .rdp file carries and whether a password may
            // be handed to that client at all.
            var redirections = RdpProfileResolver.BuildRedirections(server, settings);
            bool clientAuthenticatesServer = Heimdall.Rdp.RdpAuthenticationResolver
                .Resolve(redirections.Nla, redirections.StrictServerAuthentication)
                .AuthenticatesServer;

            bool hasStoredSecret = !string.IsNullOrEmpty(server.RdpUsername) &&
                !string.IsNullOrEmpty(server.RdpPasswordEncrypted);
            if (hasStoredSecret && !clientAuthenticatesServer)
            {
                // With NLA off the .rdp file asks mstsc to check the server and warn on failure
                // (level 2), but the user can click through that warning and this path has no
                // certificate gate of its own. Neither staging the entry nor filling the
                // prompt: the user types the password into the client, knowingly.
                Core.Logging.FileLogger.Warn(
                    $"RDP external launch for {profileTag}: server authentication is off, sign-in left to the client");
                warning = _localizer["RdpExternalNoServerAuthenticationNotice"];
            }
            else if (!string.IsNullOrEmpty(server.RdpUsername) &&
                !string.IsNullOrEmpty(server.RdpPasswordEncrypted))
            {
                rdpPassword = _decryptPassword(server.RdpPasswordEncrypted);
                if (rdpPassword is null)
                {
                    throw new InvalidOperationException(_localizer["RdpErrorDecryptPassword"]);
                }

                string credentialTarget = $"TERMSRV/{rdpHost}";
                string ownershipMarker = _credentialManager.CreateOwnershipMarker();
                if (!_credentialManager.WriteDomainCredential(
                    credentialTarget,
                    QualifyUserName(server.RdpUsername, server.RdpDomain),
                    rdpPassword,
                    ownershipMarker,
                    out Heimdall.Rdp.DomainCredentialWriteOutcome credentialOutcome,
                    out string? credentialError))
                {
                    Core.Logging.FileLogger.Warn(
                        $"Failed to store RDP credentials: {credentialError ?? "unknown error"}");
                    return new ConnectionResult(
                        false,
                        _localizer["RdpErrorStoreCredentials"],
                        null,
                        RdpSessionDiagnosticFactory.FromCredentialWriteFailure(credentialError));
                }

                switch (credentialOutcome)
                {
                    case Heimdall.Rdp.DomainCredentialWriteOutcome.Written:
                        credentialCleanupTarget = credentialTarget;
                        credentialOwnershipMarker = ownershipMarker;
                        break;

                    case Heimdall.Rdp.DomainCredentialWriteOutcome.ExistingEntryKept:
                        warning = _localizer["RdpExistingWindowsCredentialNotice"];
                        rdpPassword = null;
                        break;

                    case Heimdall.Rdp.DomainCredentialWriteOutcome.LaunchInFlightForAnotherAccount:
                        // The entry an earlier launch of this process staged for another account
                        // is still waiting to be read. Launching now would open this session as
                        // that account, so the user retries once the earlier launch has consumed it.
                        Core.Logging.FileLogger.Warn(
                            $"RDP launch for {profileTag} refused: {EarlierLaunchInFlightLogReason}");
                        return new ConnectionResult(
                            false,
                            _localizer["RdpErrorLaunchInFlightForAnotherAccount"],
                            null);

                    case Heimdall.Rdp.DomainCredentialWriteOutcome.LaunchInFlightWithAnotherPassword:
                        Core.Logging.FileLogger.Warn(
                            $"RDP launch for {profileTag} refused: {EarlierLaunchInFlightLogReason}");
                        return new ConnectionResult(
                            false,
                            _localizer["RdpErrorLaunchInFlightWithAnotherPassword"],
                            null);

                    default:
                        Core.Logging.FileLogger.Warn(
                            $"RDP launch for {profileTag} refused: unknown credential staging outcome");
                        return new ConnectionResult(
                            false,
                            _localizer["RdpErrorStoreCredentials"],
                            null);
                }
            }

            // The deferred cleanup below only runs while this process lives, so a crash or a
            // shutdown inside the cleanup window strands the artifact. Reclaim what earlier
            // runs left behind before adding one more file to %TEMP%.
            _sweepStaleRdpArtifacts();

            var rdpFile = Path.Combine(
                Path.GetTempPath(),
                $"{RdpArtifactFileNamePrefix}{server.Id}_{Guid.NewGuid():N}{RdpArtifactFileExtension}");
            // Take ownership of the artifact path as soon as it exists, so every early
            // return below deletes it synchronously before ConnectAsync hands back.
            rdpArtifactPath = rdpFile;
            var resolution = RdpProfileResolver.ResolveResolution(server, settings);
            if (resolution.EmitDisabledMultiMonitor)
            {
                redirections.MultiMonitor = false;
            }

            // A launch that brings no password of its own must not sign in with another launch's
            // entry. With server authentication off the client reads no entry at all.
            bool promptForCredentials = !hasStoredSecret && clientAuthenticatesServer
                && MustPromptForCredentials(rdpHost);

            var rdpContent = Heimdall.Rdp.RdpFileGenerator.Generate(new Heimdall.Rdp.RdpFileOptions
            {
                Host = rdpHost,
                Port = rdpPort,
                Username = server.RdpUsername,
                Domain = string.IsNullOrWhiteSpace(server.RdpDomain) ? null : server.RdpDomain,
                Width = resolution.Width,
                Height = resolution.Height,
                ColorDepth = RdpProfileResolver.ResolveColorDepth(server, settings),
                FullScreen = server.RdpFullScreen,
                ScreenMode = resolution.ScreenMode,
                MultiMonitor = resolution.MultiMonitor,
                EmitDisabledMultiMonitor = resolution.EmitDisabledMultiMonitor,
                SmartSizing = resolution.SmartSizing,
                SelectedMonitorIndices = resolution.SelectedMonitorIndices,
                AdminMode = server.RdpAdminMode,
                GatewayHostname = server.RdpGateway,
                Redirections = redirections,
                PromptForCredentials = promptForCredentials
            });

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    _writeProtectedRdpFile(rdpFile, rdpContent);
                }
                catch (Exception swEx)
                {
                    Core.Logging.FileLogger.Error(
                        $"Atomic ACL write failed for .rdp file; launch stopped: {swEx.GetType().Name} 0x{swEx.HResult:X8}");
                    return new ConnectionResult(
                        false,
                        _localizer["RdpErrorRdpFileWrite"],
                        null,
                        RdpSessionDiagnosticFactory.FromRdpFileWriteException(swEx, FormatFailureDetail));
                }
            }
            else
            {
                try
                {
                    await File.WriteAllTextAsync(rdpFile, rdpContent, ct).ConfigureAwait(false);
                }
                catch (Exception writeEx)
                {
                    Core.Logging.FileLogger.Error($"Failed to write .rdp file: {writeEx.GetType().Name} 0x{writeEx.HResult:X8}");
                    return new ConnectionResult(
                        false,
                        _localizer["RdpErrorRdpFileWrite"],
                        null,
                        RdpSessionDiagnosticFactory.FromRdpFileWriteException(writeEx, FormatFailureDetail));
                }
            }

            ILaunchedRdpClientProcess? mstscProcess;
            try
            {
                mstscProcess = _externalClientLauncher.Launch(rdpFile);
            }
            catch (Exception launchEx)
            {
                Core.Logging.FileLogger.Error($"RDP launch failed: {launchEx.GetType().Name} 0x{launchEx.HResult:X8}{NativeErrorCodeSuffix(launchEx)}");
                return new ConnectionResult(
                    false,
                    _localizer["RdpErrorMstscLaunch"],
                    null,
                    RdpSessionDiagnosticFactory.FromMstscLaunchException(launchEx, FormatFailureDetail));
            }

            if (mstscProcess is null)
            {
                var launchEx = new RdpLocalizedFailureException(_localizer["RdpErrorMstscLaunch"]);
                Core.Logging.FileLogger.Error($"RDP launch failed: {launchEx.GetType().Name} 0x{launchEx.HResult:X8}");
                return new ConnectionResult(
                    false,
                    launchEx.Message,
                    null,
                    RdpSessionDiagnosticFactory.FromMstscLaunchException(launchEx, FormatFailureDetail));
            }

            var mstscPid = mstscProcess.Id;
            Core.Logging.FileLogger.Info(
                $"Launched mstsc.exe PID={mstscPid} for {profileTag}");

            var serverIdForExitClosure = server.Id;
            var stateMachineForExitClosure = _connectionSm;

            bool mayFillPrompt = Heimdall.Rdp.RdpPromptFillPolicy.MayFill(server.RdpGateway);
            if (!mayFillPrompt)
            {
                Core.Logging.FileLogger.Info(
                    $"RDP prompts left to the user: the profile names an RD Gateway {profileTag}");
            }

            // Owned by the autofill task below, which disposes it when the fill returns.
            // Created before the Exited handler is registered so the handler can stop the
            // watcher the moment the client is gone.
            CancellationTokenSource? autofillCancellation =
                mayFillPrompt && !string.IsNullOrEmpty(rdpPassword) && mstscPid > 0
                    ? new CancellationTokenSource()
                    : null;

            // Completed by the Exited handler on every path, so whoever follows the client can
            // move its tab on. Continuations run asynchronously: the handler runs on a pool
            // thread that must not execute a subscriber's code inline.
            TaskCompletionSource exitSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

            mstscProcess.Exited += (_, _) =>
            {
                try
                {
                    var exitCode = -1;
                    try
                    {
                        exitCode = mstscProcess.ExitCode;
                    }
                    catch (InvalidOperationException)
                    {
                        // The process may already be cleaned up by the OS.
                    }

                    Core.Logging.FileLogger.Info(
                        $"External mstsc.exe exited PID={mstscPid} ExitCode={exitCode} {profileTag}");

                    try
                    {
                        // Once the client is gone the watcher can only keep sweeping the desktop
                        // with a live plaintext password, for a prompt that will never appear.
                        autofillCancellation?.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // The autofill task already finished and disposed its own source.
                    }
                    catch (Exception ex)
                    {
                        Core.Logging.FileLogger.Warn(
                            $"Autofill watcher cancellation on mstsc.exe exit failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                    }

                    try
                    {
                        // By now the pipeline may have torn the entry down: ending only a tracked
                        // session keeps this from bringing back an entry nothing removes.
                        stateMachineForExitClosure.TryEndSession(
                            serverIdForExitClosure,
                            errorMessage: null);
                    }
                    catch (Exception ex)
                    {
                        Core.Logging.FileLogger.Warn(
                            $"State transition on mstsc.exe exit failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                    }

                    try
                    {
                        ReleaseTunnelIfNeeded(usesTunnel, targetPort, tunnelLeaseId);
                    }
                    catch (Exception ex)
                    {
                        Core.Logging.FileLogger.Warn(
                            $"Tunnel release on mstsc.exe exit failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                    }
                }
                finally
                {
                    exitSignal.TrySetResult();

                    try
                    {
                        mstscProcess.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Core.Logging.FileLogger.Warn($"mstsc.exe Process.Dispose failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                    }
                }
            };
            releaseTunnel = false;
            mstscProcess.EnableRaisingEvents = true;
            _connectionSm.TryTransition(server.Id, ConnectionState.LaunchedExternalClient);

            if (autofillCancellation is not null)
            {
                // CredentialAutofill zeroes its char[] buffer after use, but this
                // closure string and its transient UI strings remain heap-resident
                // until GC; that is inherent to .NET immutable strings.
                string autofillPassword = rdpPassword!;
                CancellationTokenSource autofillCancellationForTask = autofillCancellation;
                // Autofill must outlive ConnectAsync: the connect-scoped token is cancelled
                // when ConnectAsync returns. It is bounded instead by its own timeout and by
                // this per-launch source, which the Exited handler above cancels.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var autofillTimeout = TimeSpan.FromMilliseconds(settings.RdpCredentialAutofillTimeoutMs);
                        var filled = await _credentialAutofill(
                                mstscPid,
                                rdpHost,
                                autofillPassword,
                                autofillTimeout,
                                autofillCancellationForTask.Token)
                            .ConfigureAwait(false);
                        if (!filled)
                        {
                            Core.Logging.FileLogger.Warn(
                                $"External RDP CredUI autofill timed out for {profileTag}");
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Expected: the external client exited before the prompt appeared, or
                        // the fill already completed. Not logged - the Info/Debug regime bans
                        // this vocabulary, and the client exit is already recorded above.
                    }
                    catch (Exception ex)
                    {
                        Core.Logging.FileLogger.Warn($"External RDP CredUI autofill failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                    }
                    finally
                    {
                        // The fill has returned: nothing else may scan the desktop with
                        // this password, and the source has no other owner.
                        autofillCancellationForTask.Cancel();
                        autofillCancellationForTask.Dispose();
                    }
                }, CancellationToken.None);
            }

            var cleanupDelay = TimeSpan.FromMilliseconds(settings.RdpArtifactCleanupDelayMs);

            // Registered here, before the task starts, so an exit flush that runs between this
            // return and the task's first instruction still finds the entry to release.
            PendingRdpCleanup pendingCleanup = new(rdpFile, credentialCleanupTarget, credentialOwnershipMarker);
            _pendingCleanups[rdpFile] = pendingCleanup;
            _ = Task.Run(async () =>
            {
                try
                {
                    await CleanupRdpArtifactsAsync(pendingCleanup, cleanupDelay).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Core.Logging.FileLogger.Warn($"RDP cleanup failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                }
            }, CancellationToken.None);
            deferredCleanupScheduled = true;

            return new ConnectionResult(true, null, null, Warning: warning, ExternalClientExited: exitSignal.Task);
        }
        catch (Heimdall.Rdp.RdpGatewayAttestationException gex)
        {
            Core.Logging.FileLogger.Error($"RDP gateway attestation failed: {gex.GetType().Name} 0x{gex.HResult:X8}");
            return new ConnectionResult(
                false,
                _localizer["RdpGatewayAttestationFailed"],
                null,
                RdpSessionDiagnosticFactory.FromGenericException(gex, FormatFailureDetail));
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error($"RDP launch failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return new ConnectionResult(
                false,
                _localizer["RdpErrorLaunchFailed"],
                null,
                RdpSessionDiagnosticFactory.FromGenericException(ex, FormatFailureDetail));
        }
        finally
        {
            if (!deferredCleanupScheduled)
            {
                // Both helpers are non-throwing, so neither cleanup can be starved by
                // the other and neither can mask the ConnectionResult built above.
                if (credentialCleanupTarget is not null &&
                    credentialOwnershipMarker is not null)
                {
                    ReleaseOwnedCredential(credentialCleanupTarget, credentialOwnershipMarker);
                }

                if (rdpArtifactPath is not null)
                {
                    DeleteRdpArtifact(rdpArtifactPath);
                }
            }

            rdpPassword = null;
            ReleaseTunnelIfNeeded(releaseTunnel, targetPort, tunnelLeaseId);
        }
    }

    // Decided from what is stored now and written into the file, never from how long ago another
    // launch staged its entry: the client reads the entry when it connects, and a window of its
    // own left open can hold the connection for any time.
    private bool MustPromptForCredentials(string host)
    {
        Heimdall.Rdp.RdpClientStoredEntry entry = Heimdall.Rdp.RdpClientStoredEntry.None;
        try
        {
            entry = _credentialManager.FindEntryForRdpClient(host);
        }
        catch (Exception)
        {
            // Silent on purpose, like the policy read below: only a launch without a stored
            // password comes here, so any line about it would tell that the profile has none.
            // Nothing is lost, the entry stays None and the launch goes the cautious way.
        }

        return entry switch
        {
            Heimdall.Rdp.RdpClientStoredEntry.StagedByHeimdall => true,
            Heimdall.Rdp.RdpClientStoredEntry.SavedOutsideHeimdall => false,
            // Nothing stored: the user is asked anyway, unless a policy lets Windows sign in by
            // itself, and then the question would be new.
            _ => !_sessionSignOnMayApply()
        };
    }

    // The lease names the one reference this connect took, so giving it back here and again
    // from the pane close that follows a failed connect releases it only once.
    private void ReleaseTunnelIfNeeded(bool usesTunnel, int tunnelLocalPort, long tunnelLeaseId)
    {
        if (!usesTunnel || tunnelLocalPort <= 0)
        {
            return;
        }

        _tunnelService.ReleaseTunnelReference(tunnelLocalPort, tunnelLeaseId);
    }

    /// <summary>
    /// Resolves the RDP mode for this launch without mutating the profile.
    /// </summary>
    internal static string ResolveEffectiveMode(
        ServerProfileDto server,
        RdpModeOverride rdpModeOverride)
    {
        ArgumentNullException.ThrowIfNull(server);

        return rdpModeOverride switch
        {
            RdpModeOverride.ForceEmbedded => "Embedded",
            RdpModeOverride.ForceExternal => "External",
            _ => server.RdpMode ?? "Embedded"
        };
    }

    /// <summary>
    /// Cleans up the temporary .rdp file and CredMan entry after a delay.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The delay takes no cancellation token, deliberately. The cleanup has to outlive
    /// the connect scope that started it: mstsc is still reading the file and still
    /// negotiating with the credential when the handler returns, so a deletion brought
    /// forward pulls both out from under a live client.
    /// </para>
    /// <para>
    /// Cancellation is the wrong shape for that, whichever way it is wired. Awaiting the
    /// delay with a token makes a cancel run the cleanup EARLIER, which is the failure
    /// it is meant to prevent; skipping the cleanup on cancel leaves the credential in
    /// CredMan instead. The only teardown that must be prompt is the exit flush, and it
    /// reaches this work by removing the entry from <c>_pendingCleanups</c>, not by
    /// cancelling anything.
    /// </para>
    /// <para>
    /// The previous wording justified this with a token "cancelled when the command is
    /// re-executed". No such cancellation exists anywhere on this path; the reason above
    /// is the real one.
    /// </para>
    /// </remarks>
    private async Task CleanupRdpArtifactsAsync(PendingRdpCleanup pending, TimeSpan cleanupDelay)
    {
        await _artifactCleanupDelay(cleanupDelay).ConfigureAwait(false);

        // Whoever removes the entry runs the cleanup, so an exit flush that got there first
        // leaves nothing for this task to do.
        if (_pendingCleanups.TryRemove(pending.RdpFile, out _))
        {
            RunCleanup(pending);
        }
    }

    private void RunCleanup(PendingRdpCleanup pending)
    {
        DeleteRdpArtifact(pending.RdpFile);

        if (pending.CredentialTarget is not null && pending.OwnershipMarker is not null)
        {
            ReleaseOwnedCredential(pending.CredentialTarget, pending.OwnershipMarker);
        }
    }

    /// <summary>One launch's artifacts awaiting their deferred cleanup.</summary>
    private sealed record PendingRdpCleanup(
        string RdpFile,
        string? CredentialTarget,
        string? OwnershipMarker);

    private static void SweepStaleRdpArtifactsInTempDirectory()
    {
        SweepStaleRdpArtifacts(
            Path.GetTempPath(),
            StaleRdpArtifactMaxAge,
            DateTime.UtcNow,
            File.Delete);
    }

    /// <summary>
    /// Removes temporary .rdp artifacts an earlier process left behind. The deferred
    /// cleanup only runs while Heimdall lives, so a crash or a shutdown inside the cleanup
    /// window strands the file; this bounded sweep is the janitor that reclaims it. Never
    /// throws, and only touches files older than <paramref name="maxAge"/> so a cleanup
    /// still in flight - in this process or another instance - is left alone.
    /// </summary>
    /// <returns>The number of artifacts deleted.</returns>
    internal static int SweepStaleRdpArtifacts(
        string directory,
        TimeSpan maxAge,
        DateTime utcNow,
        Action<string> deleteFile)
    {
        ArgumentNullException.ThrowIfNull(deleteFile);

        int deleted = 0;
        int examined = 0;
        try
        {
            foreach (string path in Directory.EnumerateFiles(directory, RdpArtifactSearchPattern))
            {
                if (examined >= MaxSweptRdpArtifactsPerLaunch)
                {
                    break;
                }

                examined++;
                try
                {
                    if (utcNow - File.GetLastWriteTimeUtc(path) < maxAge)
                    {
                        continue;
                    }

                    deleteFile(path);
                    deleted++;
                }
                catch (Exception ex)
                {
                    Core.Logging.FileLogger.Warn(
                        $"Stale RDP artifact sweep: failed to delete '{path}': {ex.GetType().Name} 0x{ex.HResult:X8}");
                }
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"Stale RDP artifact sweep failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }

        if (deleted > 0)
        {
            Core.Logging.FileLogger.Info($"Stale RDP artifact sweep removed {deleted} orphaned file(s)");
        }

        return deleted;
    }

    /// <summary>
    /// Deletes the temporary .rdp artifact. Never throws: a failed deletion -
    /// including <see cref="UnauthorizedAccessException"/> - must never prevent the
    /// owned CredMan entry from being released. The .rdp file carries no secret,
    /// and the log line records only the path and the exception message.
    /// </summary>
    private void DeleteRdpArtifact(string rdpFile)
    {
        try
        {
            _deleteRdpFile(rdpFile);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"RDP artifact cleanup: failed to delete temp .rdp file '{rdpFile}': {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// Releases the CredMan entry Heimdall owns. Never throws: an unexpected provider
    /// failure must neither mask the <see cref="ConnectionResult"/> nor prevent the
    /// temporary .rdp artifact from being deleted. Only the exception type is logged -
    /// never a username, domain, password, ownership marker or credential blob.
    /// </summary>
    private void ReleaseOwnedCredential(string credentialTarget, string ownershipMarker)
    {
        try
        {
            bool operationSucceeded = _credentialManager.DeleteCredential(
                credentialTarget,
                ownershipMarker,
                out _,
                out string? credentialError);
            if (!operationSucceeded)
            {
                Core.Logging.FileLogger.Warn(
                    $"RDP CredMan cleanup failed for the launch entry: {credentialError ?? "unknown error"}");
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"RDP CredMan cleanup threw for the launch entry: {ex.GetType().FullName}");
        }
    }
}

internal interface IRdpCredentialManager
{
    string CreateOwnershipMarker();

    bool WriteDomainCredential(
        string targetName,
        string username,
        string password,
        string ownershipMarker,
        out Heimdall.Rdp.DomainCredentialWriteOutcome outcome,
        out string? error);

    bool DeleteCredential(
        string targetName,
        string ownershipMarker,
        out bool credentialDeleted,
        out string? error);

    /// <summary>
    /// Deletes the entries an earlier launch wrote and never released. Returns how many.
    /// </summary>
    int SweepStaleCredentials(Action<string>? warn);

    /// <summary>
    /// Says what the client would find stored for this host. See
    /// <see cref="Heimdall.Rdp.CredentialManagerHelper.FindEntryForRdpClient(string)"/>.
    /// </summary>
    Heimdall.Rdp.RdpClientStoredEntry FindEntryForRdpClient(string host);
}

internal delegate Task<bool> RdpCredentialAutofillOperation(
    int processId,
    string host,
    string password,
    TimeSpan timeout,
    CancellationToken cancellationToken);

internal sealed class RdpCredentialManager : IRdpCredentialManager
{
    public string CreateOwnershipMarker()
    {
        return Heimdall.Rdp.CredentialManagerHelper.CreateDomainCredentialOwnershipMarker();
    }

    public bool WriteDomainCredential(
        string targetName,
        string username,
        string password,
        string ownershipMarker,
        out Heimdall.Rdp.DomainCredentialWriteOutcome outcome,
        out string? error)
    {
        return Heimdall.Rdp.CredentialManagerHelper.WriteDomainCredential(
            targetName,
            username,
            password,
            ownershipMarker,
            out outcome,
            out error);
    }

    public bool DeleteCredential(
        string targetName,
        string ownershipMarker,
        out bool credentialDeleted,
        out string? error)
    {
        return Heimdall.Rdp.CredentialManagerHelper.DeleteCredential(
            targetName,
            ownershipMarker,
            out credentialDeleted,
            out error);
    }

    public int SweepStaleCredentials(Action<string>? warn)
    {
        return Heimdall.Rdp.CredentialManagerHelper.SweepStaleOwnedCredentials(warn);
    }

    public Heimdall.Rdp.RdpClientStoredEntry FindEntryForRdpClient(string host)
    {
        return Heimdall.Rdp.CredentialManagerHelper.FindEntryForRdpClient(host);
    }
}
