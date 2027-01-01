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
using System.Security.Cryptography;
using System.Text;
using Heimdall.App.Localization;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Core.Utilities;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Plink;

namespace Heimdall.App.Services;

/// <summary>
/// Resolves SSH gateway chains and establishes reusable tunnels for protocol handlers.
/// </summary>
public sealed class TunnelService : ITunnelService
{
    private readonly TunnelManager _tunnelManager;
    private readonly HostKeyStore _hostKeyStore;
    private readonly IHostKeyTrustService _hostKeyTrustService;
    private readonly ConnectionStateMachine _connectionSm;
    private readonly LocalizationManager _localizer;
    private readonly IHostKeyVerifier _hostKeyVerifier;
    private readonly IPlinkHostKeyProbe _plinkHostKeyProbe;
    private readonly TimeProvider _timeProvider;

    private readonly Func<SshAgentPreference, SshAgentRegistry> _agentRegistryFactory;
    private readonly TunnelFailureLogCoalescer _failureLogCoalescer;
    private readonly TunnelFailureLogWriter _failureLogWriter;
    private readonly IDialogService? _dialogService;
    private readonly IPuttySessionRegistry _puttySessionRegistry;

    internal static readonly TimeSpan InteractiveGatewayAuthTimeout = TimeSpan.FromMinutes(2);

    private AppSettings? _currentSettings;
    private readonly RecentForwardedPortFailureTracker _forwardedPortFailures = new();
    private readonly KeyedAsyncGate _openGate = new(StringComparer.Ordinal);

    public TunnelService(
        TunnelManager tunnelManager,
        HostKeyStore hostKeyStore,
        IHostKeyTrustService hostKeyTrustService,
        ConnectionStateMachine connectionSm,
        LocalizationManager localizer,
        IHostKeyVerifier hostKeyVerifier,
        IDialogService? dialogService = null,
        IPuttySessionRegistry? puttySessionRegistry = null)
        : this(
            tunnelManager,
            hostKeyStore,
            hostKeyTrustService,
            connectionSm,
            localizer,
            hostKeyVerifier,
            new DefaultPlinkHostKeyProbe(puttySessionRegistry),
            TimeProvider.System,
            dialogService: dialogService,
            puttySessionRegistry: puttySessionRegistry)
    {
    }

    internal TunnelService(
        TunnelManager tunnelManager,
        HostKeyStore hostKeyStore,
        IHostKeyTrustService hostKeyTrustService,
        ConnectionStateMachine connectionSm,
        LocalizationManager localizer,
        IHostKeyVerifier hostKeyVerifier,
        IPlinkHostKeyProbe plinkHostKeyProbe,
        TimeProvider? timeProvider = null,
        Func<SshAgentPreference, SshAgentRegistry>? agentRegistryFactory = null,
        TunnelFailureLogCoalescer? failureLogCoalescer = null,
        TunnelFailureLogWriter? failureLogWriter = null,
        IDialogService? dialogService = null,
        IPuttySessionRegistry? puttySessionRegistry = null)
    {
        _tunnelManager = tunnelManager;
        _hostKeyStore = hostKeyStore;
        _hostKeyTrustService = hostKeyTrustService;
        _connectionSm = connectionSm;
        _localizer = localizer;
        _hostKeyVerifier = hostKeyVerifier;
        _plinkHostKeyProbe = plinkHostKeyProbe;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _agentRegistryFactory = agentRegistryFactory ?? SshAgentRegistry.CreateDefault;
        _failureLogCoalescer = failureLogCoalescer ?? new TunnelFailureLogCoalescer();
        _failureLogWriter = failureLogWriter ?? WriteTunnelFailureToFileLog;
        _dialogService = dialogService;
        _puttySessionRegistry = puttySessionRegistry ?? new WindowsPuttySessionRegistry();

        // TunnelService and TunnelManager are both DI singletons living for the
        // application lifetime, so this subscription needs no explicit teardown.
        _tunnelManager.ForwardedPortFailed += _forwardedPortFailures.Record;
    }

    /// <summary>
    /// Whether the runner will get as far as launching plink for these inputs: the same input
    /// validation it applies first, and no passphrase it would refuse.
    /// </summary>
    private static bool PlinkWillLaunch(
        SshConnectionParams gatewayParams,
        string remoteHost,
        int remotePort,
        int localPort,
        string localBindHost)
    {
        if (!string.IsNullOrWhiteSpace(gatewayParams.KeyPath) && !string.IsNullOrEmpty(gatewayParams.KeyPassphrase))
        {
            return false;
        }

        try
        {
            PlinkTunnelRunner.ValidateConnectionInputs(
                gatewayParams.Host,
                gatewayParams.Port,
                gatewayParams.Username,
                gatewayParams.KeyPath,
                remoteHost,
                remotePort,
                localPort,
                localBindHost);
            return true;
        }
        catch (Exception)
        {
            // Any failure here (an unreachable key share included) only means "do not prepare a
            // session now": the runner validates again and, told to require the session, refuses.
            return false;
        }
    }

    public void UpdateSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _currentSettings = settings;
    }

    /// <inheritdoc />
    public Heimdall.Ssh.TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort)
        => _forwardedPortFailures.GetRecent(localPort);

    /// <inheritdoc />
    public void ReleaseTunnelReference(int localPort)
    {
        _tunnelManager.ReleaseReference(localPort);
    }

    /// <inheritdoc />
    public void ReleaseTunnelReference(int localPort, long leaseId)
    {
        _tunnelManager.ReleaseReference(localPort, leaseId);
    }

    /// <summary>
    /// Checks whether the server requires a tunnel and establishes it if needed.
    /// Returns the resolved host and port to connect to.
    /// </summary>
    public async Task<TunnelSetupOutcome>
        SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false)
    {
        ct.ThrowIfCancellationRequested();
        if (SshGatewayRoute.GatewayIdFor(server, settings.GroupDefaults) is not { } gatewayId)
        {
            return new TunnelSetupOutcome(true, false, server.RemoteServer, remotePort, null, null);
        }

        bool useOsAssignedLocalPort = ShouldUseOsAssignedLocalPort(server, settings);
        TunnelResult tunnelResult = await EstablishTunnelAsync(
                server.Id,
                gatewayId,
                server.RemoteServer,
                remotePort,
                server.LocalPort,
                settings,
                ct,
                server.SocksProxyPort,
                server.RemoteBindPort,
                server.RemoteLocalPort,
                preferDistinctLoopback,
                useOsAssignedLocalPort,
                BackgroundConnectGate.Peek(server))
            .ConfigureAwait(false);

        if (!tunnelResult.Success)
        {
            return new TunnelSetupOutcome(false, false, string.Empty, 0, tunnelResult.ErrorMessage, tunnelResult.FailureCode);
        }

        int localPort = tunnelResult.Tunnel?.LocalPort ?? server.LocalPort;

        // A fresh tunnel is live on this port; drop any stale failure recorded
        // for it so it cannot mislabel a later, unrelated disconnect. A reused
        // tunnel is the same one another session is on, and a failure recorded
        // for it may be what explains that session's drop, so it stays.
        if (!tunnelResult.ReusedExistingTunnel)
        {
            _forwardedPortFailures.Clear(localPort);
        }
        var localBindHost = tunnelResult.Tunnel?.LocalBindHost ?? LoopbackBinding.DefaultHost;
        return new TunnelSetupOutcome(true, true, localBindHost, localPort, null, null)
        {
            ReusedExistingTunnel = tunnelResult.ReusedExistingTunnel,
            TunnelLeaseId = tunnelResult.Tunnel?.LeaseId ?? 0,

            // Read off the tunnel, not off the attempt. Every opening path builds its tunnel
            // record with the route already on it, and a reuse hands back a copy of that record,
            // so this one read covers a fresh SSH.NET tunnel, a Plink fallback and a reuse of
            // either. An attempt-level field would need writing on each of those paths, and the
            // two that were missed were missed exactly that way.
            GatewayRoute = tunnelResult.Tunnel?.GatewayRoute,
        };
    }

    /// <summary>
    /// Resolves the gateway chain, performs preflight, and opens a tunnel.
    /// </summary>
    private async Task<TunnelResult> EstablishTunnelAsync(
        string serverId,
        string gatewayId,
        string remoteHost,
        int remotePort,
        int localPort,
        AppSettings settings,
        CancellationToken ct,
        int socksProxyPort = 0,
        int remoteBindPort = 0,
        int remoteLocalPort = 0,
        bool preferDistinctLoopback = false,
        bool useOsAssignedLocalPort = false,
        BackgroundPromptRecorder? backgroundPrompts = null)
    {
        // An automatic reconnect asks nothing at any hop: sign-in questions, agent confirmations
        // and host keys are refused and noted for the caller.
        IHostKeyVerifier hostKeyVerifier = backgroundPrompts is null
            ? _hostKeyVerifier
            : BackgroundPrompts.HostKeyVerifier(backgroundPrompts);

        Core.Logging.FileLogger.Info(
            $"Establish tunnel: requestedPort={localPort}");

        List<SshGatewayDto> chainDtos;
        List<SshConnectionParams> chain;
        string gatewayChainKey;

        try
        {
            chainDtos = GatewayChainResolver.ResolveChainDtos(gatewayId, settings.SshGateways);
            chain = AttachInteractiveAuth(
                GatewayChainResolver.ToConnectionParams(
                    chainDtos,
                    ConnectionHelpers.DecryptPassword,
                    settings.SshAgentPreference,
                    settings.SshCryptoPolicy),
                settings,
                ct,
                backgroundPrompts);
            gatewayChainKey = BuildGatewayChainKey(chainDtos, settings.SshAgentPreference, settings.SshCryptoPolicy);
        }
        catch (GatewayChainException chainEx)
        {
            Core.Logging.FileLogger.Warn(
                $"Establish tunnel: gateway chain rejected: {chainEx.GetType().Name} Code={chainEx.Code} HResult=0x{chainEx.HResult:X8}");
            string chainMessage = TunnelFailureMessageResolver.DescribeException(chainEx, _localizer);
            _connectionSm.SetError(serverId, chainMessage);
            return new TunnelResult(false, null, chainMessage, chainEx.Code);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"Establish tunnel: gateway chain setup failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            string setupMessage = TunnelFailureMessageResolver.DescribeException(ex, _localizer);
            _connectionSm.SetError(serverId, setupMessage);
            return new TunnelResult(false, null, setupMessage, SshFailureCode.Unknown);
        }

        // Composed here, from the settings instance the chain above was resolved from, because
        // this is the instant the route is true at. Asking again later reads a fresh clone of the
        // gateway list and so answers with every edit made since - which named the wrong city in
        // a certificate question during a slow establishment.
        string? resolvedRoute = RdpTrustPromptRoute.Describe(false, gatewayId, settings.SshGateways);

        // Reuse only finds a tunnel that is already open. Two sessions through the same gateway
        // to the same target, started together, both missed it and each dialled a tunnel of its
        // own: two connections to the bastion and two sign-in prompts. The second one now waits
        // here for the first to finish, then reuses what it opened, or dials itself if that
        // attempt failed.
        using IDisposable openGate = await _openGate.EnterAsync(
                BuildReuseGateKey(
                    gatewayChainKey,
                    remoteHost,
                    remotePort,
                    socksProxyPort,
                    remoteBindPort,
                    remoteLocalPort),
                ct)
            .ConfigureAwait(false);

        TunnelInfo? existing = _tunnelManager.AcquireReusableTunnel(
            gatewayChainKey,
            remoteHost,
            remotePort,
            socksProxyPort,
            remoteBindPort,
            remoteLocalPort,
            preferDistinctLoopback);

        if (existing is not null)
        {
            if (ct.IsCancellationRequested)
            {
                _tunnelManager.ReleaseReference(existing.LocalPort, existing.LeaseId);
                ct.ThrowIfCancellationRequested();
            }
            Core.Logging.FileLogger.Info(
                $"Reusing existing tunnel on port {existing.LocalPort}");
            _connectionSm.SetTunnelInfo(serverId, existing.LocalPort, 0, existing.LeaseId);
            _connectionSm.TryTransition(serverId, Core.Models.ConnectionState.EstablishingTunnel);
            _connectionSm.TryTransition(serverId, Core.Models.ConnectionState.TunnelEstablished);

            // Endpoint and authentication edits invalidate reuse. A display-name-only edit
            // still shares this transport, whose recorded route describes its opening.
            return new TunnelResult(true, existing, null, null)
            {
                ReusedExistingTunnel = true,
            };
        }

        _connectionSm.TryTransition(serverId, Core.Models.ConnectionState.EstablishingTunnel);

        localPort = useOsAssignedLocalPort
            ? 0
            : _tunnelManager.AllocatePort(localPort);
        Core.Logging.FileLogger.Info(
            localPort == 0
                ? "Using OS-assigned tunnel port."
                : $"Allocated tunnel port: {localPort}");

        SshAgentRegistry agentRegistry = _agentRegistryFactory(settings.SshAgentPreference);
        if (chain.Any(hop => hop.AgentForwarding)
            && !agentRegistry.HasPlinkCompatibleAgent()
            && agentRegistry.HasAnyNonPlinkAgent())
        {
            string message = _localizer[SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported];
            _connectionSm.SetError(serverId, message);
            return new TunnelResult(false, null, message, SshFailureCode.PageantKeyUnavailable);
        }

        // Every hop is checked, not just the root: a hop whose only sign-in
        // source is an agent that offers nothing is doomed before the chain is
        // dialled up to it, and saying so here costs no round trip.
        ChainPreflightResult preflight = AuthPreflightChecker.CheckChain(
            chain,
            isTunnelMode: true,
            agentRegistry);
        if (!preflight.Result.Success)
        {
            string msg = FormatChainPreflightMessage(preflight, chainDtos);
            string preflightCode = preflight.Result.FailureCode?.ToString() ?? "Unclassified";
            Core.Logging.FileLogger.Warn(
                $"Tunnel preflight refused at gateway hop {preflight.FailedHopIndex + 1}/{chain.Count} ({preflightCode})");
            _connectionSm.SetError(serverId, msg);
            return new TunnelResult(false, null, msg, preflight.Result.FailureCode);
        }

        TunnelResult result;
        string localBindHost;
        try
        {
            localBindHost = preferDistinctLoopback
                ? _tunnelManager.AllocateLoopbackAlias()
                : LoopbackBinding.DefaultHost;
        }
        catch (InvalidOperationException ex)
        {
            string message = _localizer[SshLocalizationKeys.ErrorTunnelNoLoopbackAlias];
            Core.Logging.FileLogger.Warn($"Loopback alias allocation failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            _connectionSm.SetError(serverId, message);
            return new TunnelResult(false, null, message, SshFailureCode.PortInUse);
        }

        // Read once, here, because this is the last statement before the chain is
        // dialled. Every sentence composed after the refusal comes back is a claim
        // about what was offered, and the agents keep changing while a refusal is
        // in flight: a key loaded during a wrong-password timeout would otherwise
        // be counted as a key this dial presented. For one hop this is the instant
        // of that hop's dial. For a chain it is the instant of the FIRST hop's,
        // which AppendAuthFailureContext states and bounds.
        SshAgentObservation agentAtDial = agentRegistry.Observe();

        if (chain.Count == 1)
        {
            int keepAlive = settings.SshKeepAliveIntervalSeconds;
            result = await _tunnelManager.OpenTunnelAsync(
                    chain[0],
                    remoteHost,
                    remotePort,
                    localPort,
                    hostKeyStore: _hostKeyStore,
                    verifier: hostKeyVerifier,
                    cancellationToken: ct,
                    keepAliveIntervalSeconds: keepAlive,
                    socksProxyPort: socksProxyPort,
                    remoteBindPort: remoteBindPort,
                    remoteLocalPort: remoteLocalPort,
                    gatewayChainKey: gatewayChainKey,
                    localBindHost: localBindHost,
                    gatewayRoute: resolvedRoute)
                .ConfigureAwait(false);
        }
        else
        {
            result = await _tunnelManager.OpenChainedTunnelAsync(
                    chain,
                    remoteHost,
                    remotePort,
                    localPort,
                    hostKeyStore: _hostKeyStore,
                    verifier: hostKeyVerifier,
                    cancellationToken: ct,
                    socksProxyPort: socksProxyPort,
                    remoteBindPort: remoteBindPort,
                    remoteLocalPort: remoteLocalPort,
                    gatewayChainKey: gatewayChainKey,
                    localBindHost: localBindHost,
                    gatewayRoute: resolvedRoute,
                    keepAliveIntervalSeconds: settings.SshKeepAliveIntervalSeconds)
                .ConfigureAwait(false);
        }

        // The manager reports a cancelled open as a failed result. Turned into an error here, it
        // was logged as a tunnel failure, written to the connection state, and shown as a failed
        // connection the user had in fact cancelled. A cancellation of the caller's own token
        // leaves as one, the way a cancelled wait for the gate above already does.
        if (!result.Success && result.FailureCode == SshFailureCode.Cancelled)
        {
            ct.ThrowIfCancellationRequested();
        }

        // Sentences the manager composed itself travel as locale keys; formatted here,
        // once, before anything below reads or appends to the message.
        result = TunnelFailureMessageResolver.Localize(result, _localizer);

        // A refused sign-in on a single gateway. Both routes out of here used
        // to compose a message of their own and return, so on the one machine
        // state where they fire - an SSH agent actually running - the gateway's
        // own sentence was replaced by a sentence about Heimdall's fallback.
        // The refusal is composed once, first, and every route below appends to
        // it. Every route also reads the same agent observation, taken before
        // the dial, so one agent state decides the whole message - the count it
        // quotes, and whether a Plink retry was attempted at all.
        // A gateway limited to one agent key stays out: plink would offer every
        // key of Pageant.
        if (!result.Success
            && chain.Count == 1
            && chain[0].AgentKeyFingerprint is null
            && !chain[0].AgentSigning.AnyDeclined
            && result.FailureCode is SshFailureCode.AuthRejected
                or SshFailureCode.KeyRejected
                or SshFailureCode.PassphraseRejected)
        {
            TunnelResult refusal = AppendAuthFailureContext(result, chain, agentAtDial);
            string refusalMessage = refusal.ErrorMessage
                ?? _localizer[SshLocalizationKeys.ErrorTunnelFailed];

            if (agentAtDial.HasPlinkCompatibleAgent)
            {
                Core.Logging.FileLogger.Info(
                    "SSH.NET auth failed, falling back to Plink.");

                int plinkLocalPort = useOsAssignedLocalPort
                    ? _tunnelManager.AllocatePort(0)
                    : localPort;
                Core.Logging.FileLogger.Info($"Allocated Plink fallback tunnel port: {plinkLocalPort}");

                // The refusal is handed down rather than composed onto the
                // result here. What the pane shows is the message the state
                // machine holds, and Error -> Error is not a valid transition
                // there: a second SetError after the fallback has set its own
                // is dropped without a word, leaving the pane the fallback's
                // wording and the caller the belief that it composed over it.
                TunnelResult fallback = await EstablishPlinkTunnelAsync(
                        serverId,
                        chain[0],
                        remoteHost,
                        remotePort,
                        plinkLocalPort,
                        settings,
                        gatewayChainKey,
                        ct,
                        resolvedRoute,
                        preferDistinctLoopback,
                        refusalMessage,
                        socksProxyPort,
                        remoteBindPort,
                        hostKeyVerifier)
                    .ConfigureAwait(false);

                if (fallback.Success)
                {
                    return fallback;
                }

                string? fallbackObservations = AgentObservationForLog(result.FailureCode, chain, agentAtDial);
                if (fallback.FailureCode == SshFailureCode.HostKeyUnavailable)
                {
                    fallbackObservations = SshAuthFailureMessageComposer.AppendSentence(
                        fallbackObservations,
                        _localizer[SshLocalizationKeys.ErrorSshHostKeyUnavailable],
                        SshLocalizationKeys.ErrorSshHostKeyUnavailable);
                }

                ReportTunnelFailure(
                    gatewayChainKey,
                    fallback,
                    fallback.ErrorMessage ?? refusalMessage,
                    fallbackObservations);
                return fallback;
            }

            if (agentAtDial.HasAnyNonPlinkAgent)
            {
                // Why no fallback was attempted. It is an observation about
                // Heimdall, appended last, and it names no cause for the
                // gateway's refusal.
                string unusableAgentMessage = SshAuthFailureMessageComposer.AppendSentence(
                    refusalMessage,
                    _localizer[SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported],
                    SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported)
                    ?? refusalMessage;
                ReportTunnelFailure(
                    gatewayChainKey,
                    refusal,
                    unusableAgentMessage,
                    SshAuthFailureMessageComposer.AppendSentence(
                        AgentObservationForLog(refusal.FailureCode, chain, agentAtDial),
                        _localizer[SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported],
                        SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported));
                _connectionSm.SetError(serverId, unusableAgentMessage);
                return refusal with { ErrorMessage = unusableAgentMessage };
            }
        }

        if (result.Success)
        {
            int establishedLocalPort = result.Tunnel?.LocalPort ?? localPort;
            long establishedLeaseId = result.Tunnel?.LeaseId ?? 0;
            await WaitForTunnelEstablishmentOrReleaseAsync(
                    _tunnelManager,
                    establishedLocalPort,
                    settings.TunnelEstablishmentDelayMs,
                    _timeProvider,
                    ct,
                    establishedLeaseId)
                .ConfigureAwait(false);

            Core.Logging.FileLogger.Info("Tunnel established.");
            _connectionSm.SetTunnelInfo(serverId, establishedLocalPort, 0, establishedLeaseId);
            _connectionSm.TryTransition(serverId, Core.Models.ConnectionState.TunnelEstablished);

            // Nothing is stamped here. The route was set when the tunnel record was built, which
            // is the only instant every opening path passes through: this block runs AFTER the
            // establishment delay, and the tunnel is registered and reusable before it, so a
            // connection reusing it during that window read a route this line had not written
            // yet. The successful Plink fallback never reaches this block at all.
        }
        else
        {
            string? observations = AgentObservationForLog(result.FailureCode, chain, agentAtDial);
            result = AppendAuthFailureContext(result, chain, agentAtDial);
            if (SshAuthFailureDiagnoser.IsAuthRejection(result.FailureCode))
            {
                SshCertificateWarningHelper.EvaluationSummary chainCertSummary =
                    SshCertificateWarningHelper.EvaluateChain(chain, _localizer);
                string? enrichedMessage = SshCertificateWarningHelper.AppendInvalidWindowHint(
                    result.ErrorMessage,
                    chainCertSummary);
                if (!string.Equals(enrichedMessage, result.ErrorMessage, StringComparison.Ordinal))
                {
                    result = result with { ErrorMessage = enrichedMessage };
                }
            }

            string message = result.ErrorMessage ?? _localizer[SshLocalizationKeys.ErrorTunnelFailed];
            ReportTunnelFailure(gatewayChainKey, result, message, observations);
            _connectionSm.SetError(serverId, message);
        }

        return result;
    }

    /// <summary>
    /// Appends what Heimdall observed locally to the server's own refusal
    /// wording. The transport relays the sentence the gateway sent, which is
    /// true and which nothing here may drop: a wrong stored password and an
    /// unloaded agent key both come back as "Permission denied (password)", and
    /// only the server knows which it was. The appended sentence adds the one
    /// fact the user cannot see - how many keys an agent had loaded when the
    /// chain was dialled - and claims nothing about the cause.
    /// <para>
    /// The count comes from <paramref name="agentAtDial"/>, read before the
    /// chain is dialled. Reading the agents here instead would quote the state
    /// they are in after the refusal has travelled back, which is a different
    /// instant and can be a different number.
    /// </para>
    /// <para>
    /// <b>That instant is the refusing gateway's own dial for a single hop only.</b>
    /// <c>TunnelManager</c> builds each hop's client as it reaches it, and
    /// <c>SshConnectionFactory</c> takes the agent identities from the registry at
    /// the moment each hop's connection is built, so a refusal from the third hop is
    /// described with a reading taken before the first: a key loaded while the earlier
    /// hops were negotiating WAS offered to the hop that refused, and is not counted
    /// here. The sentence the user then reads is early by however long those hops
    /// took, which is the honest residue of moving the reading before the dial rather
    /// than after the refusal. Making it exact for chains means observing per hop,
    /// which means threading the registry through <c>TunnelManager</c>. The gap is
    /// named here rather than closed in prose.
    /// </para>
    /// </summary>
    private TunnelResult AppendAuthFailureContext(
        TunnelResult result,
        IReadOnlyList<SshConnectionParams> chain,
        SshAgentObservation agentAtDial)
    {
        if (result.Success || !SshAuthFailureDiagnoser.IsAuthRejection(result.FailureCode))
        {
            return result;
        }

        return result with
        {
            ErrorMessage = SshAuthFailureMessageComposer.AppendAgentObservation(
                _localizer,
                result.ErrorMessage,
                chain,
                agentAtDial.OfferableIdentityCount)
        };
    }

    private string? AgentObservationForLog(
        SshFailureCode? failureCode,
        IReadOnlyList<SshConnectionParams> chain,
        SshAgentObservation agentAtDial)
    {
        if (!SshAuthFailureDiagnoser.IsAuthRejection(failureCode))
        {
            return null;
        }

        // The same composer as the user message, with the gateway's own sentence left out: what
        // remains is fixed locale text and a count of agent keys, and names no host or account.
        return SshAuthFailureMessageComposer.AppendAgentObservation(
            _localizer,
            null,
            chain,
            agentAtDial.OfferableIdentityCount);
    }

    /// <summary>
    /// Writes one full report per (gateway chain, failure kind, message) per
    /// window. Reconnecting a session set produces the same failure once per
    /// profile; the repeats carry no new information and are recorded at Debug.
    /// <para>
    /// Neither line names a server, a gateway or a target, and neither quotes
    /// the message: the message is the coalescer's comparison key and the text
    /// shown to the user, and it can hold the gateway's own refusal wording, a
    /// host name or a user name. A line carries the failure code and two per-run
    /// numbers, one for the gateway chain and one for the diagnosis, which is
    /// enough to tell which lines belong together, then Heimdall's own diagnosis
    /// sentences when there are any.
    /// </para>
    /// </summary>
    /// <param name="gatewayChainKey">Identity of the gateway chain that failed.</param>
    /// <param name="result">The failed result, read for its failure code only.</param>
    /// <param name="message">The composed message, used as a comparison key and never written.</param>
    /// <param name="observations">
    /// Heimdall's own diagnosis sentences for this failure (agent observation, fallback
    /// refusal), built from fixed locale text without the gateway's wording; written after the
    /// identity part when present.
    /// </param>
    private void ReportTunnelFailure(
        string gatewayChainKey,
        TunnelResult result,
        string message,
        string? observations)
    {
        TunnelFailureReportDecision decision =
            _failureLogCoalescer.Evaluate(gatewayChainKey, result.FailureCode, message);

        string code = result.FailureCode?.ToString() ?? "Unclassified";
        string detail = string.IsNullOrWhiteSpace(observations) ? string.Empty : $": {observations}";
        string identity =
            $"Tunnel failed for gateway chain #{decision.ChainOrdinal} ({code}, diagnosis #{decision.DiagnosisOrdinal})";

        if (!decision.ShouldReport)
        {
            _failureLogWriter(
                false,
                $"{identity}, identical to the failure already reported; repeat {decision.SuppressedRepeats}{detail}");
            return;
        }

        string repeatSuffix = decision.SuppressedRepeats switch
        {
            0 => string.Empty,
            1 => " [1 identical failure since the previous report was logged at Debug]",
            _ => $" [{decision.SuppressedRepeats} identical failures since the previous report were logged at Debug]",
        };

        _failureLogWriter(true, $"{identity}{detail}{repeatSuffix}");
    }

    private static void WriteTunnelFailureToFileLog(bool fullReport, string message)
    {
        if (fullReport)
        {
            Core.Logging.FileLogger.Error(message);
        }
        else
        {
            Core.Logging.FileLogger.Debug(message);
        }
    }

    /// <summary>
    /// Localizes a chain pre-flight failure, naming the gateway that failed when
    /// the chain has more than one hop.
    /// </summary>
    private string FormatChainPreflightMessage(
        ChainPreflightResult preflight,
        IReadOnlyList<SshGatewayDto> chainDtos)
    {
        string message = TunnelFailureMessageResolver.ResolvePreflightMessage(preflight.Result, _localizer);
        if (chainDtos.Count <= 1
            || preflight.FailedHopIndex < 0
            || preflight.FailedHopIndex >= chainDtos.Count)
        {
            return message;
        }

        SshGatewayDto failedGateway = chainDtos[preflight.FailedHopIndex];
        string gatewayLabel = string.IsNullOrWhiteSpace(failedGateway.Name)
            ? failedGateway.Host
            : failedGateway.Name;

        // Same gateway-scoping convention as FailureClassifier.FormatMessage:
        // the label is data, the separator is punctuation, and neither needs a
        // catalogue entry of its own.
        return $"{gatewayLabel}: {message}";
    }

    /// <param name="precedingRefusal">
    /// What the gateway already said, when this fallback follows a refused
    /// SSH.NET sign-in. Every failure below is appended to it and the composed
    /// text is what reaches the connection state, so the sentence the server
    /// sent stays at the head of the message whatever the fallback runs into.
    /// </param>
    /// <param name="socksProxyPort">
    /// SOCKS proxy port the profile needs, or <c>0</c>. Plink is launched with
    /// a local forward only, so a profile that needs one is refused here rather
    /// than handed a tunnel that silently lacks it.
    /// </param>
    /// <param name="remoteBindPort">
    /// Remote reverse-forward bind port the profile needs, or <c>0</c>. Refused
    /// for the same reason as <paramref name="socksProxyPort"/>.
    /// </param>
    internal async Task<TunnelResult> EstablishPlinkTunnelAsync(
        string serverId,
        SshConnectionParams gatewayParams,
        string remoteHost,
        int remotePort,
        int localPort,
        AppSettings settings,
        string gatewayChainKey,
        CancellationToken ct,
        string? gatewayRoute,
        bool preferDistinctLoopback = false,
        string? precedingRefusal = null,
        int socksProxyPort = 0,
        int remoteBindPort = 0,
        IHostKeyVerifier? hostKeyVerifier = null)
    {
        TunnelResult Refuse(string message, SshFailureCode? code, string? messageKey = null)
        {
            string composed = SshAuthFailureMessageComposer.AppendSentence(
                precedingRefusal ?? string.Empty,
                message,
                messageKey)
                ?? string.Empty;
            _connectionSm.SetError(serverId, composed);
            return new TunnelResult(false, null, composed, code);
        }

        // Plink is not limited to the chosen key here, so it would offer every key of
        // Pageant. Refused by the launcher itself, whatever the caller checked.
        if (gatewayParams.AgentKeyFingerprint is not null)
        {
            Core.Logging.FileLogger.Warn(
                "Plink fallback refused: the gateway is limited to one SSH agent key.");
            return Refuse(
                precedingRefusal is null
                    ? _localizer[SshLocalizationKeys.ErrorTunnelFailed]
                    : string.Empty,
                SshFailureCode.AuthRejected);
        }

        // Before anything is looked up or launched: the fallback builds a
        // plink command line with a single -L, so it cannot serve a profile
        // that needs a SOCKS proxy or a reverse forward. Returning a tunnel
        // without them reported success for a proxy that did not exist, and
        // registered it under a reuse identity (0, 0) that no later attempt
        // for the same profile could match.
        if (gatewayParams.ProxyType != SshProxyType.None)
        {
            Core.Logging.FileLogger.Warn(
                $"Plink fallback refused: gateway uses outbound proxy type {gatewayParams.ProxyType}, which Plink cannot route through.");
            return Refuse(
                _localizer[SshLocalizationKeys.TunnelErrorProxyUnsupportedOnPlink],
                SshFailureCode.ForwardingFailed,
                SshLocalizationKeys.TunnelErrorProxyUnsupportedOnPlink);
        }

        if (socksProxyPort > 0 || remoteBindPort > 0)
        {
            Core.Logging.FileLogger.Warn(
                "Plink fallback refused: the profile needs a SOCKS proxy or a remote forward, which plink is not launched with.");
            return Refuse(
                _localizer[SshLocalizationKeys.ErrorPlinkForwardingModeUnsupported],
                SshFailureCode.ForwardingFailed,
                SshLocalizationKeys.ErrorPlinkForwardingModeUnsupported);
        }

        string? plinkPath = ConnectionHelpers.ResolvePlinkPath(settings.PlinkPath);
        if (string.IsNullOrWhiteSpace(plinkPath) || !File.Exists(plinkPath))
        {
            return Refuse(
                _localizer[SshLocalizationKeys.ErrorPlinkNotConfigured],
                SshFailureCode.Unknown,
                SshLocalizationKeys.ErrorPlinkNotConfigured);
        }

        string? storedFingerprint = _hostKeyTrustService.GetEffectiveEntry(gatewayParams.Host, gatewayParams.Port)?.Fingerprint;
        PlinkHostKeyDecision hostKeyDecision = await PlinkHostKeyDecider.DecideAsync(
                gatewayParams.Host,
                gatewayParams.Port,
                gatewayParams.Username,
                plinkPath,
                settings.HostKeyProbeTimeoutMs,
                storedFingerprint,
                _plinkHostKeyProbe,
                hostKeyVerifier ?? _hostKeyVerifier,
                _hostKeyTrustService,
                ct)
            .ConfigureAwait(false);

        if (!hostKeyDecision.ShouldProceed)
        {
            return Refuse(
                BuildPlinkHostKeyFailureMessage(hostKeyDecision),
                hostKeyDecision.FailureCode ?? SshFailureCode.Unknown);
        }

        string? fingerprint = hostKeyDecision.Fingerprint;
        string localBindHost;
        try
        {
            localBindHost = preferDistinctLoopback
                ? _tunnelManager.AllocateLoopbackAlias()
                : LoopbackBinding.DefaultHost;
        }
        catch (InvalidOperationException ex)
        {
            Core.Logging.FileLogger.Warn($"Loopback alias allocation failed for Plink tunnel: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            return Refuse(
                _localizer[SshLocalizationKeys.ErrorTunnelNoLoopbackAlias],
                SshFailureCode.PortInUse,
                SshLocalizationKeys.ErrorTunnelNoLoopbackAlias);
        }

        if (gatewayParams.CryptoPolicy == SshCryptoPolicy.StrictModern)
        {
            Core.Logging.FileLogger.Warn(
                "Plink fallback tunnel cannot enforce SshCryptoPolicy.StrictModern; proceeding with Plink defaults.");
        }

        // A clean saved session, loaded with -load: nothing of the user's PuTTY "Default Settings"
        // reaches this unattended tunnel. Fail closed: without it plink would run on settings this
        // application never chose.
        // Only for a launch the runner will really attempt: an input it refuses never touches the
        // registry, and the runner then reports the refusal itself.
        string? cleanSessionName = null;
        if (PlinkWillLaunch(gatewayParams, remoteHost, remotePort, localPort, localBindHost))
        {
            cleanSessionName = PlinkCleanSession.TryCreate(
                _puttySessionRegistry,
                [
                    .. PlinkCleanSession.SafeValues,
                    .. PlinkCleanSession.KeepAliveValues(settings.SshKeepAliveIntervalSeconds)
                ]);
            if (cleanSessionName is null)
            {
                _tunnelManager.ReleaseLoopbackAliasReservation(localBindHost);
                return Refuse(
                    _localizer[SshLocalizationKeys.ErrorPlinkCleanSessionUnavailable],
                    SshFailureCode.Unknown,
                    SshLocalizationKeys.ErrorPlinkCleanSessionUnavailable);
            }
        }

        // The image is identified at the lease that will be launched, after every prompt: an attested
        // bundled build receives the password through a named pipe and is started from the pinned
        // path, any other launcher keeps the temporary password file. Held until this method ends.
        using PlinkAttestationLease attestation = PlinkCompatibilityAttestation.Acquire(plinkPath);

        PlinkTunnelRunner runner = new PlinkTunnelRunner(
            settings.PlinkPortCheckIntervalMs,
            settings.PlinkKillGracePeriodMs);
        PlinkTunnelResult result;
        try
        {
            result = await runner.StartAsync(
                    attestation.LaunchPath ?? plinkPath,
                    gatewayParams.Host,
                    gatewayParams.Port,
                    gatewayParams.Username,
                    gatewayParams.KeyPath,
                    gatewayParams.Password,
                    remoteHost,
                    remotePort,
                    localPort,
                    fingerprint,
                    ct,
                    gatewayParams.KeyPassphrase,
                    _localizer[SshLocalizationKeys.ErrorPlinkPassphraseUnsupported],
                    localBindHost,
                    cleanSessionName,
                    requireCleanSession: true,
                    usePasswordPipe: attestation.FirstByteProvesConsumption)
                .ConfigureAwait(false);
        }
        catch
        {
            // Whatever ends the start - a cancellation included - the alias reserved above and
            // the runner are released here. Only the failure result used to release them, so an
            // exception kept the alias out of the pool for the life of the process.
            _tunnelManager.ReleaseLoopbackAliasReservation(localBindHost);
            runner.Dispose();
            throw;
        }
        finally
        {
            // Consumed once StartAsync returns or throws: plink read it at launch, and on any
            // failure it has been stopped. Exactly one deletion, whichever way this ends.
            if (cleanSessionName is not null)
            {
                PlinkCleanSession.Delete(_puttySessionRegistry, cleanSessionName);
            }
        }

        // The start-failure sentence takes the exception text, which now carries the resolved launch
        // path of the pinned image: show the configured path, as the ownership failures below do.
        if (result.MessageKey == TunnelMessageKeys.MessageKeyPlinkProcessStartFailed)
        {
            result = result with { MessageArguments = [plinkPath] };
        }

        result = TunnelFailureMessageResolver.Localize(result, _localizer);

        if (!result.Success)
        {
            _tunnelManager.ReleaseLoopbackAliasReservation(localBindHost);
            if (result.FailureCode == SshFailureCode.Cancelled && ct.IsCancellationRequested)
            {
                runner.Dispose();
                ct.ThrowIfCancellationRequested();
            }

            string errorMsg = result.FailureCode is SshFailureCode.TunnelPortOwnedByDifferentProcess
                    or SshFailureCode.TunnelPortNotListening
                    or SshFailureCode.TunnelPortOwnershipIndeterminate
                ? _localizer[SshLocalizationKeys.ErrorSshTunnelPortOwnershipUnattested] +
                    $" ({plinkPath})"
                : result.ErrorMessage ?? _localizer[SshLocalizationKeys.ErrorTunnelFailed];
            string plinkFailureCode = result.FailureCode?.ToString() ?? "Unclassified";
            Core.Logging.FileLogger.Debug($"Plink fallback tunnel not opened ({plinkFailureCode})");
            runner.Dispose();
            return Refuse(errorMsg, result.FailureCode);
        }

        // Through the same builder the SSH.NET paths use. This record used to be written out by
        // hand here, which is how it came to be the one opening path with no route on it: a field
        // added to the builder simply did not exist in this copy, and no test that covered the
        // builder could see the difference.
        TunnelInfo tunnelInfo = TunnelManager.BuildTunnelInfo(
            gatewayParams.Host,
            localPort,
            remoteHost,
            remotePort,
            socksProxyPort: 0,
            remoteBindPort: 0,
            remoteLocalPort: 0,
            gatewayChainKey: gatewayChainKey,
            localBindHost: localBindHost,
            gatewayRoute: gatewayRoute);

        if (!_tunnelManager.TryRegisterExternalTunnel(
                tunnelInfo,
                runner,
                () => runner.IsRunning,
                out long pLinkLeaseId))
        {
            runner.Dispose();
            return Refuse(
                _localizer[SshLocalizationKeys.ErrorTunnelPortConcurrent],
                SshFailureCode.PortInUse,
                SshLocalizationKeys.ErrorTunnelPortConcurrent);
        }

        await WaitForTunnelEstablishmentOrReleaseAsync(
                _tunnelManager,
                localPort,
                settings.TunnelEstablishmentDelayMs,
                _timeProvider,
                ct,
                pLinkLeaseId)
            .ConfigureAwait(false);

        _connectionSm.SetTunnelInfo(serverId, localPort, runner.ProcessId ?? 0, pLinkLeaseId);
        _connectionSm.TryTransition(serverId, Core.Models.ConnectionState.TunnelEstablished);
        Core.Logging.FileLogger.Info(
            $"Plink tunnel established (pid={runner.ProcessId?.ToString() ?? "unknown"})");

        return new TunnelResult(true, tunnelInfo with { LeaseId = pLinkLeaseId }, null, null);
    }

    /// <summary>
    /// Waits out the establishment delay on a tunnel that is already registered
    /// and referenced, and releases that reference if the wait is cancelled.
    /// </summary>
    /// <remarks>
    /// Every opening path registers its tunnel, with one reference, before this
    /// wait, and tells the connection state the port only after it. A
    /// cancellation in between used to leave a tunnel nobody knew the port of:
    /// the orphan cleanup on close found nothing to release, and the SSH.NET or
    /// plink tunnel stayed open until the application exited or the user closed
    /// it by hand from the tunnels list.
    /// </remarks>
    /// <param name="tunnelManager">Registry holding the tunnel's reference.</param>
    /// <param name="localPort">Local port the tunnel was registered under.</param>
    /// <param name="delayMs">Establishment delay, in milliseconds; non-positive means none.</param>
    /// <param name="timeProvider">Clock the delay is measured on.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    internal static async Task WaitForTunnelEstablishmentOrReleaseAsync(
        TunnelManager tunnelManager,
        int localPort,
        int delayMs,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        long leaseId = 0)
    {
        ArgumentNullException.ThrowIfNull(tunnelManager);

        try
        {
            await WaitForTunnelEstablishmentAsync(delayMs, timeProvider, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Core.Logging.FileLogger.Info(
                $"Tunnel establishment on port {localPort} was cancelled; releasing the tunnel reference.");
            tunnelManager.ReleaseReference(localPort, leaseId);
            throw;
        }
    }

    internal static Task WaitForTunnelEstablishmentAsync(
        int delayMs,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        cancellationToken.ThrowIfCancellationRequested();

        return delayMs <= 0
            ? Task.CompletedTask
            : Task.Delay(TimeSpan.FromMilliseconds(delayMs), timeProvider, cancellationToken);
    }

    internal static bool ShouldUseOsAssignedLocalPort(ServerProfileDto server, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(settings);

        if (server.SocksProxyPort > 0 || server.RemoteBindPort > 0)
        {
            return false;
        }

        if (server.LocalPort <= 0)
        {
            return true;
        }

        return server.LocalPort == GetSuggestedTunnelPort(server.ConnectionType, settings);
    }

    private static int GetSuggestedTunnelPort(string? connectionType, AppSettings settings)
    {
        if (string.Equals(connectionType, "RDP", StringComparison.OrdinalIgnoreCase))
        {
            return settings.DefaultRdpTunnelPort;
        }

        if (string.Equals(connectionType, "WINRM", StringComparison.OrdinalIgnoreCase))
        {
            return DefaultPorts.WinRmTunnel;
        }

        return settings.DefaultSshTunnelPort;
    }

    // The key carries what reuse matches on. The loopback preference is left out on purpose:
    // it only narrows which tunnel a caller may reuse, and keying on it let an embedded and an
    // external session to one target, started together, each dial its own tunnel. Waiting
    // costs a caller whose preference the first tunnel does not meet nothing but the wait. A
    // reverse forward with no local port of its own targets its bind port, as the manager
    // reads it.
    internal static string BuildReuseGateKey(
        string gatewayChainKey,
        string remoteHost,
        int remotePort,
        int socksProxyPort,
        int remoteBindPort,
        int remoteLocalPort) =>
        string.Join(
            '\n',
            gatewayChainKey,
            remoteHost,
            remotePort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            socksProxyPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            remoteBindPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (remoteBindPort <= 0 ? 0 : remoteLocalPort > 0 ? remoteLocalPort : remoteBindPort)
                .ToString(System.Globalization.CultureInfo.InvariantCulture));

    internal static string BuildGatewayChainKey(
        IReadOnlyList<SshGatewayDto> chainDtos,
        SshAgentPreference agentPreference = SshAgentPreference.AutoOpenSshFirst,
        SshCryptoPolicy cryptoPolicy = SshCryptoPolicy.Standard)
    {
        ArgumentNullException.ThrowIfNull(chainDtos);
        if (chainDtos.Count == 0)
        {
            return string.Empty;
        }

        using MemoryStream payload = new MemoryStream();
        WriteLengthPrefixedString(payload, agentPreference.ToString());
        if (cryptoPolicy != SshCryptoPolicy.Standard)
        {
            WriteLengthPrefixedString(payload, cryptoPolicy.ToString());
        }
        foreach (SshGatewayDto gateway in chainDtos)
        {
            WriteLengthPrefixedString(payload, gateway.Id ?? string.Empty);
            WriteLengthPrefixedString(payload, gateway.Host);
            WriteLengthPrefixedString(payload, gateway.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            WriteLengthPrefixedString(payload, gateway.User);
            WriteLengthPrefixedString(payload, gateway.KeyPath ?? string.Empty);
            WriteLengthPrefixedString(payload, gateway.SshPasswordEncrypted ?? string.Empty);
            // Null and empty have different legacy credential mapping semantics.
            WriteLengthPrefixedString(payload, gateway.SshKeyPassphraseEncrypted is null ? "legacy" : "explicit");
            WriteLengthPrefixedString(payload, gateway.SshKeyPassphraseEncrypted ?? string.Empty);
            WriteLengthPrefixedString(payload, gateway.SshAgentKeyFingerprint ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(gateway.SshCertificatePath))
            {
                WriteLengthPrefixedString(payload, "cert:" + gateway.SshCertificatePath);
            }

            if (gateway.SshCryptoPolicy is { } gwPolicy)
            {
                WriteLengthPrefixedString(payload, "policy:" + gwPolicy);
            }

            if (gateway.SshProxyType != SshProxyType.None)
            {
                WriteLengthPrefixedString(payload, "proxy:" + gateway.SshProxyType);
                WriteLengthPrefixedString(payload, gateway.SshProxyHost ?? string.Empty);
                WriteLengthPrefixedString(payload, gateway.SshProxyPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
                WriteLengthPrefixedString(payload, gateway.SshProxyUsername ?? string.Empty);
                WriteLengthPrefixedString(payload, gateway.SshProxyPasswordEncrypted ?? string.Empty);
            }
        }

        byte[] hash = SHA256.HashData(payload.ToArray());
        return $"v2:sha256:{Convert.ToBase64String(hash)}";
    }

    private static void WriteLengthPrefixedString(Stream destination, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        int length = bytes.Length;

        destination.WriteByte((byte)(length >> 24));
        destination.WriteByte((byte)(length >> 16));
        destination.WriteByte((byte)(length >> 8));
        destination.WriteByte((byte)length);
        destination.Write(bytes, 0, bytes.Length);
    }

    private string BuildPlinkHostKeyFailureMessage(PlinkHostKeyDecision decision)
    {
        if (decision.FailureCode == SshFailureCode.HostKeyRevoked)
        {
            return SshFailureMessageBuilder.HostKeyRevoked(_localizer);
        }

        if (decision.FailureCode == SshFailureCode.HostKeyMismatch
            && decision.StoredFingerprint is not null
            && decision.PresentedFingerprint is not null)
        {
            return SshFailureMessageBuilder.HostKeyMismatch(
                _localizer,
                decision.StoredFingerprint,
                decision.PresentedFingerprint);
        }

        if (decision.FailureCode == SshFailureCode.Cancelled)
        {
            return SshFailureMessageBuilder.Cancelled(_localizer);
        }

        if (decision.FailureCode == SshFailureCode.HostKeyUnavailable)
        {
            return SshFailureMessageBuilder.HostKeyUnavailable(_localizer);
        }

        return decision.FailureMessageKey is null
            ? _localizer[SshLocalizationKeys.ErrorTunnelFailed]
            : _localizer[decision.FailureMessageKey];
    }

    private List<SshConnectionParams> AttachInteractiveAuth(
        List<SshConnectionParams> chain,
        AppSettings settings,
        CancellationToken ct,
        BackgroundPromptRecorder? backgroundPrompts = null)
    {
        Action<ISshAgentKey> beforeAgentSign = SshAgentSignConfirmHelper.BuildBeforeSignNotification(
            _localizer,
            reportStatus: null);

        return chain.Select(hop => new SshConnectionParams
        {
            Host = hop.Host,
            Port = hop.Port,
            LogicalHost = hop.LogicalHost,
            LogicalPort = hop.LogicalPort,
            Username = hop.Username,
            KeyPath = hop.KeyPath,
            CertificatePath = hop.CertificatePath,
            Password = hop.Password,
            KeyPassphrase = hop.KeyPassphrase,
            UseLegacyPasswordAsKeyPassphrase = hop.UseLegacyPasswordAsKeyPassphrase,
            LegacyCredentialName = hop.LegacyCredentialName,
            ProfileId = hop.ProfileId,
            SshAgentPreference = hop.SshAgentPreference,
            AgentKeyFingerprint = hop.AgentKeyFingerprint,
            OnBeforeAgentSign = beforeAgentSign,
            ConfirmAgentSign = backgroundPrompts is not null
                ? BackgroundPrompts.AgentConfirm(settings, backgroundPrompts)
                : SshAgentSignConfirmHelper.BuildConfirmCallback(
                    settings,
                    hop.HostKeyVerificationHost,
                    hop.HostKeyVerificationPort,
                    _localizer,
                    ct),
            AgentForwarding = hop.AgentForwarding,
            Compression = hop.Compression,
            CryptoPolicy = hop.CryptoPolicy,
            ProxyType = hop.ProxyType,
            ProxyHost = hop.ProxyHost,
            ProxyPort = hop.ProxyPort,
            ProxyUsername = hop.ProxyUsername,
            ProxyPassword = hop.ProxyPassword,
            X11Forwarding = hop.X11Forwarding,
            ConnectTimeout = hop.ConnectTimeout,
            AuthenticationTimeout = _dialogService is not null && backgroundPrompts is null
                ? InteractiveGatewayAuthTimeout
                : hop.AuthenticationTimeout,
            KeepAliveIntervalSeconds = hop.KeepAliveIntervalSeconds,
            KeyboardInteractive = hop.KeyboardInteractive,
            AgentSigning = hop.AgentSigning,
            KeyboardInteractiveResponder = backgroundPrompts is not null
                ? BackgroundPrompts.Responder(backgroundPrompts)
                : _dialogService is null
                ? hop.KeyboardInteractiveResponder
                : request =>
                {
                    ct.ThrowIfCancellationRequested();
                    return _dialogService.ShowPasswordInputAsync(
                        _localizer[SshLocalizationKeys.InteractivePromptTitle],
                        string.Format(
                            _localizer[SshLocalizationKeys.InteractivePromptMessage],
                            hop.HostKeyVerificationHost,
                            hop.Username,
                            ServerPromptText.Sanitize(request)),
                        ct).GetAwaiter().GetResult();
                }
        }).ToList();
    }
}
