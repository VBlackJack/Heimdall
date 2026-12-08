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

using System.Globalization;
using System.Net;
using Heimdall.App.Localization;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Sftp;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;

namespace Heimdall.App.Services.Handlers;

/// <summary>
/// Handles SFTP connection logic.
/// </summary>
internal sealed class SftpHandler : IProtocolHandler
{
    private readonly ITunnelService _tunnelService;
    private readonly ConnectionStateMachine _connectionSm;
    private readonly LocalizationManager _localizer;
    private readonly HostKeyStore _hostKeyStore;
    private readonly IHostKeyVerifier _hostKeyVerifier;
    private readonly IDialogService _dialogService;
    private readonly ConnectBrowserDelegate _connectBrowser;
    private readonly Func<SshAgentPreference, SshAgentRegistry> _agentRegistryFactory;

    /// <summary>How the handler reaches a remote host. Substitutable for tests only.</summary>
    internal delegate Task ConnectBrowserDelegate(
        SftpBrowser browser,
        SshConnectionParams sshParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        CancellationToken ct);

    /// <param name="dialogService">
    /// Non-optional deliberately. An optional dialog service defaulting to null is how a
    /// feature ships fully tested and completely inert because nothing wired it - the
    /// shape this repository has already paid for once, with a close guard attached to no
    /// host for weeks.
    /// </param>
    /// <param name="connectBrowser">
    /// Test seam only, defaulted to the real call. Follows the precedent already used by
    /// the SSH and WinRM handlers.
    /// </param>
    /// <param name="agentRegistryFactory">
    /// Test seam only, defaulted to the real agents. Used to check, before any prompt or tunnel,
    /// that the agent key a session names is loaded.
    /// </param>
    public SftpHandler(
        ITunnelService tunnelService,
        ConnectionStateMachine connectionSm,
        LocalizationManager localizer,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        IDialogService dialogService,
        ConnectBrowserDelegate? connectBrowser = null,
        Func<SshAgentPreference, SshAgentRegistry>? agentRegistryFactory = null)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        _tunnelService = tunnelService;
        _connectionSm = connectionSm;
        _localizer = localizer;
        _hostKeyStore = hostKeyStore;
        _hostKeyVerifier = hostKeyVerifier;
        _dialogService = dialogService;
        _connectBrowser = connectBrowser
            ?? ((browser, sshParams, store, verifier, token) =>
                browser.ConnectAsync(sshParams, store, verifier, token));
        _agentRegistryFactory = agentRegistryFactory ?? SshAgentRegistry.CreateDefault;
    }

    public string Protocol => "SFTP";

    /// <summary>
    /// Establishes an SFTP browser session, optionally through a tunnel.
    /// Returns a connected <see cref="SftpBrowser"/> on success.
    /// </summary>
    public Task<ConnectionResult> ConnectAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct,
        RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
        => ConnectCoreAsync(server, settings, preResolvedHostKeyVerifier: null, ct);

    /// <summary>
    /// Companion SFTP entry point that reuses the parent SSH session's already-pinned host-key
    /// verifier to avoid redundant host-key probes even on dual-algorithm or CA-signed hosts.
    /// </summary>
    public Task<ConnectionResult> ConnectCompanionAsync(
        ServerProfileDto server,
        AppSettings settings,
        PinnedFingerprintVerifier? preResolvedHostKeyVerifier,
        CancellationToken ct)
        => ConnectCoreAsync(server, settings, preResolvedHostKeyVerifier, ct);

    private async Task<ConnectionResult> ConnectCoreAsync(
        ServerProfileDto server,
        AppSettings settings,
        PinnedFingerprintVerifier? preResolvedHostKeyVerifier,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.SftpBrowserEnabled)
        {
            var msg = _localizer["ErrorSftpBrowserDisabled"];
            _connectionSm.SetError(server.Id, msg);
            return new ConnectionResult(false, msg, null);
        }

        _connectionSm.TryTransition(server.Id, ConnectionState.ValidatingConfig);

        if (string.IsNullOrWhiteSpace(server.RemoteServer))
        {
            var msg = _localizer["ErrorInvalidTargetHost"];
            _connectionSm.SetError(server.Id, msg);
            return new ConnectionResult(false, msg, null);
        }

        var host = server.RemoteServer;
        if (!IsValidSftpHost(host))
        {
            var msg = _localizer["ErrorInvalidTargetHost"];
            _connectionSm.SetError(server.Id, msg);
            return new ConnectionResult(false, msg, null);
        }

        var port = server.SshPort > 0 ? server.SshPort : DefaultPorts.Ssh;
        if (!InputValidator.ValidatePortRange(port))
        {
            var msg = _localizer.Format("ErrorInvalidPort", port.ToString(CultureInfo.InvariantCulture));
            _connectionSm.SetError(server.Id, msg);
            return new ConnectionResult(false, msg, null);
        }

        // SFTP has no external launcher to fall back on, so a blank login name is
        // always fatal. Refused before the tunnel and the host-key prompt, for the same
        // reason as the SSH handler.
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

        // A session that names an agent key nobody holds is refused here: before the tunnel, the
        // host-key prompt and the password dialog the failure path would otherwise open.
        if (server.SshAgentKeyFingerprint is { } chosenFingerprint
            && await SshAgentKeyPreflight.LocateAsync(
                    chosenFingerprint,
                    _agentRegistryFactory(settings.SshAgentPreference),
                    timeout: TimeSpan.FromMilliseconds(settings.SshAgentLookupTimeoutMs),
                    ct: ct)
                .ConfigureAwait(false) is null)
        {
            string keyMsg = _localizer.Format(SshLocalizationKeys.ErrorSshAgentKeyNotLoaded, chosenFingerprint);
            _connectionSm.SetError(server.Id, keyMsg);
            return new ConnectionResult(
                false,
                keyMsg,
                null,
                SshSessionDiagnosticFactory.CreatePreflightFailure(
                    SshLocalizationKeys.ErrorSshAgentKeyNotLoaded,
                    keyMsg,
                    SshFailureCode.AgentKeyNotLoaded));
        }

        TunnelSetupOutcome tunnelOutcome =
            await _tunnelService.SetupTunnelIfNeededAsync(server, port, settings, ct)
                .ConfigureAwait(false);
        (bool tunnelOk, bool usesTunnel, string targetHost, int targetPort, string? tunnelError) = tunnelOutcome;
        long tunnelLeaseId = tunnelOutcome.TunnelLeaseId;

        if (!tunnelOk)
        {
            return new ConnectionResult(false, tunnelError, null, SshSessionDiagnosticFactory.CreateGatewayFailure(tunnelError));
        }

        _connectionSm.TryTransition(server.Id, ConnectionState.LaunchingSftp);

        SshCapabilityNotice? capabilityNotice = SshCapabilityScope.Evaluate(
            SshResolvedPath.Direct,
            x11Forwarding: false,
            compression: server.SshCompression);
        string? capabilityWarning = capabilityNotice is null
            ? null
            : _localizer[capabilityNotice.StatusLocalizationKey];

        using CancellationTokenSource promptLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool isCompanionSession = server.Id.StartsWith("sftp-", StringComparison.Ordinal);

        // An automatic reconnect (and the companion pane of one) asks nothing: sign-in questions,
        // agent confirmations and host keys are refused and noted, and the caller reports it.
        BackgroundPromptRecorder? backgroundPrompts = BackgroundConnectGate.Peek(server);
        IHostKeyVerifier hostKeyVerifier = backgroundPrompts is null
            ? _hostKeyVerifier
            : BackgroundPrompts.HostKeyVerifier(backgroundPrompts);

        // One builder for both attempts. SshConnectionParams is sealed with init-only
        // members and there is no `with` expression, so a hand-copied retry object is the
        // one silent bug this change could ship: fourteen properties where thirteen
        // matching and one drifting would look exactly like a working feature.
        SshConnectionParams BuildSshParams(string? password) => new()
        {
            Host = targetHost,
            Port = targetPort,
            LogicalHost = usesTunnel ? server.RemoteServer : null,
            LogicalPort = usesTunnel ? port : null,
            Username = server.SshUsername ?? string.Empty,
            Password = password,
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
                    port,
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
            KeepAliveIntervalSeconds = settings.SshKeepAliveIntervalSeconds,
            SkipHostKeyProbeIfTrusted = isCompanionSession,
            PreResolvedHostKeyVerifier = preResolvedHostKeyVerifier,
            AuthenticationTimeout = TimeSpan.FromMinutes(2),
            KeyboardInteractiveResponder = backgroundPrompts is not null
                ? BackgroundPrompts.Responder(backgroundPrompts)
                : request =>
            {
                promptLifetime.Token.ThrowIfCancellationRequested();
                return _dialogService.ShowPasswordInputAsync(
                    _localizer[SshLocalizationKeys.InteractivePromptTitle],
                    string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        _localizer[SshLocalizationKeys.InteractivePromptMessage],
                        server.RemoteServer,
                        server.SshUsername,
                        ServerPromptText.Sanitize(request)),
                    promptLifetime.Token).GetAwaiter().GetResult();
            }
        };

        // The tunnel outlives a failed attempt now, and is released once, here. Releasing
        // it inside a catch was destructive rather than a dereference: the forward is
        // disposed at zero references, and a profile with no explicit local port would get
        // a DIFFERENT, OS-assigned port on any re-setup. This also closes a pre-existing
        // leak - anything throwing between the tunnel setup and the first connect used to
        // leave it open.
        bool releaseTunnel = usesTunnel;
        try
        {
            string? attemptPassword = ConnectionHelpers.DecryptPassword(server.SshPasswordEncrypted);

            for (int attempt = 1; attempt <= SftpPasswordPromptPolicy.MaxConnectAttempts; attempt++)
            {
                SshConnectionParams sshParams = BuildSshParams(attemptPassword);
                var browser = new SftpBrowser();
                SshFailureInfo failure;

                try
                {
                    await _connectBrowser(browser, sshParams, _hostKeyStore, hostKeyVerifier, ct)
                        .ConfigureAwait(false);

                    _connectionSm.TryTransition(server.Id, ConnectionState.Connected);

                    // The session takes ownership of the tunnel from here.
                    releaseTunnel = false;
                    string? certWarning = SshCertificateWarningHelper
                        .EvaluateServerAndGateways(server, settings, _localizer)
                        .WarningMessage;
                    capabilityWarning = (capabilityWarning, certWarning) switch
                    {
                        (not null, not null) => $"{capabilityWarning} {certWarning}",
                        (not null, null) => capabilityWarning,
                        (null, not null) => certWarning,
                        _ => null
                    };
                    return new ConnectionResult(true, null, new SftpSessionBundle(
                        browser,
                        sshParams,
                        server.SessionLoggingOverride),
                        Warning: capabilityWarning);
                }
                catch (HostKeyRejectedException ex)
                {
                    browser.Dispose();

                    if (ex.Reason == HostKeyRejectionReason.Revoked)
                    {
                        var revokedMessage = SshFailureMessageBuilder.HostKeyRevoked(_localizer);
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
                        var certMessage = SshFailureMessageBuilder.HostCertificateInvalid(_localizer);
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
                        var message = BuildHostKeyMismatchMessage(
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

                    var messageCancelled = BuildCancelledMessage();
                    _connectionSm.SetError(server.Id, messageCancelled);
                    return new ConnectionResult(
                        false,
                        messageCancelled,
                        null,
                        SshSessionDiagnosticFactory.FromClassifiedFailure(
                            new SshFailureInfo(SshFailureCode.Cancelled, messageCancelled, false, ex)));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // The user's own cancel, not a failure. Without this arm it lands in
                    // the generic catch and is classified as a timeout, so the user is
                    // shown an error modal for something they asked for.
                    browser.Dispose();
                    throw;
                }
                catch (Exception ex)
                {
                    browser.Dispose();
                    failure = FailureClassifier.Classify(ex, sshParams);
                    Core.Logging.FileLogger.Warn($"SFTP connect failed: {failure.Code} ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
                }

                bool mayRetype = attempt < SftpPasswordPromptPolicy.MaxConnectAttempts
                    && server.AllowCredentialPrompt
                    && SftpPasswordPromptPolicy.AllowsPasswordRetry(failure.Code);

                if (mayRetype)
                {
                    // Asked outside the catch: the dialog's own failures must not be
                    // reclassified as connection failures.
                    string? typed = await PromptForPasswordAsync(server, attemptPassword, ct)
                        .ConfigureAwait(false);

                    if (!string.IsNullOrEmpty(typed))
                    {
                        attemptPassword = typed;
                        continue;
                    }
                }

                // Localized here, which the SFTP path never did: the classifier's message
                // is an English literal, and the SSH path routes the same failure through
                // the catalogue. The same server produced English from one protocol and
                // French from the other.
                SshFailureInfo localized = SshFailureLocalizer.Localize(failure, _localizer, targetHost);
                if (SshAuthFailureDiagnoser.IsAuthRejection(failure.Code))
                {
                    SshCertificateWarningHelper.EvaluationSummary sftpCertSummary =
                        SshCertificateWarningHelper.EvaluateServerAndGateways(server, settings, _localizer);
                    string enriched = SshCertificateWarningHelper.AppendInvalidWindowHint(localized.Message, sftpCertSummary)
                        ?? localized.Message;
                    localized = localized with { Message = enriched };
                }

                _connectionSm.SetError(server.Id, localized.Message);
                return new ConnectionResult(
                    false,
                    localized.Message,
                    null,
                    SshSessionDiagnosticFactory.FromClassifiedFailure(localized));
            }

            throw new InvalidOperationException(
                "The SFTP connect loop must return from inside its body.");
        }
        finally
        {
            if (releaseTunnel)
            {
                ReleaseTunnelIfNeeded(usesTunnel, targetPort, tunnelLeaseId);
            }
        }
    }

    /// <summary>
    /// Offers a password for a connection that has already failed for want of one.
    /// </summary>
    /// <remarks>
    /// The typed value goes into a fresh <see cref="SshConnectionParams"/> and nowhere
    /// else. It is never written back to the profile, never protected to disk, never
    /// logged, and never persisted in any form - the handler holds no configuration
    /// manager, so the write-back path is not merely avoided but unreachable from here.
    /// It dies with the attempt; the next connection asks again.
    /// <para>
    /// The message is chosen on what was actually SENT rather than on the failure code,
    /// because the classifier's "no supported authentication method" is its default arm
    /// and can fire with a password present.
    /// </para>
    /// </remarks>
    private Task<string?> PromptForPasswordAsync(
        ServerProfileDto server,
        string? attemptedPassword,
        CancellationToken ct)
    {
        // The logical host, not the tunnel endpoint: through a tunnel the latter is a
        // loopback bind address, which names nothing the user recognizes.
        string account = string.IsNullOrWhiteSpace(server.SshUsername)
            ? server.RemoteServer ?? string.Empty
            : $"{server.SshUsername}@{server.RemoteServer}";

        string messageKey = string.IsNullOrEmpty(attemptedPassword)
            ? SshLocalizationKeys.DialogSftpPasswordPromptNoCredential
            : SshLocalizationKeys.DialogSftpPasswordPromptRefused;

        return _dialogService.ShowPasswordInputAsync(
            _localizer[SshLocalizationKeys.DialogSftpPasswordPromptTitle],
            _localizer.Format(messageKey, account),
            ct);
    }


    private static bool IsValidSftpHost(string host)
    {
        return !string.IsNullOrWhiteSpace(host)
            && (InputValidator.ValidateDomain(host) || IPAddress.TryParse(host, out _));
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

    private string BuildHostKeyMismatchMessage(
        string storedFingerprint,
        string presentedFingerprint)
    {
        var message = _localizer["ErrorHostKeyMismatch"];
        if (string.Equals(message, "ErrorHostKeyMismatch", StringComparison.Ordinal))
        {
            message = "SSH host key mismatch - possible MITM. Stored fingerprint differs from server-presented fingerprint.";
        }

        var detail = _localizer.Format(
            "ErrorHostKeyMismatchDetail",
            storedFingerprint,
            presentedFingerprint);
        if (string.Equals(detail, "ErrorHostKeyMismatchDetail", StringComparison.Ordinal))
        {
            detail = $"Stored: {storedFingerprint}. Presented: {presentedFingerprint}.";
        }

        return $"{message} {detail}";
    }

    private string BuildCancelledMessage()
    {
        var message = _localizer["ErrorSshCancelled"];
        return string.Equals(message, "ErrorSshCancelled", StringComparison.Ordinal)
            ? "Connection was cancelled."
            : message;
    }
}
