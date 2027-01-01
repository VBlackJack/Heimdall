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
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Pageant;
using Heimdall.Ssh.Plink;

namespace Heimdall.App.Services.Handlers;

/// <summary>
/// Handles SSH connection logic.
/// </summary>
internal sealed partial class SshHandler : IProtocolHandler, IDisposable
{
    /// <summary>How long the password pipe waits for the launcher to open it before closing unwritten.</summary>
    private const int PlinkPasswordPipeConnectTimeoutSeconds = 30;

    /// <summary>
    /// Bound on each authentication wait of the embedded client, long enough for a person to
    /// answer a keyboard-interactive question. Reaching the server keeps the normal connect
    /// timeout (see <see cref="SshConnectionParams.AuthenticationTimeout"/>).
    /// </summary>
    private static readonly TimeSpan InteractiveAuthenticationTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Opens the embedded shell session. Replaced in tests so the refusal
    /// branches below can be reached without a live SSH server: everything the
    /// handler does with the exception - classification, localization, the
    /// agent decision and the composed message - stays production code.
    /// </summary>
    internal delegate Task ConnectShellSession(
        SshShellSession session,
        SshConnectionParams connectionParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        int terminalColumns,
        int terminalRows,
        CancellationToken cancellationToken);

    /// <summary>
    /// Starts the Plink pipe-mode process. Replaced in tests so the launch, its arguments and
    /// the terminal size it carries can be observed without starting a process.
    /// </summary>
    internal delegate Task StartPipeModeSession(
        Heimdall.Terminal.PipeModeSession session,
        string executable,
        string arguments,
        int columns,
        int rows,
        CancellationToken cancellationToken);

    private readonly ITunnelService _tunnelService;
    private readonly ConnectionStateMachine _connectionSm;
    private readonly LocalizationManager _localizer;
    private readonly HostKeyStore _hostKeyStore;
    private readonly IHostKeyTrustService _hostKeyTrustService;
    private readonly IHostKeyVerifier _hostKeyVerifier;
    private readonly IX11ServerManager _x11ServerManager;
    private readonly IDialogService _dialogService;
    private const string UserCertificateSuffix = "-cert.pub";
    private readonly IPlinkHostKeyProbe _plinkHostKeyProbe;
    private readonly Lazy<OpenSshHostKeyResolver> _openSshHostKeyResolver;
    private readonly IOpenSshHostKeyProbe _openSshHostKeyProbe;
    private readonly PlinkPasswordFileJanitor _plinkPasswordFileJanitor;
    private readonly SensitiveFileJanitorScheduler _plinkPasswordFileJanitorScheduler;
    private readonly Action<string?> _deletePlinkPasswordFile;
    private readonly Func<string?, PlinkAttestationLease> _plinkAttestation;
    private readonly Func<SshAgentPreference, SshAgentRegistry> _agentRegistryFactory;
    private readonly ConnectShellSession _connectShellSession;
    private readonly StartPipeModeSession _startPipeModeSession;
    private readonly IPuttySessionRegistry _puttySessionRegistry;
    private readonly Action<string, ISshAgentKey> _writeAgentKeyFile;

    internal Action<string>? SetStatusText { get; set; }

    /// <summary>
    /// Resolves the terminal size the view reported for a session id, waiting at most the given
    /// time for its first report, or says why there is none. Wired by the shell. Consulted just
    /// before the PTY is created, because the page's <c>ready:</c> size usually arrives while the
    /// connection is still being negotiated.
    /// </summary>
    internal Func<string, TimeSpan, CancellationToken, Task<TerminalSizeLookup>>? ResolveInitialTerminalSize { get; set; }

    /// <summary>
    /// The same lookup, for a transport that can never resize after launch (Plink): it may wait
    /// past the configured time while the terminal surface is still starting. When not wired,
    /// <see cref="ResolveInitialTerminalSize"/> is used.
    /// </summary>
    internal Func<string, TimeSpan, CancellationToken, Task<TerminalSizeLookup>>? ResolveInitialTerminalSizeExtended { get; set; }

    /// <summary>
    /// Called with the server id the moment the embedded client's authentication failure is about
    /// to be retried through Plink, before the terminal size is asked for. Wired by the shell so
    /// it can drop the pending file panel, which could never connect in that case. Invoked
    /// synchronously: the subscriber applies its layout change on the UI thread through a
    /// synchronous dispatcher call, so the connect is held until the UI has applied it. It may
    /// block briefly on the UI thread and must not be given long work. An exception from it is
    /// logged and ignored.
    /// </summary>
    internal Action<string>? PlinkRetryStarting { get; set; }

    /// <summary>
    /// Receives the Info lines of the initial size resolution: the size used and, when it is the
    /// default, why. Replaced in tests so the fallback line can be observed.
    /// </summary>
    internal Action<string> TerminalSizeLog { get; set; } = Core.Logging.FileLogger.Info;

    public SshHandler(
        ITunnelService tunnelService,
        ConnectionStateMachine connectionSm,
        LocalizationManager localizer,
        HostKeyStore hostKeyStore,
        IHostKeyTrustService hostKeyTrustService,
        IHostKeyVerifier hostKeyVerifier,
        IX11ServerManager x11ServerManager,
        IDialogService dialogService,
        IPlinkHostKeyProbe? plinkHostKeyProbe = null,
        PlinkPasswordFileJanitor? plinkPasswordFileJanitor = null,
        Action<string?>? deletePlinkPasswordFile = null,
        Func<string?, PlinkAttestationLease>? plinkAttestation = null,
        Func<SshAgentPreference, SshAgentRegistry>? agentRegistryFactory = null,
        ConnectShellSession? connectShellSession = null,
        StartPipeModeSession? startPipeModeSession = null,
        IPuttySessionRegistry? puttySessionRegistry = null,
        Action<string, ISshAgentKey>? writeAgentKeyFile = null,
        IOpenSshHostKeyProbe? openSshHostKeyProbe = null)
    {
        _writeAgentKeyFile = writeAgentKeyFile ?? PlinkAgentKeyFile.Write;
        _tunnelService = tunnelService;
        _connectionSm = connectionSm;
        _localizer = localizer;
        _hostKeyStore = hostKeyStore;
        _hostKeyTrustService = hostKeyTrustService;
        _hostKeyVerifier = hostKeyVerifier;
        _x11ServerManager = x11ServerManager;
        _dialogService = dialogService;
        _plinkHostKeyProbe = plinkHostKeyProbe ?? new DefaultPlinkHostKeyProbe(puttySessionRegistry);
        // Built on first native OpenSSH launch: its dependencies are the handler's own, and a
        // handler that never launches ssh.exe (the embedded and Plink paths) never needs it.
        IOpenSshHostKeyProbe nativeProbe = openSshHostKeyProbe ?? new SshNetOpenSshHostKeyProbe();
        _openSshHostKeyProbe = nativeProbe;
        _openSshHostKeyResolver = new Lazy<OpenSshHostKeyResolver>(
            () => new OpenSshHostKeyResolver(hostKeyStore, hostKeyTrustService, hostKeyVerifier, nativeProbe));
        _plinkPasswordFileJanitor = plinkPasswordFileJanitor ?? new PlinkPasswordFileJanitor();
        _deletePlinkPasswordFile = deletePlinkPasswordFile ?? DeletePlinkPasswordFile;
        _plinkAttestation = plinkAttestation ?? PlinkCompatibilityAttestation.Acquire;
        _agentRegistryFactory = agentRegistryFactory ?? SshAgentRegistry.CreateDefault;
        _connectShellSession = connectShellSession ?? ConnectShellSessionAsync;
        _startPipeModeSession = startPipeModeSession ?? StartPipeModeSessionAsync;
        _plinkPasswordFileJanitorScheduler = new SensitiveFileJanitorScheduler(
            nameof(PlinkPasswordFileJanitor),
            _plinkPasswordFileJanitor.SweepStale);
        _plinkPasswordFileJanitorScheduler.Start();
        _puttySessionRegistry = puttySessionRegistry ?? new WindowsPuttySessionRegistry();

        // Synchronous and before any launch, so the sweep can never delete a size session this
        // process has just created for a Plink that has not read it yet.
        new PlinkSizeSessionJanitor(_puttySessionRegistry).SweepLeftovers();
        new OpenSshKnownHostsJanitor().SweepStaleFiles();
    }

    public string Protocol => "SSH";

    public void Dispose()
    {
        _plinkPasswordFileJanitorScheduler.Dispose();
    }

    /// <summary>
    /// Establishes an SSH shell connection, optionally through a tunnel.
    /// Returns a connected <see cref="SshShellSession"/> on success.
    /// </summary>
    public async Task<ConnectionResult> ConnectAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct,
        RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(settings);

        string viaGateway = string.IsNullOrWhiteSpace(server.SshGatewayId) ? "no" : "yes";
        Core.Logging.FileLogger.Info(
            $"ConnectSshAsync: SSH connect requested, gateway={viaGateway}");
        _connectionSm.TryTransition(server.Id, ConnectionState.ValidatingConfig);

        // Before the tunnel, the host key resolution and the dial: a session that names an agent
        // key nobody holds must be refused without asking the user to trust a host first.
        (ConnectionResult? agentKeyRefusal, SshAgentIdentityMatch? chosenAgentKey) =
            await PreflightChosenAgentKeyAsync(server, settings, ct).ConfigureAwait(false);
        if (agentKeyRefusal is not null)
        {
            return agentKeyRefusal;
        }

        int sshPort = server.SshPort > 0 ? server.SshPort : DefaultPorts.Ssh;
        TunnelSetupOutcome tunnelOutcome = await _tunnelService
            .SetupTunnelIfNeededAsync(server, sshPort, settings, ct)
            .ConfigureAwait(false);
        (bool tunnelOk, bool usesTunnel, string targetHost, int targetPort, string? tunnelError) = tunnelOutcome;
        long tunnelLeaseId = tunnelOutcome.TunnelLeaseId;

        if (!tunnelOk)
        {
            return new ConnectionResult(
                false,
                tunnelError,
                null,
                SshSessionDiagnosticFactory.CreateGatewayFailure(
                    tunnelError,
                    code: tunnelOutcome.FailureCode));
        }

        // From here every exit gives the reference back, a throw included. Only the success path
        // hands it to the session (Transfer).
        using TunnelLease lease = new(_tunnelService, usesTunnel, targetPort, tunnelLeaseId);

        _connectionSm.TryTransition(server.Id, ConnectionState.LaunchingSsh);

        var sshMode = server.SshMode ?? "Embedded";
        // SshMode is free text from the profile: only one of the modes the schema accepts (or a fixed word) is logged.
        string sshModeName = SchemaValidator.TryGetCanonicalSshMode(sshMode, out string canonicalSshMode)
            ? canonicalSshMode
            : "unrecognized";
        Core.Logging.FileLogger.Info($"SSH mode: {sshModeName}");

        if (string.Equals(sshMode, "External", StringComparison.OrdinalIgnoreCase))
        {
            if (!usesTunnel && server.SshProxyType != SshProxyType.None)
            {
                string msg = _localizer[SshLocalizationKeys.SshErrorProxyUnsupportedOnPutty];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(
                    false,
                    msg,
                    null,
                    SshSessionDiagnosticFactory.CreatePreflightFailure(
                        SshLocalizationKeys.SshErrorProxyUnsupportedOnPutty,
                        msg));
            }

            return await ConnectSshExternal(server, settings, targetHost, targetPort, usesTunnel, lease, ct)
                .ConfigureAwait(false);
        }

        if (string.Equals(sshMode, "OpenSsh", StringComparison.OrdinalIgnoreCase))
        {
            if (!usesTunnel && server.SshProxyType != SshProxyType.None)
            {
                string msg = _localizer[SshLocalizationKeys.SshErrorProxyUnsupportedOnOpenSsh];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(
                    false,
                    msg,
                    null,
                    SshSessionDiagnosticFactory.CreatePreflightFailure(
                        SshLocalizationKeys.SshErrorProxyUnsupportedOnOpenSsh,
                        msg));
            }

            return await ConnectSshOpenSshAsync(server, settings, targetHost, targetPort, sshPort, usesTunnel, lease, ct)
                .ConfigureAwait(false);
        }

        // Same refusal as the plink path: a relative or missing key path is a profile
        // error, not a dial failure. Without this the SSH.NET client factory resolved a
        // relative path against the working directory and the user saw an unrelated error.
        if (!TryValidateKeyPath(server.SshKeyPath, out SshKeyPathValidationError sshNetKeyPathError))
        {
            string keyPathMessage = LocalizeKeyPathError(sshNetKeyPathError, server.SshKeyPath);
            _connectionSm.SetError(server.Id, keyPathMessage);
            return new ConnectionResult(
                false,
                keyPathMessage,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorConnectionFailed, keyPathMessage));
        }

        using CancellationTokenSource promptLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        SshStartupTrustGate.Decision? startupTrustDecision = SshStartupTrustGate.Take(server);
        bool allowStartupExecution = startupTrustDecision is not null
            ? startupTrustDecision.Approved
            : !SharedSessionIds.IsSharedProfile(server) && server.ExecutionConfirmed;

        // An automatic reconnect asks nothing: sign-in questions, agent confirmations and host
        // keys are refused and noted, and the caller reports the question that stopped it.
        BackgroundPromptRecorder? backgroundPrompts = BackgroundConnectGate.Peek(server);
        IHostKeyVerifier hostKeyVerifier = VerifierFor(backgroundPrompts);
        SshConnectionParams sshParams = new()
        {
            Host = targetHost,
            Port = targetPort,
            LogicalHost = usesTunnel ? server.RemoteServer : null,
            LogicalPort = usesTunnel ? sshPort : null,
            Username = server.SshUsername ?? string.Empty,
            Password = ConnectionHelpers.DecryptPassword(server.SshPasswordEncrypted),
            KeyPassphrase = ConnectionHelpers.DecryptPassword(server.SshKeyPassphraseEncrypted),
            KeyPath = string.IsNullOrWhiteSpace(server.SshKeyPath) ? null : server.SshKeyPath,
            CertificatePath = string.IsNullOrWhiteSpace(server.SshCertificatePath) ? null : server.SshCertificatePath,
            SshAgentPreference = settings.SshAgentPreference,
            AgentKeyFingerprint = server.SshAgentKeyFingerprint,
            OnBeforeAgentSign = SshAgentSignConfirmHelper.BuildBeforeSignNotification(_localizer, reportStatus: null),
            ConfirmAgentSign = backgroundPrompts is not null
                ? BackgroundPrompts.AgentConfirm(settings, backgroundPrompts)
                : SshAgentSignConfirmHelper.BuildConfirmCallback(
                    settings,
                    server.RemoteServer,
                    sshPort,
                    _localizer,
                    ct),
            UseLegacyPasswordAsKeyPassphrase = server.UsesLegacySshCredentialMapping,
            LegacyCredentialName = server.DisplayName,
            ProfileId = server.InventoryProfileId,
            AgentForwarding = server.SshAgentForwarding,
            Compression = server.SshCompression,
            CryptoPolicy = SshCryptoPolicyResolver.Resolve(server.SshCryptoPolicy, settings.SshCryptoPolicy),
            ProxyType = usesTunnel ? SshProxyType.None : server.SshProxyType,
            ProxyHost = usesTunnel || string.IsNullOrWhiteSpace(server.SshProxyHost) ? null : server.SshProxyHost.Trim(),
            ProxyPort = usesTunnel ? 0 : server.SshProxyPort,
            ProxyUsername = usesTunnel || string.IsNullOrWhiteSpace(server.SshProxyUsername) ? null : server.SshProxyUsername.Trim(),
            ProxyPassword = usesTunnel ? null : ConnectionHelpers.DecryptPassword(server.SshProxyPasswordEncrypted),
            X11Forwarding = server.SshX11Forwarding,
            SocksProxyPort = usesTunnel ? 0 : server.SocksProxyPort,
            RemoteBindPort = usesTunnel ? 0 : server.RemoteBindPort,
            RemoteLocalPort = usesTunnel ? 0 : server.RemoteLocalPort,
            LocalForwards = server.SshLocalForwards,
            StartupCommand = allowStartupExecution
                ? server.SshStartupCommand
                : null,
            EnvironmentVariables = allowStartupExecution
                ? server.SshEnvironmentVariables
                : [],
            AuthenticationTimeout = InteractiveAuthenticationTimeout,
            KeyboardInteractiveResponder = backgroundPrompts is not null
                ? BackgroundPrompts.Responder(backgroundPrompts)
                : request =>
            {
                // SSH.NET invokes this synchronous event on its own authentication worker.
                // WPF marshals the dialog to the dispatcher; the UI thread never waits here.
                promptLifetime.Token.ThrowIfCancellationRequested();

                // The request is server text inside a Heimdall dialog: sanitised so it cannot
                // lay itself out as Heimdall's own words, and framed by the message as sent by
                // the named host.
                return _dialogService.ShowPasswordInputAsync(
                    _localizer[SshLocalizationKeys.InteractivePromptTitle],
                    string.Format(
                        _localizer[SshLocalizationKeys.InteractivePromptMessage],
                        server.RemoteServer,
                        server.SshUsername,
                        ServerPromptText.Sanitize(request)),
                    promptLifetime.Token).GetAwaiter().GetResult();
            }
        };

        var agentRegistry = _agentRegistryFactory(settings.SshAgentPreference);
        if (sshParams.AgentForwarding
            && !agentRegistry.HasPlinkCompatibleAgent()
            && agentRegistry.HasAnyNonPlinkAgent())
        {
            var message = _localizer[SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported];
            _connectionSm.SetError(server.Id, message);
            return new ConnectionResult(
                false,
                message,
                null,
                SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(
                    SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported,
                    message));
        }

        if (SshConnectionFactory.RequiresPlinkFallback(sshParams))
        {
            Core.Logging.FileLogger.Info("SSH using Plink fallback");

            return await ConnectSshViaPlinkAsync(
                    server,
                    settings,
                    targetHost,
                    targetPort,
                    usesTunnel,
                    originalFailure: null,
                    ct,
                    tunnelLeaseId: tunnelLeaseId,
                    lease: lease)
                .ConfigureAwait(false);
        }

        // Past this point the connection goes through SSH.NET, which rejects an empty
        // user name from every authentication method: without this the attempt reached
        // the transport and came back as a raw ArgumentException, after the host-key
        // prompt had already asked the user to trust the server. Deliberately below the
        // Plink branch, whose own guard tolerates a key-only profile without a login name
        // (batch mode then ends that launch at once as a classified refusal).
        if (ConnectionHelpers.RequiresUsernameToConnect(server))
        {
            string usernameMsg = _localizer[SshLocalizationKeys.ErrorSshUsernameRequired];
            _connectionSm.SetError(server.Id, usernameMsg);
            return new ConnectionResult(
                false,
                usernameMsg,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(
                    SshLocalizationKeys.ErrorSshUsernameRequired,
                    usernameMsg));
        }

        SshCapabilityNotice? capabilityNotice = SshCapabilityScope.Evaluate(
            SshResolvedPath.Direct,
            server.SshX11Forwarding,
            server.SshCompression);
        if (capabilityNotice is not null)
        {
            Core.Logging.FileLogger.Warn(
                $"SSH direct path cannot honor requested capabilities: {capabilityNotice.LogDescription}. Connection will continue without them.");
            SetStatusText?.Invoke(_localizer[capabilityNotice.StatusLocalizationKey]);
        }

        // Carried in the result too: the connected status overwrites the line written above.
        string? capabilityWarning = capabilityNotice is null
            ? null
            : _localizer[capabilityNotice.StatusLocalizationKey];

        // Read before the dial: the too-many-failures message states what was offered, and
        // agents read after the refusal could hold keys loaded while it was in flight.
        int? agentKeysAtDial = null;
        try
        {
            // A chosen key found by the preflight is the only one offered, whatever else the
            // agents hold: the count the failure message states is that one key.
            agentKeysAtDial = chosenAgentKey is not null
                ? 1
                : agentRegistry.Observe().OfferableIdentityCount;
        }
        catch (Exception ex)
        {
            // The count only refines a failure message: the connection proceeds without it.
            Core.Logging.FileLogger.Debug(
                $"SSH agent key count unavailable at dial: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }

        var session = new SshShellSession();
        try
        {
            // Resolved here, not at entry: the page's ready: size usually lands while the
            // tunnel and the transport were being negotiated above. Never waited for on this
            // transport: the attach replays the page's size, and SSH.NET resizes after start.
            TerminalSize initialSize = await ResolveInitialTerminalSizeForAsync(server, TimeSpan.Zero, ct)
                .ConfigureAwait(false);
            await _connectShellSession(
                    session,
                    sshParams,
                    _hostKeyStore,
                    hostKeyVerifier,
                    initialSize.Columns,
                    initialSize.Rows,
                    ct)
                .ConfigureAwait(false);
            if (session.Client is { } connectedClient)
            {
                try
                {
                    connectedClient.KeepAliveInterval =
                        TimeSpan.FromSeconds(settings.SshKeepAliveIntervalSeconds);
                }
                catch (ObjectDisposedException)
                {
                    // The connection was lost and torn down while the connect was finishing: the
                    // session announces that itself, and there is no client left to configure.
                }
            }
        }
        catch (HostKeyRejectedException ex)
        {
            session.Dispose();

            if (ex.Reason == HostKeyRejectionReason.Revoked)
            {
                string revokedMessage = SshFailureMessageBuilder.HostKeyRevoked(_localizer);
                _connectionSm.SetError(server.Id, revokedMessage);
                return new ConnectionResult(
                    false,
                    revokedMessage,
                    null,
                    SshSessionDiagnosticFactory.CreateHostKeyRevokedFailure(
                        ex.PresentedFingerprint,
                        ex.Host,
                        ex.Port));
            }

            if (ex.Reason == HostKeyRejectionReason.CertificateInvalid)
            {
                string certMessage = SshFailureMessageBuilder.HostCertificateInvalid(_localizer);
                _connectionSm.SetError(server.Id, certMessage);
                return new ConnectionResult(
                    false,
                    certMessage,
                    null,
                    SshSessionDiagnosticFactory.CreateHostCertificateInvalidFailure(
                        ex.PresentedFingerprint,
                        ex.Host,
                        ex.Port));
            }

            if (ex.IsMismatch && !string.IsNullOrWhiteSpace(ex.StoredFingerprint))
            {
                string message = SshFailureMessageBuilder.HostKeyMismatch(
                    _localizer,
                    ex.StoredFingerprint,
                    ex.PresentedFingerprint);
                _connectionSm.SetError(server.Id, message);
                return new ConnectionResult(
                    false,
                    message,
                    null,
                    SshSessionDiagnosticFactory.CreateHostKeyMismatchFailure(
                        ex.StoredFingerprint,
                        ex.PresentedFingerprint,
                        ex.Host,
                        ex.Port));
            }

            string cancelledMessage = SshFailureMessageBuilder.HostKeyRejected(_localizer, ex.Host, ex.Port);
            _connectionSm.SetError(server.Id, cancelledMessage);
            return new ConnectionResult(
                false,
                cancelledMessage,
                null,
                SshSessionDiagnosticFactory.FromClassifiedFailure(
                    new SshFailureInfo(SshFailureCode.Cancelled, cancelledMessage, false, ex)));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            session.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            promptLifetime.Cancel();
            session.Dispose();
            var failure = FailureClassifier.Classify(ex, sshParams);
            SshFailureInfo localizedFailure = LocalizeFailure(failure, targetHost, agentKeysAtDial);

            // With a chosen agent key the retry goes through Plink only when Plink can honour that
            // key; otherwise the embedded client's own failure is the answer, unchanged. A code in
            // no retry set (the key is not loaded) never gets here.
            bool plinkMayRetry = !sshParams.KeyboardInteractive.HasInteractiveAnswer
                && !sshParams.AgentSigning.AnyDeclined
                && SshPlinkRetryPolicy.AllowsPlinkRetry(failure.Code);
            if (plinkMayRetry && chosenAgentKey is not null)
            {
                try
                {
                    plinkMayRetry = await CanPlinkHonourChosenKeyAsync(server, settings, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Same ending as a cancelled dial above: the cancellation travels on and the
                    // lease gives the tunnel reference back.
                    throw;
                }
            }

            if (plinkMayRetry)
            {
                var fallbackAgentRegistry = _agentRegistryFactory(settings.SshAgentPreference);
                // A server that offered GSSAPI is not skipped: Plink falls back to Kerberos once its
                // -i key is unusable, so the retry can still succeed there. The original exception is
                // read because the normalized failure message drops the offered methods.
                bool serverOfferedGssapi = failure.OriginalException?.Message
                    .Contains("gssapi", StringComparison.OrdinalIgnoreCase) == true;
                if (!serverOfferedGssapi
                    && !string.IsNullOrWhiteSpace(server.SshKeyPath)
                    && string.IsNullOrEmpty(server.SshPasswordEncrypted)
                    && !fallbackAgentRegistry.HasPlinkCompatibleAgent()
                    && PlinkKeyFileFormat.IsKnownNotPutty(server.SshKeyPath))
                {
                    // Plink reads only PuTTY key files, so a retry with this key can only fail
                    // again, and later and less clearly than the embedded client did. The server's
                    // own sentence stays first; the cause of the refusal to retry follows it.
                    var notPpkMessage = SshAuthFailureMessageComposer.AppendSentence(
                        localizedFailure.Message,
                        _localizer[SshLocalizationKeys.ErrorPlinkKeyFileNotPpk],
                        SshLocalizationKeys.ErrorPlinkKeyFileNotPpk)
                        ?? localizedFailure.Message;
                    _connectionSm.SetError(server.Id, notPpkMessage);
                    return new ConnectionResult(
                        false,
                        notPpkMessage,
                        null,
                        SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(
                            SshLocalizationKeys.ErrorPlinkKeyFileNotPpk,
                            notPpkMessage,
                            failure.Code));
                }

                if (!fallbackAgentRegistry.HasPlinkCompatibleAgent() && fallbackAgentRegistry.HasAnyNonPlinkAgent())
                {
                    // Why no Plink retry was attempted. It is an observation
                    // about Heimdall and it names no cause for the refusal, so
                    // it goes after the server's own sentence and never over it.
                    // This branch used to return the notice alone: with the
                    // Windows OpenSSH Agent reachable and Pageant absent, a
                    // wrong password produced a screen that said nothing about
                    // the password.
                    var message = SshAuthFailureMessageComposer.AppendSentence(
                        localizedFailure.Message,
                        _localizer[SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported],
                        SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported)
                        ?? localizedFailure.Message;
                    _connectionSm.SetError(server.Id, message);
                    return new ConnectionResult(
                        false,
                        message,
                        null,
                        SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(
                            SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported,
                            message,
                            failure.Code));
                }

                Core.Logging.FileLogger.Info(
                    $"SSH.NET auth failed ({failure.Code}), falling back to Plink");
                SetStatusText?.Invoke(_localizer[SshLocalizationKeys.StatusSshRetryingViaPlink]);

                try
                {
                    PlinkRetryStarting?.Invoke(server.Id);
                }
                catch (Exception relayFailure)
                {
                    Core.Logging.FileLogger.Warn($"Plink retry notification failed: {relayFailure.GetType().Name}");
                }

                // Whatever the retry returns, the refusal it retried travels with it: a remembered
                // password the server just refused must be dropped even when Plink then starts.
                ConnectionResult fallback = await ConnectSshViaPlinkAsync(
                        server,
                        settings,
                        targetHost,
                        targetPort,
                        usesTunnel,
                        failure.Code,
                        ct,
                        localizedFailure.Message,
                        tunnelLeaseId: tunnelLeaseId,
                        lease: lease)
                    .ConfigureAwait(false);
                return fallback with { FallbackFrom = failure.Code };
            }

            SshCertificateWarningHelper.EvaluationSummary failCertSummary =
                SshCertificateWarningHelper.EvaluateServerAndGateways(server, settings, _localizer);
            string finalFailureMessage = SshAuthFailureDiagnoser.IsAuthRejection(failure.Code)
                ? SshCertificateWarningHelper.AppendInvalidWindowHint(localizedFailure.Message, failCertSummary) ?? localizedFailure.Message
                : localizedFailure.Message;
            SshFailureInfo finalLocalizedFailure = localizedFailure with { Message = finalFailureMessage };

            _connectionSm.SetError(server.Id, finalLocalizedFailure.Message);
            return new ConnectionResult(
                false,
                finalLocalizedFailure.Message,
                null,
                SshSessionDiagnosticFactory.FromClassifiedFailure(finalLocalizedFailure, usesTunnel));
        }

        _connectionSm.TryTransition(server.Id, ConnectionState.Connected);
        lease.Transfer();
        string? forwardWarning = session.FailedPortForwards.Count > 0
            ? _localizer.Format(
                SshLocalizationKeys.StatusSshPortForwardFailed,
                string.Join(", ", session.FailedPortForwards))
            : null;
        string? certWarning = SshCertificateWarningHelper.EvaluateServerAndGateways(server, settings, _localizer).WarningMessage;
        string? combinedWarning = JoinWarnings(capabilityWarning, forwardWarning, certWarning);
        return new ConnectionResult(
            true,
            null,
            new SshSessionResult(session, server.SessionLoggingOverride)
            {
                StartupTrustDeclined = startupTrustDecision is { Approved: false }
            },
            Warning: combinedWarning);
    }

    /// <remarks>
    /// The body moved to <see cref="SshFailureLocalizer"/> so the SFTP handler can call
    /// the same thing. Kept here as a delegating wrapper: its two call sites and every
    /// existing test are then untouched by the move.
    /// </remarks>
    private SshFailureInfo LocalizeFailure(
        SshFailureInfo failure,
        string targetHost,
        int? agentKeyCountAtDial = null) =>
        SshFailureLocalizer.Localize(failure, _localizer, targetHost, agentKeyCountAtDial);

    // The verifier a connection asks about a host key: the interactive one, or for an automatic
    // reconnect one that refuses and notes what it was asked.
    private IHostKeyVerifier VerifierFor(BackgroundPromptRecorder? backgroundPrompts)
        => backgroundPrompts is null ? _hostKeyVerifier : BackgroundPrompts.HostKeyVerifier(backgroundPrompts);

    private static Task ConnectShellSessionAsync(
        SshShellSession session,
        SshConnectionParams connectionParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        int terminalColumns,
        int terminalRows,
        CancellationToken cancellationToken) =>
        session.ConnectAsync(
            connectionParams,
            hostKeyStore: hostKeyStore,
            hostKeyVerifier: hostKeyVerifier,
            terminalColumns: terminalColumns,
            terminalRows: terminalRows,
            cancellationToken: cancellationToken);

    private static Task StartPipeModeSessionAsync(
        Heimdall.Terminal.PipeModeSession session,
        string executable,
        string arguments,
        int columns,
        int rows,
        CancellationToken cancellationToken) =>
        session.StartAsync(
            executable,
            arguments,
            columns,
            rows,
            cancellationToken: cancellationToken);

    /// <summary>
    /// The size to create the PTY at: the one the terminal page reported for this session, waited
    /// for at most <paramref name="wait"/>, or the default with the reason logged.
    /// </summary>
    /// <remarks>
    /// The page's <c>ready:</c> size used to arrive before the session was attached and was
    /// dropped, so the remote PTY stayed at 80x24 until the first window resize. On the Plink
    /// pipe path, Plink ignores the size it is launched with: the size reaches the remote PTY only
    /// through the temporary PuTTY saved session passed with <c>-load</c> (see
    /// <see cref="PlinkSizeSession"/>). Resizing after start stays impossible on that transport.
    /// <para>On a fresh tab the page loads in parallel with the connect, and the Plink launch
    /// reached this lookup before the page had spoken, every time. That path therefore waits for
    /// the first report, bounded by <see cref="AppSettings.PlinkInitialSizeWaitMs"/>; SSH.NET passes
    /// a zero wait, which completes synchronously and costs it nothing. Every fallback to the
    /// default is logged with its reason, so the silent 80x24 cannot come back unseen.</para>
    /// </remarks>
    private async Task<TerminalSize> ResolveInitialTerminalSizeForAsync(
        ServerProfileDto server,
        TimeSpan wait,
        CancellationToken ct,
        bool extendWhileSurfaceStarts = false)
    {
        Func<string, TimeSpan, CancellationToken, Task<TerminalSizeLookup>>? resolve = extendWhileSurfaceStarts
            ? ResolveInitialTerminalSizeExtended ?? ResolveInitialTerminalSize
            : ResolveInitialTerminalSize;
        if (resolve is null)
        {
            LogDefaultTerminalSize("no size resolver is wired");
            return TerminalSize.Default;
        }

        TerminalSizeLookup lookup;
        try
        {
            lookup = await resolve(server.Id, wait, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TerminalSizeLog("SSH initial terminal size wait cancelled; nothing was launched");
            throw;
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"SSH initial terminal size lookup failed, using the default: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            return TerminalSize.Default;
        }

        if (lookup.Size is { } size)
        {
            if (lookup.Source == TerminalSizeSource.Reported && lookup.Waited > TimeSpan.Zero)
            {
                Core.Logging.FileLogger.Info(DescribeExtendedWait(lookup));
            }

            TerminalSizeLog(
                $"SSH opening the PTY at the {DescribeSizeSource(lookup.Source)} "
                + $"{size.Columns}x{size.Rows}");
            return size;
        }

        LogDefaultTerminalSize(DescribeMissingSize(lookup));
        return TerminalSize.Default;
    }

    /// <summary>The name a support log gives the origin of a size that was used.</summary>
    internal static string DescribeSizeSource(TerminalSizeSource source) => source switch
    {
        TerminalSizeSource.PreviousView => "previous view",
        TerminalSizeSource.Window => "window",
        _ => "reported",
    };

    /// <summary>The log line of a first report that came after the configured wait.</summary>
    internal static string DescribeExtendedWait(TerminalSizeLookup lookup) =>
        $"SSH waited {(int)lookup.Waited.TotalMilliseconds} ms for the terminal page's first size "
        + "because its surface was still starting";

    internal static string DescribeMissingSize(TerminalSizeLookup lookup) => lookup.Source switch
    {
        TerminalSizeSource.NoView => "no terminal view is connecting for this session",
        TerminalSizeSource.TimedOut =>
            $"the terminal page did not report its size within {(int)lookup.Waited.TotalMilliseconds} ms",
        _ => "the terminal page has not reported its size yet and this transport does not wait",
    };

    private void LogDefaultTerminalSize(string reason)
    {
        TerminalSizeLog(
            $"SSH opening the PTY at the default "
            + $"{TerminalSize.DefaultColumns}x{TerminalSize.DefaultRows}: {reason}");
    }

    /// <summary>
    /// Whether this session gets X11 forwarding: the profile asked for it and an X server is
    /// available. When the profile asks and no server can be found or started, the localized
    /// notice goes to the status text, the same path the direct-transport capability notice
    /// uses, and the answer is <see langword="false"/> so the launcher is not handed <c>-X</c>
    /// for a display that does not exist.
    /// </summary>
    /// <remarks>
    /// The three launch paths used to ignore the manager's answer: Plink and PuTTY were still
    /// given <c>-X</c>, every X client on the remote side failed with "cannot open display", and
    /// the user saw nothing here explaining why. The notice existed and went to the log only.
    /// </remarks>
    private async Task<bool> ResolveX11ForwardingAsync(ServerProfileDto server)
    {
        if (!server.SshX11Forwarding)
        {
            return false;
        }

        bool available;
        try
        {
            available = await _x11ServerManager.EnsureRunningAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"X11 server check failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            available = false;
        }

        if (available)
        {
            return true;
        }

        Core.Logging.FileLogger.Warn(
            "X11 forwarding requested but no X11 server is available; launching without it.");
        SetStatusText?.Invoke(_localizer[SshLocalizationKeys.X11ServerNotFound]);
        return false;
    }

    // The warnings that apply, in order, as one text; null when none does.
    private static string? JoinWarnings(params string?[] warnings)
    {
        string joined = string.Join(' ', warnings.Where(static w => !string.IsNullOrEmpty(w)));
        return joined.Length == 0 ? null : joined;
    }

    // The notice that Plink and PuTTY are given the key without the user certificate the built-in
    // client would send with it: the one the profile names, or the one beside the key. With no key
    // file no client sends a certificate.
    private string? UnsentUserCertificateWarning(ServerProfileDto server)
        => !string.IsNullOrWhiteSpace(server.SshKeyPath)
            && (!string.IsNullOrWhiteSpace(server.SshCertificatePath)
                || File.Exists(server.SshKeyPath + UserCertificateSuffix))
            ? _localizer[SshLocalizationKeys.StatusSshUserCertificateNotSent]
            : null;

    // The notice that requested X11 forwarding was left out for want of a server.
    private string? MissingX11ServerWarning(ServerProfileDto server, bool x11Forwarding)
        => server.SshX11Forwarding && !x11Forwarding
            ? _localizer[SshLocalizationKeys.X11ServerNotFound]
            : null;

    /// <summary>
    /// Launches putty.exe as an external (non-embedded) SSH session.
    /// Used when <see cref="ServerProfileDto.SshMode"/> is "External".
    /// </summary>
    private async Task<ConnectionResult> ConnectSshExternal(
        ServerProfileDto server,
        AppSettings settings,
        string targetHost,
        int targetPort,
        bool usesTunnel,
        TunnelLease lease,
        CancellationToken ct)
    {
        try
        {
            string? puttyPath = ConnectionHelpers.ResolvePuttyPath(settings.PuttyPath, settings.PlinkPath);
            if (string.IsNullOrWhiteSpace(puttyPath) || !File.Exists(puttyPath))
            {
                string msg = _localizer[SshLocalizationKeys.ErrorPuttyNotConfigured];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(
                    false,
                    msg,
                    null,
                    SshSessionDiagnosticFactory.CreateGenericFailure(SshLocalizationKeys.ErrorPuttyNotConfigured, msg));
            }

            if (!string.IsNullOrEmpty(server.SshUsername) &&
                !InputValidator.Validate(server.SshUsername, "SshUser"))
            {
                string msg = _localizer[SshLocalizationKeys.ErrorInvalidSshUsername];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(
                    false,
                    msg,
                    null,
                    SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorInvalidSshUsername, msg));
            }

            if (!InputValidator.IsValidSshHost(targetHost))
            {
                string msg = _localizer[SshLocalizationKeys.ErrorInvalidTargetHost];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(
                    false,
                    msg,
                    null,
                    SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorInvalidTargetHost, msg));
            }

            if (!InputValidator.ValidatePortRange(targetPort))
            {
                string msg = _localizer[SshLocalizationKeys.ErrorInvalidTargetPort];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(false, msg, null, SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorInvalidTargetPort, msg));
            }

            if (!TryValidateKeyPath(server.SshKeyPath, out SshKeyPathValidationError keyPathError))
            {
                string keyPathMessage = LocalizeKeyPathError(keyPathError, server.SshKeyPath);
                _connectionSm.SetError(server.Id, keyPathMessage);
                return new ConnectionResult(false, keyPathMessage, null, SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorConnectionFailed, keyPathMessage));
            }

            string? plinkPath = ConnectionHelpers.ResolvePlinkPath(settings.PlinkPath);
            var hostKeyIdentity = ResolvePlinkHostKeyIdentity(server, targetHost, targetPort, usesTunnel);
            string? storedFingerprint = _hostKeyTrustService
                .GetEffectiveEntry(hostKeyIdentity.Host, hostKeyIdentity.Port)
                ?.Fingerprint;
            PlinkHostKeyDecision hostKeyDecision = await PlinkHostKeyDecider.DecideAsync(
                    transportHost: targetHost,
                    transportPort: targetPort,
                    verificationHost: hostKeyIdentity.Host,
                    verificationPort: hostKeyIdentity.Port,
                    username: server.SshUsername,
                    plinkPath: plinkPath,
                    probeTimeoutMs: settings.HostKeyProbeTimeoutMs,
                    storedFingerprint: storedFingerprint,
                    probe: _plinkHostKeyProbe,
                    verifier: VerifierFor(BackgroundConnectGate.Peek(server)),
                    trustService: _hostKeyTrustService,
                    ct: ct)
                .ConfigureAwait(false);
            if (!hostKeyDecision.ShouldProceed)
            {
                return BuildPlinkHostKeyRejectionResult(
                    server.Id,
                    hostKeyIdentity.Host,
                    hostKeyIdentity.Port,
                    hostKeyDecision);
            }

            string? hostKeyArg = hostKeyDecision.Fingerprint;
            string target = !string.IsNullOrEmpty(server.SshUsername)
                ? $"{server.SshUsername}@{targetHost}"
                : targetHost;

            bool x11Forwarding = await ResolveX11ForwardingAsync(server).ConfigureAwait(false);
            SshCryptoPolicy effectivePolicy = SshCryptoPolicyResolver.Resolve(server.SshCryptoPolicy, settings.SshCryptoPolicy);
            bool hasStartupCommandOrEnv = !string.IsNullOrWhiteSpace(server.SshStartupCommand)
                || server.SshEnvironmentVariables is { Count: > 0 };
            SshCapabilityNotice? externalNotice = SshCapabilityScope.Evaluate(
                SshResolvedPath.ExternalPutty,
                x11Forwarding: false,
                compression: false,
                cryptoPolicy: effectivePolicy,
                hasStartupCommandOrEnv: hasStartupCommandOrEnv);
            if (externalNotice is not null)
            {
                Core.Logging.FileLogger.Warn(
                    $"External PuTTY path cannot enforce requested capabilities: {externalNotice.LogDescription}. Connection will continue with PuTTY defaults.");
                SetStatusText?.Invoke(_localizer[externalNotice.StatusLocalizationKey]);
            }

            string? externalCertWarning = SshCertificateWarningHelper
                .EvaluateServerAndGateways(server, settings, _localizer)
                .WarningMessage;

            System.Diagnostics.ProcessStartInfo psi = BuildPuttyStartInfo(
                puttyPath,
                server.SshKeyPath,
                server.SshCompression,
                server.SshAgentForwarding,
                x11Forwarding,
                targetPort,
                target,
                hostKeyArg,
                localForwards: server.SshLocalForwards,
                socksProxyPort: usesTunnel ? 0 : server.SocksProxyPort,
                remoteBindPort: usesTunnel ? 0 : server.RemoteBindPort,
                remoteLocalPort: usesTunnel ? 0 : server.RemoteLocalPort);
            Core.Logging.FileLogger.Info("Launching PuTTY");

            System.Diagnostics.Process startedProcess = new()
            {
                StartInfo = psi,
                EnableRaisingEvents = false
            };
            TaskCompletionSource exitSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int exitedHandled = 0;

            void HandleExternalExit()
            {
                if (Interlocked.Exchange(ref exitedHandled, 1) != 0)
                {
                    return;
                }

                try
                {
                    lease.Release();
                }
                catch (Exception ex)
                {
                    Core.Logging.FileLogger.Warn(
                        $"Tunnel release on putty.exe exit failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
                }
                finally
                {
                    exitSignal.TrySetResult();
                    try
                    {
                        startedProcess.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Core.Logging.FileLogger.Warn(
                            $"putty.exe Process.Dispose failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
                    }
                }
            }

            if (!startedProcess.Start())
            {
                startedProcess.Dispose();
                throw new InvalidOperationException("Failed to start putty.exe.");
            }

            int processId = startedProcess.Id;
            Core.Logging.FileLogger.Info($"Launched putty.exe PID={processId}");
            _connectionSm.TryTransition(server.Id, ConnectionState.Connected);
            lease.Transfer();

            startedProcess.Exited += (_, _) => HandleExternalExit();
            startedProcess.EnableRaisingEvents = true;
            try
            {
                if (startedProcess.HasExited)
                {
                    HandleExternalExit();
                }
            }
            catch (ObjectDisposedException)
            {
                // The Exited handler already ran and disposed the process.
            }
            catch (InvalidOperationException)
            {
                // The Exited handler already ran and disposed the process.
            }

            string? externalText = JoinWarnings(
                externalNotice is null ? null : _localizer[externalNotice.StatusLocalizationKey],
                UnsentUserCertificateWarning(server));
            string? x11Notice = MissingX11ServerWarning(server, x11Forwarding);
            return new ConnectionResult(true, null, null, ExternalClientExited: exitSignal.Task, Warning: JoinWarnings(externalText, x11Notice, externalCertWarning));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogLaunchFailure("PuTTY launch failed", ex);
            string launchFailure = LocalizeLaunchFailure(ex);
            _connectionSm.SetError(server.Id, launchFailure);
            return new ConnectionResult(
                false,
                launchFailure,
                null,
                SshSessionDiagnosticFactory.CreateGenericFailure(SshLocalizationKeys.ErrorConnectionFailed, launchFailure));
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>
    /// Launches plink.exe as an interactive SSH session over redirected pipes, always in batch mode.
    /// Used when SSH.NET cannot authenticate.
    /// </summary>
    internal async Task<ConnectionResult> ConnectSshViaPlinkAsync(
        ServerProfileDto server,
        AppSettings settings,
        string targetHost,
        int targetPort,
        bool usesTunnel,
        SshFailureCode? originalFailure,
        CancellationToken ct,
        string? originalFailureMessage = null,
        long tunnelLeaseId = 0,
        TunnelLease? lease = null)
    {
        // A caller that already took the lease passes it; a direct caller gets one built from the
        // triple it holds. Either way this method owns the release on every failure exit.
        TunnelLease tunnelLease = lease ?? new TunnelLease(_tunnelService, usesTunnel, targetPort, tunnelLeaseId);
        try
        {
            if (!usesTunnel && server.SshProxyType != SshProxyType.None)
            {
                string msg = _localizer[SshLocalizationKeys.SshErrorProxyUnsupportedOnPlink];
                string composed = string.IsNullOrWhiteSpace(originalFailureMessage)
                    ? msg
                    : SshAuthFailureMessageComposer.AppendSentence(
                        originalFailureMessage,
                        msg,
                        SshLocalizationKeys.SshErrorProxyUnsupportedOnPlink) ?? msg;
                _connectionSm.SetError(server.Id, composed);
                return new ConnectionResult(
                    false,
                    composed,
                    null,
                    SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(
                        SshLocalizationKeys.SshErrorProxyUnsupportedOnPlink,
                        composed,
                        originalFailure));
            }

            string? plinkPath = ConnectionHelpers.ResolvePlinkPath(settings.PlinkPath);
            if (string.IsNullOrWhiteSpace(plinkPath) || !File.Exists(plinkPath))
            {
                // Report the cause, not the retry that could not be attempted. This used to say
                // "SSH.NET failed (PasswordRejected), but Plink is not found. Set the path in
                // Settings." - an unlocalized enum plus an instruction that fixes nothing,
                // because the password was simply wrong. Plink is an internal retry strategy;
                // its absence belongs in the log, not in front of the user.
                //
                // How often this fires: rarely, and the claim that it was common is refuted.
                // plink.exe is vendored at Assets/Tools and innosetup ships the tree recursively,
                // so ResolvePlinkPath normally finds the embedded copy and this branch never
                // runs. It is reachable when that copy is gone - a portable extraction, an
                // antivirus quarantine, a manual delete. Worth fixing because the message is
                // wrong whenever it does appear, not because it appears often.
                string msg = !string.IsNullOrWhiteSpace(originalFailureMessage)
                    ? originalFailureMessage
                    : originalFailure is not null
                        ? _localizer.Format(SshLocalizationKeys.ErrorPlinkNotConfiguredWithReason, originalFailure)
                        : _localizer[SshLocalizationKeys.ErrorPlinkNotConfigured];
                bool hasCustomPlink = ConnectionHelpers.IsUserChosenPlinkPath(settings.PlinkPath);
                Core.Logging.FileLogger.Info(
                    $"Plink fallback unavailable: no plink was found (custom location set: {hasCustomPlink}); "
                    + $"reporting the original failure {originalFailure} instead.");
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(
                    false,
                    msg,
                    null,
                    SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(
                        SshLocalizationKeys.ErrorPlinkNotConfigured,
                        msg,
                        originalFailure));
            }

            // The chosen agent key is checked again here although the preflight and the retry
            // decision already looked: this method is also entered directly, and the Pageant,
            // key-file and launcher guards below are independent of the lookup that found the key.
            // Ahead of every host-key probe, prompt and file, for the same reason as the preflight.
            // chosenAgentKey is the key as PAGEANT holds it: a key present in both agents is
            // reported by the first one in preference order by an unrestricted search, which would
            // wrongly read as "not in Pageant" here.
            SshAgentIdentityMatch? chosenAgentKey = null;
            if (server.SshAgentKeyFingerprint is { } chosenFingerprint)
            {
                SshAgentRegistry chosenRegistry = _agentRegistryFactory(settings.SshAgentPreference);
                TimeSpan agentLookupTimeout = TimeSpan.FromMilliseconds(settings.SshAgentLookupTimeoutMs);
                SshAgentKeyRefusal refusal;
                if (await SshAgentKeyPreflight.LocateAsync(chosenFingerprint, chosenRegistry, timeout: agentLookupTimeout, ct: ct)
                        .ConfigureAwait(false) is null)
                {
                    refusal = SshAgentKeyRefusal.NotLoaded;
                }
                else
                {
                    chosenAgentKey = await SshAgentKeyPreflight.LocateAsync(
                            chosenFingerprint,
                            chosenRegistry,
                            PageantAgent.AgentName,
                            timeout: agentLookupTimeout,
                            ct: ct)
                        .ConfigureAwait(false);
                    refusal = SshAgentKeyPreflight.RefusalForPlink(
                        chosenAgentKey,
                        keyFileConfigured: !string.IsNullOrWhiteSpace(server.SshKeyPath),
                        plinkAttested: IsPlinkAttested(plinkPath));
                }

                if (refusal != SshAgentKeyRefusal.None)
                {
                    return RefuseAgentKey(server, refusal, chosenFingerprint, originalFailureMessage);
                }
            }

            // Refused here, before the password dialog, before any host-key probe or trust
            // mutation, before the launcher is identified and before the password file exists.
            // Without a username the launcher cannot ask for a login name: batch mode ends the
            // launch at once and the password file is freed at process exit. The earlier refusal
            // stays because it gives the clearer message and the secret is never written.
            if (RequiresUsernameBeforeWritingPassword(server))
            {
                string msg = _localizer[SshLocalizationKeys.ErrorSshUsernameRequiredForPassword];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(
                    false,
                    msg,
                    null,
                    SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(
                        SshLocalizationKeys.ErrorSshUsernameRequiredForPassword,
                        msg));
            }

            if (!string.IsNullOrEmpty(server.SshUsername) &&
                !InputValidator.Validate(server.SshUsername, "SshUser"))
            {
                string msg = _localizer[SshLocalizationKeys.ErrorInvalidSshUsername];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(
                    false,
                    msg,
                    null,
                    SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(SshLocalizationKeys.ErrorInvalidSshUsername, msg));
            }

            if (!InputValidator.IsValidSshHost(targetHost))
            {
                string msg = _localizer[SshLocalizationKeys.ErrorInvalidTargetHost];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(
                    false,
                    msg,
                    null,
                    SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(SshLocalizationKeys.ErrorInvalidTargetHost, msg));
            }

            if (!InputValidator.ValidatePortRange(targetPort))
            {
                string msg = _localizer[SshLocalizationKeys.ErrorInvalidTargetPort];
                _connectionSm.SetError(server.Id, msg);
                return new ConnectionResult(false, msg, null, SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(SshLocalizationKeys.ErrorInvalidTargetPort, msg));
            }

            if (!TryValidateKeyPath(server.SshKeyPath, out SshKeyPathValidationError keyPathError))
            {
                string keyPathMessage = LocalizeKeyPathError(keyPathError, server.SshKeyPath);
                _connectionSm.SetError(server.Id, keyPathMessage);
                return new ConnectionResult(false, keyPathMessage, null, SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(SshLocalizationKeys.ErrorConnectionFailed, keyPathMessage));
            }

            string target = !string.IsNullOrEmpty(server.SshUsername)
                ? $"{server.SshUsername}@{targetHost}"
                : targetHost;

            var hostKeyIdentity = ResolvePlinkHostKeyIdentity(server, targetHost, targetPort, usesTunnel);
            string? storedFingerprint = _hostKeyTrustService
                .GetEffectiveEntry(hostKeyIdentity.Host, hostKeyIdentity.Port)
                ?.Fingerprint;
            PlinkHostKeyDecision hostKeyDecision = await PlinkHostKeyDecider.DecideAsync(
                    transportHost: targetHost,
                    transportPort: targetPort,
                    verificationHost: hostKeyIdentity.Host,
                    verificationPort: hostKeyIdentity.Port,
                    username: server.SshUsername,
                    plinkPath: plinkPath,
                    probeTimeoutMs: settings.HostKeyProbeTimeoutMs,
                    storedFingerprint: storedFingerprint,
                    probe: _plinkHostKeyProbe,
                    verifier: VerifierFor(BackgroundConnectGate.Peek(server)),
                    trustService: _hostKeyTrustService,
                    ct: ct)
                .ConfigureAwait(false);

            if (!hostKeyDecision.ShouldProceed)
            {
                return BuildPlinkHostKeyRejectionResult(
                    server.Id,
                    hostKeyIdentity.Host,
                    hostKeyIdentity.Port,
                    hostKeyDecision);
            }

            string? hostKeyArg = hostKeyDecision.Fingerprint;

            // The password is resolved in full first, dialog included. Nothing is identified and
            // nothing is written to disk while a modal can hold this thread for an unbounded time:
            // an attestation taken before the dialog would describe an image that a legitimate
            // update could have replaced before the launch.
            string? password = ConnectionHelpers.DecryptPassword(server.SshPasswordEncrypted);
            // The chosen key restricts which agent keys are offered and nothing else: the prompt
            // conditions are the same as without one.
            if (ShouldPromptForPlinkPassword(password, server.SshKeyPath))
            {
                // The prompt always says that an empty answer is allowed: a host that signs in
                // with Kerberos or a Pageant key needs no password, and forcing a dummy one
                // was the workaround this replaces.
                string promptMessage = string.Concat(
                    _localizer.Format("DialogSshPasswordPromptMessage", target),
                    Environment.NewLine,
                    _localizer[SshLocalizationKeys.PlinkPasswordPromptPasswordlessHint]);

                // An automatic reconnect never opens this dialog: the need is noted and the
                // attempt ends as a cancelled one, which is not retried.
                BackgroundPromptRecorder? plinkBackgroundPrompts = BackgroundConnectGate.Peek(server);
                if (plinkBackgroundPrompts is not null)
                {
                    plinkBackgroundPrompts.SignInNeeded = true;
                    password = null;
                }
                else
                {
                    password = await _dialogService.ShowPasswordInputAsync(
                            _localizer["DialogSshPasswordPromptTitle"],
                            promptMessage,
                            ct)
                        .ConfigureAwait(false);
                }

                // Cancel answers null and cancels the connection. An empty answer is the
                // credential-free launch: no password file, so Kerberos or an agent key decides.
                // Plink always runs in batch mode, so any refusal exits at once instead of
                // waiting on a hidden console.
                if (password is null)
                {
                    string message = SshFailureMessageBuilder.Cancelled(_localizer);
                    _connectionSm.SetError(server.Id, message);
                    return new ConnectionResult(
                        false,
                        message,
                        null,
                        SshSessionDiagnosticFactory.CreatePlinkFallbackFailure(
                            SshLocalizationKeys.ErrorSshCancelled,
                            message,
                            SshFailureCode.Cancelled));
                }
            }

            // True when plink is launched with neither a password file nor a private key file.
            bool credentialFree = string.IsNullOrEmpty(password) && string.IsNullOrWhiteSpace(server.SshKeyPath);

            // Plink takes the remote PTY size only from its saved-session configuration, and the
            // pipe transport cannot resize after start, so the launch is the only moment the size
            // can travel. On a fresh tab the page is still loading here, so its first report is
            // awaited, bounded. Placed before the password file and the attestation lease so the
            // wait widens neither, and so a cancellation here leaves nothing to clean up.
            TerminalSize initialSize = await ResolveInitialTerminalSizeForAsync(
                    server,
                    TimeSpan.FromMilliseconds(Math.Max(0, settings.PlinkInitialSizeWaitMs)),
                    ct,
                    extendWhileSurfaceStarts: true)
                .ConfigureAwait(false);

            Heimdall.Terminal.PipeModeSession terminalSession = new Heimdall.Terminal.PipeModeSession { KillWithHeimdall = true };
            Core.Logging.FileLogger.Info(
                $"SSH via Plink ({terminalSession.GetType().Name}) using the configured Plink");

            // The dialog is over, so the gap between identifying the image and launching it is now
            // bounded by this block alone. The lease pins that exact image; the block closes as soon
            // as the launch has been issued, so a later update is not held off for the whole session.
            // Resolved before the attestation so a slow X server start does not widen the gap
            // between identifying the launcher image and launching it.
            bool x11Forwarding = await ResolveX11ForwardingAsync(server).ConfigureAwait(false);
            SshCryptoPolicy effectivePolicy = SshCryptoPolicyResolver.Resolve(server.SshCryptoPolicy, settings.SshCryptoPolicy);
            bool hasStartupCommandOrEnv = !string.IsNullOrWhiteSpace(server.SshStartupCommand)
                || server.SshEnvironmentVariables is { Count: > 0 };
            SshCapabilityNotice? plinkNotice = SshCapabilityScope.Evaluate(
                SshResolvedPath.PlinkPipe,
                x11Forwarding: false,
                compression: false,
                cryptoPolicy: effectivePolicy,
                hasStartupCommandOrEnv: hasStartupCommandOrEnv);
            if (plinkNotice is not null)
            {
                Core.Logging.FileLogger.Warn(
                    $"Plink pipe path cannot enforce requested capabilities: {plinkNotice.LogDescription}. Connection will continue with Plink defaults.");
                SetStatusText?.Invoke(_localizer[plinkNotice.StatusLocalizationKey]);
            }

            bool passwordFileHeldForSession = false;
            using (PlinkAttestationLease attestation = _plinkAttestation(plinkPath))
            {
                // The image is identified again at the lease that will be launched: the check
                // above looked at a file that could have been replaced during the prompts. Nothing
                // has been written yet, so refusing here leaves nothing to clean up.
                if (chosenAgentKey is not null && !attestation.FirstByteProvesConsumption)
                {
                    return RefuseAgentKey(
                        server,
                        SshAgentKeyRefusal.PlinkNotBundled,
                        server.SshAgentKeyFingerprint!,
                        originalFailureMessage);
                }

                PlinkLaunchPreparation preparation = PrepareLaunch(
                    server,
                    password,
                    initialSize,
                    x11Forwarding,
                    targetPort,
                    target,
                    hostKeyArg,
                    chosenAgentKey,
                    terminalSession,
                    attestation.FirstByteProvesConsumption,
                    settings.SshKeepAliveIntervalSeconds,
                    usesTunnel);
                if (preparation.Error is { } prepareError)
                {
                    LogLaunchFailure("Plink launch preparation failed", prepareError);
                    string prepareFailure = _localizer[SshLocalizationKeys.ErrorSshLaunchPreparationFailed];
                    _connectionSm.SetError(server.Id, prepareFailure);
                    return new ConnectionResult(
                        false,
                        prepareFailure,
                        null,
                        SshSessionDiagnosticFactory.CreatePipeModeFailure(prepareFailure));
                }

                // A password file that the first byte of output cannot prove consumed stays on disk
                // until the process ends: the user is told once the connection is up.
                passwordFileHeldForSession = preparation.PasswordFileRelease is not null
                    && !attestation.FirstByteProvesConsumption;

                string args = preparation.Args;
                PlinkPasswordFileReleaseHandle? passwordFileRelease = preparation.PasswordFileRelease;
                PlinkSizeSessionReleaseHandle? sizeSessionRelease = preparation.SizeSessionRelease;
                PlinkPasswordFileReleaseHandle? agentKeyFileRelease = preparation.AgentKeyFileRelease;

                // The attested path comes from the pinned handle, with every junction already
                // followed. Launching the configured string instead would resolve it a second time,
                // and a junction repointed since the attestation makes that a different image -
                // measured, and not prevented by the string being absolute. With nothing attested
                // there is nothing to bind to, so the configured path is used and the password file
                // stays on the process-exit path.
                string launchPath = attestation.LaunchPath ?? plinkPath;

                try
                {
                    await _startPipeModeSession(
                            terminalSession,
                            launchPath,
                            args,
                            initialSize.Columns,
                            initialSize.Rows,
                            ct)
                        .ConfigureAwait(false);
                    Core.Logging.FileLogger.Info($"Plink SSH session started: PID={terminalSession.ProcessId}");

                    // Served only once the process exists: the pipe writes to the launcher whose
                    // id it compares, and to nobody else.
                    if (OperatingSystem.IsWindows())
                    {
                        preparation.PasswordPipe?.Serve(
                            terminalSession.ProcessId,
                            TimeSpan.FromSeconds(PlinkPasswordPipeConnectTimeoutSeconds));
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    terminalSession.Dispose();
                    preparation.PasswordPipe?.Dispose();
                    passwordFileRelease?.Release();
                    sizeSessionRelease?.Release();
                    agentKeyFileRelease?.Release();
                    throw;
                }
                catch (Exception ex)
                {
                    terminalSession.Dispose();
                    preparation.PasswordPipe?.Dispose();
                    passwordFileRelease?.Release();
                    sizeSessionRelease?.Release();
                    agentKeyFileRelease?.Release();
                    LogLaunchFailure("Plink SSH launch failed", ex);
                    string launchFailure = LocalizeLaunchFailure(ex);
                    _connectionSm.SetError(server.Id, launchFailure);
                    return new ConnectionResult(
                        false,
                        launchFailure,
                        null,
                        SshSessionDiagnosticFactory.CreatePipeModeFailure(launchFailure));
                }
            }

            _connectionSm.TryTransition(server.Id, ConnectionState.Connected);
            tunnelLease.Transfer();
            string? plinkCertWarning = SshCertificateWarningHelper
                .EvaluateServerAndGateways(server, settings, _localizer)
                .WarningMessage;
            string? passwordFileWarning = passwordFileHeldForSession
                ? _localizer[SshLocalizationKeys.StatusSshPasswordFileHeldForSession]
                : null;
            string? x11Notice = MissingX11ServerWarning(server, x11Forwarding);
            string? plinkText = JoinWarnings(
                plinkNotice is null ? null : _localizer[plinkNotice.StatusLocalizationKey],
                UnsentUserCertificateWarning(server));
            string? plinkWarning = JoinWarnings(plinkText, x11Notice, passwordFileWarning, plinkCertWarning);
            return new ConnectionResult(true, null, new TerminalSessionResult(
                terminalSession,
                BuildDisplayEndpoint(server),
                server.SessionLoggingOverride)
            {
                CredentialFreeLaunch = credentialFree,
            },
            Warning: plinkWarning);
        }
        finally
        {
            tunnelLease.Dispose();
        }
    }

    /// <summary>
    /// Maps a refused native OpenSSH host-key resolution to the same result and diagnostic the
    /// Plink path gives for the same failure.
    /// </summary>
    private ConnectionResult BuildOpenSshHostKeyRejectionResult(
        string serverId,
        string host,
        int port,
        OpenSshHostKeyResolution resolution)
    {
        if (resolution.Failure == OpenSshHostKeyFailure.CertificateInvalid)
        {
            string certMessage = SshFailureMessageBuilder.HostCertificateInvalid(_localizer);
            _connectionSm.SetError(serverId, certMessage);
            return new ConnectionResult(
                false,
                certMessage,
                null,
                SshSessionDiagnosticFactory.CreateHostCertificateInvalidFailure(
                    resolution.PresentedFingerprint ?? string.Empty,
                    host,
                    port));
        }

        if (resolution.Failure == OpenSshHostKeyFailure.UnsupportedKeyType)
        {
            string typeMessage = _localizer[SshLocalizationKeys.ErrorSshHostKeyTypeUnsupported];
            _connectionSm.SetError(serverId, typeMessage);
            return new ConnectionResult(
                false,
                typeMessage,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(
                    SshLocalizationKeys.ErrorSshHostKeyTypeUnsupported,
                    typeMessage));
        }

        bool delegatesToPlinkMapping = resolution.Failure switch
        {
            OpenSshHostKeyFailure.Revoked => true,
            OpenSshHostKeyFailure.Cancelled => true,
            OpenSshHostKeyFailure.Mismatch => resolution.StoredFingerprint is not null
                && resolution.PresentedFingerprint is not null,
            _ => false,
        };
        if (!delegatesToPlinkMapping)
        {
            // The Plink text speaks of a gateway and plink; native OpenSSH has its own wording.
            string unavailableMessage = _localizer[SshLocalizationKeys.ErrorOpenSshHostKeyUnavailable];
            _connectionSm.SetError(serverId, unavailableMessage);
            return new ConnectionResult(
                false,
                unavailableMessage,
                null,
                SshSessionDiagnosticFactory.CreateHostKeyUnavailableFailure(
                    unavailableMessage,
                    host,
                    port));
        }

        (SshFailureCode code, string messageKey) = resolution.Failure switch
        {
            OpenSshHostKeyFailure.Revoked => (SshFailureCode.HostKeyRevoked, SshLocalizationKeys.ErrorSshHostKeyRevoked),
            OpenSshHostKeyFailure.Mismatch => (SshFailureCode.HostKeyMismatch, SshLocalizationKeys.ErrorHostKeyMismatch),
            _ => (SshFailureCode.Cancelled, SshLocalizationKeys.ErrorSshCancelled),
        };
        return BuildPlinkHostKeyRejectionResult(
            serverId,
            host,
            port,
            new PlinkHostKeyDecision(
                ShouldProceed: false,
                Fingerprint: null,
                code,
                messageKey,
                resolution.StoredFingerprint,
                resolution.PresentedFingerprint));
    }

    /// <summary>
    /// Launches native Windows OpenSSH (<c>ssh.exe</c>) inside <see cref="Heimdall.Terminal.ConPty.ConPtySession"/>
    /// with an ephemeral owner-only ACL <c>known_hosts</c> file holding only the host key Heimdall decided.
    /// </summary>
    private async Task<ConnectionResult> ConnectSshOpenSshAsync(
        ServerProfileDto server,
        AppSettings settings,
        string targetHost,
        int targetPort,
        int logicalSshPort,
        bool usesTunnel,
        TunnelLease tunnelLease,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(server.SshUsername)
            && !InputValidator.Validate(server.SshUsername.Trim(), "SshUser"))
        {
            string msg = _localizer[SshLocalizationKeys.ErrorInvalidSshUsername];
            _connectionSm.SetError(server.Id, msg);
            return new ConnectionResult(
                false,
                msg,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorInvalidSshUsername, msg));
        }

        if (!InputValidator.IsValidSshHost(targetHost))
        {
            string msg = _localizer[SshLocalizationKeys.ErrorInvalidTargetHost];
            _connectionSm.SetError(server.Id, msg);
            return new ConnectionResult(
                false,
                msg,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorInvalidTargetHost, msg));
        }

        if (!InputValidator.ValidatePortRange(targetPort))
        {
            string msg = _localizer[SshLocalizationKeys.ErrorInvalidTargetPort];
            _connectionSm.SetError(server.Id, msg);
            return new ConnectionResult(
                false,
                msg,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorInvalidTargetPort, msg));
        }

        if (!TryValidateKeyPath(server.SshKeyPath, out SshKeyPathValidationError keyPathError))
        {
            string keyPathMessage = LocalizeKeyPathError(keyPathError, server.SshKeyPath);
            _connectionSm.SetError(server.Id, keyPathMessage);
            return new ConnectionResult(
                false,
                keyPathMessage,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorConnectionFailed, keyPathMessage));
        }

        // Up to five ssh.exe processes run here, so it stays off the calling thread.
        string? configuredOpenSshPath = settings.OpenSshPath;
        OpenSshResolution sshResolution = await Task
            .Run(() => OpenSshClientLocator.ResolveAttested(configuredOpenSshPath), ct)
            .ConfigureAwait(false);
        if (sshResolution.Capabilities is not { } sshCapabilities)
        {
            string refusalKey = OpenSshLaunchFailureMessages.KeyFor(sshResolution.Refusal);
            string msg = _localizer[refusalKey];
            _connectionSm.SetError(server.Id, msg);
            return new ConnectionResult(
                false,
                msg,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(refusalKey, msg));
        }

        string sshExePath = sshCapabilities.ExecutablePath;
        string sshOrigin = !string.IsNullOrWhiteSpace(configuredOpenSshPath)
            && ConnectionHelpers.IsSamePath(
                sshCapabilities.ExecutablePath,
                Environment.ExpandEnvironmentVariables(configuredOpenSshPath.Trim()))
            ? "configured"
            : "system";
        Core.Logging.FileLogger.Info($"Native OpenSSH client resolved ({sshOrigin}), version {sshCapabilities.Version}");

        if (!Heimdall.Terminal.ConPty.ConPtySession.IsAvailable)
        {
            string msg = _localizer[SshLocalizationKeys.ErrorOpenSshConPtyUnavailable];
            _connectionSm.SetError(server.Id, msg);
            return new ConnectionResult(
                false,
                msg,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(SshLocalizationKeys.ErrorOpenSshConPtyUnavailable, msg));
        }

        // The same decision as for Plink, plus the certificate rules, before anything is consumed:
        // a host-key rejection must never spend the startup-command approval. ssh.exe only ever
        // sees the key decided here and never asks about host keys itself.
        (string logicalHost, int logicalPort) = ResolvePlinkHostKeyIdentity(server, targetHost, targetPort, usesTunnel);
        SshCryptoPolicy hostKeyPolicy = SshCryptoPolicyResolver.Resolve(server.SshCryptoPolicy, settings.SshCryptoPolicy);
        BackgroundPromptRecorder? openSshBackgroundPrompts = BackgroundConnectGate.Peek(server);
        OpenSshHostKeyResolver openSshResolver = openSshBackgroundPrompts is null
            ? _openSshHostKeyResolver.Value
            : new OpenSshHostKeyResolver(
                _hostKeyStore,
                _hostKeyTrustService,
                BackgroundPrompts.HostKeyVerifier(openSshBackgroundPrompts),
                _openSshHostKeyProbe);
        OpenSshHostKeyResolution hostKeyResolution = await openSshResolver
            .ResolveAsync(
                targetHost,
                targetPort,
                logicalHost,
                logicalPort,
                hostKeyPolicy,
                settings.HostKeyProbeTimeoutMs,
                ct)
            .ConfigureAwait(false);
        if (!hostKeyResolution.Succeeded)
        {
            return BuildOpenSshHostKeyRejectionResult(server.Id, logicalHost, logicalPort, hostKeyResolution);
        }

        SshStartupTrustGate.Decision? startupTrustDecision = SshStartupTrustGate.Take(server);
        bool allowStartupExecution = startupTrustDecision is not null
            ? startupTrustDecision.Approved
            : !SharedSessionIds.IsSharedProfile(server) && server.ExecutionConfirmed;

        bool x11Forwarding = await ResolveX11ForwardingAsync(server).ConfigureAwait(false);
        SshCryptoPolicy effectivePolicy = hostKeyPolicy;
        bool hasStartupCommandOrEnv = !string.IsNullOrWhiteSpace(server.SshStartupCommand)
            || server.SshEnvironmentVariables is { Count: > 0 };

        SshCapabilityNotice? capabilityNotice = SshCapabilityScope.Evaluate(
            SshResolvedPath.NativeOpenSsh,
            x11Forwarding,
            server.SshCompression,
            effectivePolicy,
            hasStartupCommandOrEnv,
            sendsEnvironmentVariables: allowStartupExecution && server.SshEnvironmentVariables is { Count: > 0 },
            agentKeyChosen: !string.IsNullOrWhiteSpace(server.SshAgentKeyFingerprint));
        if (capabilityNotice is not null)
        {
            SetStatusText?.Invoke(_localizer[capabilityNotice.StatusLocalizationKey]);
        }

        string? openSshNotice = capabilityNotice is null
            ? null
            : _localizer[capabilityNotice.StatusLocalizationKey];

        Heimdall.Terminal.ConPty.ConPtySession terminalSession = new();
        OpenSshEphemeralKnownHosts? knownHosts = null;
        try
        {
            knownHosts = OpenSshEphemeralKnownHosts.Create(hostKeyResolution.Keys);

            OpenSshLaunchSpec spec = new()
            {
                Host = targetHost,
                Port = targetPort,
                Username = string.IsNullOrWhiteSpace(server.SshUsername) ? null : server.SshUsername.Trim(),
                EphemeralKnownHostsPath = knownHosts.FilePath,
                PinnedKeyTypes = hostKeyResolution.Keys
                    .Select(static key => key.KeyType)
                    .Distinct(StringComparer.Ordinal)
                    .ToList(),
                HostCertificatePresented = hostKeyResolution.CertificatePresented,
                KeyPath = string.IsNullOrWhiteSpace(server.SshKeyPath) ? null : server.SshKeyPath.Trim(),
                CertificatePath = string.IsNullOrWhiteSpace(server.SshCertificatePath) ? null : server.SshCertificatePath.Trim(),
                AgentForwarding = server.SshAgentForwarding,
                X11Forwarding = x11Forwarding,
                Compression = server.SshCompression,
                CryptoPolicy = effectivePolicy,
                LocalForwards = server.SshLocalForwards,

                // Through a gateway the tunnel already carries these three, as on the other paths.
                SocksProxyPort = usesTunnel ? 0 : server.SocksProxyPort,
                RemoteBindPort = usesTunnel ? 0 : server.RemoteBindPort,
                RemoteLocalPort = usesTunnel ? 0 : server.RemoteLocalPort,
                AllowStartupExecution = allowStartupExecution,
                StartupCommand = server.SshStartupCommand,
                EnvironmentVariables = server.SshEnvironmentVariables,
                ServerAliveIntervalSeconds = settings.SshKeepAliveIntervalSeconds,
                Capabilities = sshCapabilities
            };

            OpenSshLaunchPlan launchPlan = OpenSshLaunchBuilder.Build(spec);
            string commandLine = OpenSshLaunchBuilder.JoinWindowsCommandLine(launchPlan.Arguments);
            if (launchPlan.DroppedEntryCount > 0)
            {
                // One line: it replaces the capability notice shown above, so it carries it along.
                openSshNotice = OpenSshLaunchStatusText.Compose(
                    _localizer,
                    capabilityNotice,
                    launchPlan.DroppedEntryCount)!;
                SetStatusText?.Invoke(openSshNotice);
            }

            if (x11Forwarding)
            {
                terminalSession.EnvironmentVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["DISPLAY"] = X11ServerManager.IPv4LoopbackDisplay
                };
            }

            TerminalSize initialSize = await ResolveInitialTerminalSizeForAsync(
                    server,
                    TimeSpan.FromMilliseconds(Math.Max(0, settings.PlinkInitialSizeWaitMs)),
                    ct)
                .ConfigureAwait(false);

            OpenSshEphemeralKnownHosts pinnedKnownHosts = knownHosts;

            // The file is read again at every rekey, so it stays until the session is over: the
            // process exit, or the disposal that ends a session whose exit is never delivered.
            // Dispose is idempotent, whichever comes first wins.
            terminalSession.ProcessExited += _ => pinnedKnownHosts.Dispose();
            terminalSession.Disposed += pinnedKnownHosts.Dispose;

            await terminalSession.StartAsync(
                    sshExePath,
                    commandLine,
                    initialSize.Columns,
                    initialSize.Rows,
                    cancellationToken: ct)
                .ConfigureAwait(false);

            Core.Logging.FileLogger.Info($"Native OpenSSH ConPTY session started: PID={terminalSession.ProcessId}");
            _connectionSm.TryTransition(server.Id, ConnectionState.Connected);
            tunnelLease.Transfer();
            string? certWarning = SshCertificateWarningHelper
                .EvaluateServerAndGateways(server, settings, _localizer)
                .WarningMessage;

            string? x11Notice = MissingX11ServerWarning(server, x11Forwarding);
            string? openSshWarning = JoinWarnings(openSshNotice, x11Notice, certWarning);
            return new ConnectionResult(
                true,
                null,
                new TerminalSessionResult(
                    terminalSession,
                    BuildDisplayEndpoint(server),
                    server.SessionLoggingOverride)
                {
                    CredentialFreeLaunch = string.IsNullOrWhiteSpace(server.SshKeyPath),
                },
                Warning: openSshWarning);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            terminalSession.Dispose();
            knownHosts?.Dispose();
            throw;
        }
        catch (OpenSshLaunchException ex)
        {
            terminalSession.Dispose();
            knownHosts?.Dispose();
            Core.Logging.FileLogger.Warn($"Native OpenSSH launch refused: {ex.Reason}");
            string refusalKey = OpenSshLaunchFailureMessages.KeyFor(ex.Reason);
            string refusalMessage = _localizer[refusalKey];
            _connectionSm.SetError(server.Id, refusalMessage);
            return new ConnectionResult(
                false,
                refusalMessage,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(refusalKey, refusalMessage));
        }
        catch (Exception ex)
        {
            terminalSession.Dispose();
            knownHosts?.Dispose();
            Core.Logging.FileLogger.Error(
                $"Native OpenSSH ConPTY launch failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            string failureMessage = _localizer[SshLocalizationKeys.ErrorConnectionFailed];
            _connectionSm.SetError(server.Id, failureMessage);
            return new ConnectionResult(
                false,
                failureMessage,
                null,
                SshSessionDiagnosticFactory.CreatePipeModeFailure(failureMessage));
        }
    }
}
