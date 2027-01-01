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
using System.Net.Sockets;
using Heimdall.Core.Configuration;
using Heimdall.Core.Ssh;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.Ssh;

/// <summary>
/// Manages the lifecycle of SSH port-forwarding tunnels. Thread-safe.
/// Replaces the legacy plink-based tunnel management with in-process SSH.NET tunnels.
/// </summary>
public sealed partial class TunnelManager : IDisposable
{
    internal delegate Task<PinnedFingerprintVerifier> ResolvePinnedVerifier(
        SshConnectionParams connectionParams,
        string verificationHost,
        int verificationPort,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken cancellationToken);

    internal delegate Task ConnectSshClient(
        SshClient client,
        string verificationHost,
        int verificationPort,
        PinnedFingerprintVerifier pinnedVerifier,
        CancellationToken cancellationToken,
        string cancelLogMessage);

    /// <summary>
    /// Adds <paramref name="port"/> to <paramref name="client"/>, starts it, and returns the local
    /// port it is bound to.
    /// </summary>
    internal delegate int StartLocalForward(
        SshClient client,
        ForwardedPortLocal port,
        int requestedLocalPort,
        string logContext);

    private readonly ConcurrentDictionary<int, TunnelSession> _activeTunnels = new();
    private readonly ConcurrentDictionary<int, ExternalTunnelSession> _externalTunnels = new();
    private readonly ConcurrentDictionary<int, int> _refCounts = new();

    // Every reference handed out by an open or a reuse, by lease, with the port it was taken
    // on. Guarded by _registryLock.
    private readonly Dictionary<long, int> _leasePorts = new();
    private long _lastLeaseId;
    private int _nextRemoteTrackingKey;
    private readonly HashSet<string> _reservedLoopbackAliases = new(StringComparer.Ordinal);
    private readonly object _registryLock = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly ResolvePinnedVerifier _resolvePinnedVerifier;
    private readonly Func<SshConnectionParams, SshClient> _createSshClient;
    private readonly ConnectSshClient _connectSshClient;
    private readonly StartLocalForward _startLocalForward;
    private readonly Timer? _livenessTimer;
    private int _livenessSweepQueued;
    private volatile bool _disposed;

    /// <summary>
    /// How often every registered tunnel is checked for a connection that has gone.
    /// </summary>
    internal static readonly TimeSpan DefaultLivenessSweepInterval = TimeSpan.FromSeconds(15);

    public TunnelManager()
        : this(
            ResolvePinnedVerifierAsync,
            SshConnectionFactory.CreateSshClient,
            ConnectSshClientWithCancellationAsync)
    {
    }

    internal TunnelManager(
        ResolvePinnedVerifier resolvePinnedVerifier,
        Func<SshConnectionParams, SshClient> createSshClient,
        ConnectSshClient connectSshClient)
        : this(resolvePinnedVerifier, createSshClient, connectSshClient, StartLocalForwardOnClient)
    {
    }

    /// <summary>
    /// Initialises a manager whose local port forwards are started by <paramref name="startLocalForward"/>.
    /// </summary>
    /// <remarks>
    /// A forward only starts on a connected SSH session, so without this seam a chain could not
    /// be followed past its first hop without a real SSH server, and the order of the dials, the
    /// host each hop's key is pinned to and the clean-up after a failed hop went untested.
    /// </remarks>
    internal TunnelManager(
        ResolvePinnedVerifier resolvePinnedVerifier,
        Func<SshConnectionParams, SshClient> createSshClient,
        ConnectSshClient connectSshClient,
        StartLocalForward startLocalForward,
        TimeSpan? livenessSweepInterval = null)
    {
        _resolvePinnedVerifier = resolvePinnedVerifier
            ?? throw new ArgumentNullException(nameof(resolvePinnedVerifier));
        _createSshClient = createSshClient
            ?? throw new ArgumentNullException(nameof(createSshClient));
        _connectSshClient = connectSshClient
            ?? throw new ArgumentNullException(nameof(connectSshClient));
        _startLocalForward = startLocalForward
            ?? throw new ArgumentNullException(nameof(startLocalForward));

        TimeSpan interval = livenessSweepInterval ?? DefaultLivenessSweepInterval;
        if (interval > TimeSpan.Zero && interval != Timeout.InfiniteTimeSpan)
        {
            _livenessTimer = new Timer(_ => SweepDeadTunnels(), null, interval, interval);
        }
    }

    /// <summary>Raised when a tunnel is successfully opened.</summary>
    public event Action<TunnelInfo>? TunnelOpened;

    /// <summary>Raised when a tunnel is closed (localPort, optional error message).</summary>
    public event Action<int, string?>? TunnelClosed;

    /// <summary>
    /// Raised when a local-forwarded port reports a failure - typically the
    /// gateway being unable to reach the forward's remote target.
    /// </summary>
    public event Action<TunnelForwardedPortFailure>? ForwardedPortFailed;

    /// <summary>
    /// Raised after <see cref="TunnelClosed"/> when a tunnel was closed because its connection
    /// had gone, rather than because someone closed it.
    /// </summary>
    /// <remarks>
    /// The argument is the port shown to the user, which is not the registry key for a remote-only
    /// tunnel. <see cref="TunnelLossNoticed"/> carries the tracking key as well.
    /// </remarks>
    public event Action<int>? TunnelLost;

    /// <summary>
    /// Raised right after <see cref="TunnelLost"/> for the same loss, naming the tracking key the
    /// tunnel was registered under together with the port to show.
    /// </summary>
    public event Action<TunnelLossNotice>? TunnelLossNoticed;

    /// <summary>
    /// Increments the reference count for a tunnel on the specified local port.
    /// Call this when a new session begins using an existing tunnel.
    /// </summary>
    /// <param name="localPort">Local port of the tunnel to reference.</param>
    public void AddReference(int localPort)
    {
        lock (_registryLock)
        {
            if (!IsPortTracked(localPort))
            {
                return;
            }

            AddReferenceUnderLock(localPort);
        }
    }

    /// <summary>
    /// Decrements the reference count for a tunnel on the specified local port.
    /// Returns true if the count has reached zero (or no refs were tracked),
    /// meaning the caller should close the tunnel. Returns false if other
    /// sessions still reference the tunnel.
    /// </summary>
    /// <param name="localPort">Local port of the tunnel to release.</param>
    /// <returns>True if the tunnel should be closed; false if still in use.</returns>
    public bool ReleaseReference(int localPort)
    {
        IDisposable? detached;
        bool shouldClose;

        lock (_registryLock)
        {
            // Keeps the leases in step with the count: one reference given back by port is one
            // lease on that port fewer.
            long anyLease = _leasePorts.FirstOrDefault(pair => pair.Value == localPort).Key;
            if (anyLease != 0)
            {
                _leasePorts.Remove(anyLease);
            }

            shouldClose = ReleaseCountUnderLock(localPort, out detached);
        }

        if (detached is not null)
        {
            DisposeAndNotifyClosed(localPort, detached);
        }

        return shouldClose;
    }

    /// <summary>
    /// Gives back the reference <paramref name="leaseId"/>, handed out by the open or the reuse
    /// that returned it, and closes the tunnel when it was the last one.
    /// </summary>
    /// <remarks>
    /// A release by port alone acted on whatever tunnel held the port at that moment, as many
    /// times as it was called. A session whose connect failed gave its tunnel back from the
    /// handler and again from its pane close, which closed a tunnel another tab still shared;
    /// and a holder of a tunnel closed from the Tunnels pane could later release a newer
    /// tunnel that had taken the same port. A lease is given back once, and only to the tunnel
    /// it was taken on: a second release, or one whose tunnel is gone, does nothing.
    /// </remarks>
    /// <param name="localPort">Local port the lease was taken on, used only for logging.</param>
    /// <param name="leaseId">
    /// <see cref="TunnelInfo.LeaseId"/> of the snapshot the open or reuse returned. A
    /// non-positive value releases by port, as <see cref="ReleaseReference(int)"/> does.
    /// </param>
    /// <returns>True when this release closed the tunnel.</returns>
    public bool ReleaseReference(int localPort, long leaseId)
    {
        if (leaseId <= 0)
        {
            return ReleaseReference(localPort);
        }

        IDisposable? detached = null;
        bool shouldClose = false;
        int leasePort = 0;

        lock (_registryLock)
        {
            if (!_leasePorts.Remove(leaseId, out leasePort))
            {
                Core.Logging.FileLogger.Info(
                    $"[TunnelManager] Lease {leaseId} on port {localPort} was already given back or its tunnel has closed; nothing released.");
            }
            else
            {
                shouldClose = ReleaseCountUnderLock(leasePort, out detached);
            }
        }

        if (detached is not null)
        {
            DisposeAndNotifyClosed(leasePort, detached);
        }

        return shouldClose;
    }

    /// <summary>
    /// Returns how many references are held on the tunnel bound to <paramref name="localPort"/>,
    /// or zero when no tunnel is registered there.
    /// </summary>
    public int GetReferenceCount(int localPort)
    {
        lock (_registryLock)
        {
            return IsPortTracked(localPort) && _refCounts.TryGetValue(localPort, out int count)
                ? count
                : 0;
        }
    }

    private bool ReleaseCountUnderLock(int localPort, out IDisposable? detached)
    {
        if (_refCounts.TryGetValue(localPort, out int current) && current > 1)
        {
            _refCounts[localPort] = current - 1;
            detached = null;
            return false;
        }

        detached = DetachTunnelUnderLock(localPort);
        return true;
    }

    /// <summary>
    /// Opens a single-hop SSH port-forwarding tunnel through the specified gateway.
    /// Binds <paramref name="localPort"/> on localhost and forwards traffic to
    /// <paramref name="remoteHost"/>:<paramref name="remotePort"/> via the gateway.
    /// </summary>
    /// <param name="gatewayParams">SSH connection parameters for the gateway.</param>
    /// <param name="remoteHost">Target host on the remote network.</param>
    /// <param name="remotePort">Target port on the remote network.</param>
    /// <param name="localPort">Local port to bind for forwarding.</param>
    /// <param name="hostKeyStore">TOFU host key store for server verification.</param>
    /// <param name="verifier">Verifier used when a host key is unknown or changed.</param>
    /// <param name="cancellationToken">Cancellation support.</param>
    /// <returns>Result indicating success or structured failure.</returns>
    public async Task<TunnelResult> OpenTunnelAsync(
        SshConnectionParams gatewayParams,
        string remoteHost,
        int remotePort,
        int localPort,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken cancellationToken = default,
        int keepAliveIntervalSeconds = AppSettings.DefaultSshKeepAliveIntervalSeconds,
        int socksProxyPort = 0,
        int remoteBindPort = 0,
        int remoteLocalPort = 0,
        string? label = null,
        string? gatewayChainKey = null,
        string localBindHost = LoopbackBinding.DefaultHost,
        string? gatewayRoute = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(gatewayParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);
        localBindHost = LoopbackBinding.NormalizeHost(localBindHost);
        using var openCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetimeCts.Token);
        CancellationToken openToken = openCts.Token;

        bool isRemoteOnly = IsRemoteOnlyRequest(remoteHost, remotePort, socksProxyPort, remoteBindPort);
        if (!isRemoteOnly && localPort > 0 && IsPortTracked(localPort))
        {
            ReleaseLoopbackAliasReservationIfUnbound(localBindHost);
            return new TunnelResult(false, null, $"Local port {localPort} is already in use by an existing tunnel.", SshFailureCode.PortInUse)
            {
                MessageKey = TunnelMessageKeys.MessageKeyLocalPortInUse,
                MessageArguments = [localPort]
            };
        }

        if (isRemoteOnly && IsRemoteBindTrackedOnGateway(gatewayParams.Host, gatewayChainKey, remoteBindPort))
        {
            ReleaseLoopbackAliasReservationIfUnbound(localBindHost);
            return new TunnelResult(false, null, $"Remote port {remoteBindPort} is already forwarded on {gatewayParams.Host}.", SshFailureCode.PortInUse)
            {
                MessageKey = TunnelMessageKeys.MessageKeyLocalPortInUse,
                MessageArguments = [remoteBindPort]
            };
        }

        var context = new TunnelBuildContext();

        try
        {
            var pinnedVerifier = await _resolvePinnedVerifier(
                    gatewayParams,
                    gatewayParams.Host,
                    gatewayParams.Port,
                    hostKeyStore,
                    verifier,
                    openToken)
                .ConfigureAwait(false);

            context.FinalClient = _createSshClient(gatewayParams);
            context.FinalClient.KeepAliveInterval = TimeSpan.FromSeconds(keepAliveIntervalSeconds);

            context.FinalClient.ErrorOccurred += (_, args) =>
                Core.Logging.FileLogger.Error(
                    $"SSH tunnel error: {args.Exception.GetType().Name} HResult=0x{args.Exception.HResult:X8}");

            await SshConnectionFactory.ConnectWithTransportBoundAsync(
                    context.FinalClient,
                    gatewayParams,
                    ct => _connectSshClient(
                        context.FinalClient,
                        gatewayParams.Host,
                        gatewayParams.Port,
                        pinnedVerifier,
                        ct,
                        "Client disconnect on cancel suppressed"),
                    openToken)
                .ConfigureAwait(false);

            openToken.ThrowIfCancellationRequested();

            int boundLocalPort = WireFinalForwardedPorts(
                context,
                remoteHost,
                remotePort,
                localPort,
                socksProxyPort,
                remoteBindPort,
                remoteLocalPort,
                isChained: false,
                localBindHost);

            var info = BuildTunnelInfo(
                gatewayParams.Host,
                boundLocalPort,
                remoteHost,
                remotePort,
                socksProxyPort,
                remoteBindPort,
                remoteLocalPort,
                gatewayRoute,
                label,
                gatewayChainKey,
                localBindHost);

            int trackingKey = isRemoteOnly ? AllocateRemoteTrackingKey() : boundLocalPort;
            if (isRemoteOnly)
            {
                info = info with { TrackingKey = trackingKey };
            }

            var session = context.CreateSession(info);

            openToken.ThrowIfCancellationRequested();
            return RegisterTunnelSession(session, trackingKey, info);
        }
        catch (Exception ex)
        {
            ReleaseLoopbackAliasReservationIfUnbound(localBindHost);
            return ClassifyAndBuildFailureResult(ex, context.Cleanup, isChained: false, gatewayParams);
        }
    }

    /// <summary>
    /// Opens a multi-hop (chained) tunnel through a sequence of gateways.
    /// Each gateway in the chain forwards to the next, with the final gateway
    /// forwarding to <paramref name="remoteHost"/>:<paramref name="remotePort"/>.
    /// </summary>
    /// <param name="gatewayChain">Ordered list of gateways from root to target.</param>
    /// <param name="remoteHost">Final target host on the remote network.</param>
    /// <param name="remotePort">Final target port on the remote network.</param>
    /// <param name="localPort">Local port to bind for the outermost forwarding.</param>
    /// <param name="hostKeyStore">TOFU host key store for server verification.</param>
    /// <param name="verifier">Verifier used when a host key is unknown or changed.</param>
    /// <param name="cancellationToken">Cancellation support.</param>
    /// <returns>Result indicating success or structured failure.</returns>
    public async Task<TunnelResult> OpenChainedTunnelAsync(
        IReadOnlyList<SshConnectionParams> gatewayChain,
        string remoteHost,
        int remotePort,
        int localPort,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken cancellationToken = default,
        int socksProxyPort = 0,
        int remoteBindPort = 0,
        int remoteLocalPort = 0,
        string? label = null,
        string? gatewayChainKey = null,
        string localBindHost = LoopbackBinding.DefaultHost,
        string? gatewayRoute = null,
        int keepAliveIntervalSeconds = AppSettings.DefaultSshKeepAliveIntervalSeconds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(gatewayChain);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);
        localBindHost = LoopbackBinding.NormalizeHost(localBindHost);

        if (gatewayChain.Count == 0)
        {
            // Every other early return gives back the alias the caller reserved; this one kept it
            // out of the pool for the life of the process.
            ReleaseLoopbackAliasReservationIfUnbound(localBindHost);
            return new TunnelResult(false, null, "Gateway chain must contain at least one gateway.", SshFailureCode.Unknown)
            {
                MessageKey = TunnelMessageKeys.MessageKeyGatewayChainEmpty
            };
        }

        // Single gateway: delegate to simple tunnel
        if (gatewayChain.Count == 1)
        {
            return await OpenTunnelAsync(gatewayChain[0], remoteHost, remotePort, localPort, hostKeyStore, verifier,
                    cancellationToken,
                    keepAliveIntervalSeconds: keepAliveIntervalSeconds,
                    socksProxyPort: socksProxyPort, remoteBindPort: remoteBindPort, remoteLocalPort: remoteLocalPort,
                    label: label,
                    gatewayChainKey: gatewayChainKey,
                    localBindHost: localBindHost,
                    gatewayRoute: gatewayRoute)
                .ConfigureAwait(false);
        }

        using var openCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetimeCts.Token);
        CancellationToken openToken = openCts.Token;

        bool isRemoteOnly = IsRemoteOnlyRequest(remoteHost, remotePort, socksProxyPort, remoteBindPort);
        if (!isRemoteOnly && localPort > 0 && IsPortTracked(localPort))
        {
            ReleaseLoopbackAliasReservationIfUnbound(localBindHost);
            return new TunnelResult(false, null, $"Local port {localPort} is already in use by an existing tunnel.", SshFailureCode.PortInUse)
            {
                MessageKey = TunnelMessageKeys.MessageKeyLocalPortInUse,
                MessageArguments = [localPort]
            };
        }

        if (isRemoteOnly && IsRemoteBindTrackedOnGateway(gatewayChain[^1].Host, gatewayChainKey, remoteBindPort))
        {
            ReleaseLoopbackAliasReservationIfUnbound(localBindHost);
            return new TunnelResult(false, null, $"Remote port {remoteBindPort} is already forwarded on {gatewayChain[^1].Host}.", SshFailureCode.PortInUse)
            {
                MessageKey = TunnelMessageKeys.MessageKeyLocalPortInUse,
                MessageArguments = [remoteBindPort]
            };
        }

        var context = new TunnelBuildContext();

        // The hop being dialled when a failure ends the open, so a wrong passphrase on any hop is
        // named as one rather than classified without the key it was for.
        SshConnectionParams diallingHop = gatewayChain[0];

        try
        {
            // Build the chain: each hop connects to the next via a local port forward
            // Hop 0: connect to gateway[0] directly
            // Hop 1: forward through gateway[0] to gateway[1], connect to gateway[1] via local forward
            // ...
            // Final: forward through last intermediate to remoteHost:remotePort

            var rootPinnedVerifier = await _resolvePinnedVerifier(
                    gatewayChain[0],
                    gatewayChain[0].Host,
                    gatewayChain[0].Port,
                    hostKeyStore,
                    verifier,
                    openToken)
                .ConfigureAwait(false);

            // Connect to the first (root) gateway directly
            var rootClient = _createSshClient(gatewayChain[0]);
            context.IntermediateClients.Add(rootClient);
            rootClient.KeepAliveInterval = TimeSpan.FromSeconds(keepAliveIntervalSeconds);

            await SshConnectionFactory.ConnectWithTransportBoundAsync(
                    rootClient,
                    gatewayChain[0],
                    ct => _connectSshClient(
                        rootClient,
                        gatewayChain[0].Host,
                        gatewayChain[0].Port,
                        rootPinnedVerifier,
                        ct,
                        "Root client disconnect on cancel suppressed"),
                    openToken)
                .ConfigureAwait(false);

            SshClient currentClient = rootClient;

            // Set up intermediate hops
            for (int i = 1; i < gatewayChain.Count; i++)
            {
                openToken.ThrowIfCancellationRequested();

                var nextGateway = gatewayChain[i];
                // Forward through current client to the next gateway's SSH port.
                // Only the final forwarded port gets an Exception handler that
                // raises ForwardedPortFailed. A runtime failure in an
                // intermediate hop drops the downstream SSH client and surfaces
                // through the final port/client; per-hop mid-chain attribution
                // is intentionally out of scope.
                var intermediatePort = new ForwardedPortLocal(
                    LoopbackBinding.DefaultHost,
                    0,
                    ForwardTargetHost.Unbracket(nextGateway.Host),
                    (uint)nextGateway.Port);
                context.IntermediatePorts.Add(intermediatePort);
                int intermediateLocalPort = _startLocalForward(
                    currentClient,
                    intermediatePort,
                    0,
                    "OS-assigned intermediate chain port");

                // Connect to the next gateway through the forwarded port
                var hopParams = CreateLoopbackHopParams(nextGateway, intermediateLocalPort);
                diallingHop = nextGateway;

                var hopPinnedVerifier = await _resolvePinnedVerifier(
                        hopParams,
                        nextGateway.Host,
                        nextGateway.Port,
                        hostKeyStore,
                        verifier,
                        openToken)
                    .ConfigureAwait(false);

                var hopClient = _createSshClient(hopParams);

                if (i < gatewayChain.Count - 1)
                {
                    context.IntermediateClients.Add(hopClient);
                    currentClient = hopClient;
                }
                else
                {
                    // This is the final gateway
                    context.FinalClient = hopClient;
                }

                hopClient.KeepAliveInterval = TimeSpan.FromSeconds(keepAliveIntervalSeconds);
                await SshConnectionFactory.ConnectWithTransportBoundAsync(
                        hopClient,
                        hopParams,
                        ct => _connectSshClient(
                            hopClient,
                            nextGateway.Host,
                            nextGateway.Port,
                            hopPinnedVerifier,
                            ct,
                            "Hop client disconnect on cancel suppressed"),
                        openToken)
                    .ConfigureAwait(false);
            }

            openToken.ThrowIfCancellationRequested();

            int boundLocalPort = WireFinalForwardedPorts(
                context,
                remoteHost,
                remotePort,
                localPort,
                socksProxyPort,
                remoteBindPort,
                remoteLocalPort,
                isChained: true,
                localBindHost);

            var tunnelInfo = BuildTunnelInfo(
                gatewayChain[^1].Host,
                boundLocalPort,
                remoteHost,
                remotePort,
                socksProxyPort,
                remoteBindPort,
                remoteLocalPort,
                gatewayRoute,
                label,
                gatewayChainKey,
                localBindHost);

            int trackingKey = isRemoteOnly ? AllocateRemoteTrackingKey() : boundLocalPort;
            if (isRemoteOnly)
            {
                tunnelInfo = tunnelInfo with { TrackingKey = trackingKey };
            }

            openToken.ThrowIfCancellationRequested();
            return RegisterTunnelSession(context.CreateSession(tunnelInfo), trackingKey, tunnelInfo);
        }
        catch (Exception ex)
        {
            ReleaseLoopbackAliasReservationIfUnbound(localBindHost);
            return ClassifyAndBuildFailureResult(ex, context.Cleanup, isChained: true, diallingHop);
        }
    }

    /// <summary>
    /// Closes and removes the tunnel bound to the specified local port.
    /// If the tunnel has a ref count greater than zero, the tunnel is kept alive.
    /// Use <see cref="ReleaseReference"/> for ref-counted teardown.
    /// </summary>
    /// <param name="localPort">Local port of the tunnel to close.</param>
    public void CloseTunnel(int localPort)
    {
        IDisposable? detached = null;

        lock (_registryLock)
        {
            if (_refCounts.TryGetValue(localPort, out var count) && count > 0)
            {
                return;
            }

            detached = DetachTunnelUnderLock(localPort);
        }

        if (detached is not null)
        {
            DisposeAndNotifyClosed(localPort, detached);
        }
    }

    /// <summary>
    /// Forcefully closes a tunnel regardless of reference count.
    /// Use when the user explicitly requests closure from the UI.
    /// </summary>
    public void ForceCloseTunnel(int localPort)
    {
        IDisposable? detached;

        lock (_registryLock)
        {
            detached = DetachTunnelUnderLock(localPort);
        }

        if (detached is not null)
        {
            DisposeAndNotifyClosed(localPort, detached);
        }
    }

    /// <summary>Closes all active tunnels (force, ignores ref counts).</summary>
    public void CloseAllTunnels()
    {
        foreach (var localPort in _activeTunnels.Keys.Concat(_externalTunnels.Keys).Distinct().ToList())
        {
            ForceCloseTunnel(localPort);
        }
    }

    /// <summary>Returns true if a tunnel is active on the specified local port.</summary>
    public bool HasTunnel(int localPort) => IsPortTracked(localPort);

    /// <summary>Returns tunnel info for the specified local port, or null if not found.</summary>
    public TunnelInfo? GetTunnel(int localPort)
    {
        if (_activeTunnels.TryGetValue(localPort, out var session))
        {
            bool isAlive = IsSessionAlive(session);
            return session.Info with
            {
                IsAlive = isAlive,
                State = isAlive ? TunnelLifecycleState.Active : TunnelLifecycleState.Degraded,
                TotalConnections = session.TotalConnections,
                LastActivityUtc = session.LastActivityUtc
            };
        }

        if (_externalTunnels.TryGetValue(localPort, out var externalSession))
        {
            bool isAlive = externalSession.IsAlive;
            return externalSession.Info with
            {
                IsAlive = isAlive,
                State = isAlive ? TunnelLifecycleState.Active : TunnelLifecycleState.Degraded
            };
        }

        return null;
    }

    /// <summary>Returns snapshots of all active tunnels.</summary>
    public IReadOnlyList<TunnelInfo> GetActiveTunnels()
    {
        return _activeTunnels.Values
            .Select(s =>
            {
                bool isAlive = IsSessionAlive(s);
                return s.Info with
                {
                    IsAlive = isAlive,
                    State = isAlive ? TunnelLifecycleState.Active : TunnelLifecycleState.Degraded,
                    TotalConnections = s.TotalConnections,
                    LastActivityUtc = s.LastActivityUtc
                };
            })
            .Concat(_externalTunnels.Values.Select(
                s =>
                {
                    bool isAlive = s.IsAlive;
                    return s.Info with
                    {
                        IsAlive = isAlive,
                        State = isAlive ? TunnelLifecycleState.Active : TunnelLifecycleState.Degraded
                    };
                }))
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// Reads a registered session's liveness outside the registry lock.
    /// </summary>
    /// <remarks>
    /// The snapshot these readers take is not held under the lock, so a
    /// concurrent release can dispose the session's client between the
    /// snapshot and this read. SSH.NET reports <c>IsConnected</c> on a disposed
    /// client by throwing, and the readers run on the UI thread; a client that
    /// is gone is simply not alive, the same answer
    /// <see cref="ExternalTunnelSession.IsAlive"/> gives.
    /// </remarks>
    private static bool IsSessionAlive(TunnelSession session)
    {
        try
        {
            return session.Client.IsConnected;
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"[TunnelManager] Tunnel liveness read failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            return false;
        }
    }

    /// <summary>
    /// Finds an alive tunnel with the requested reuse identity and atomically
    /// acquires one reference to the exact registered tunnel object.
    /// </summary>
    /// <param name="gatewayChainKey">Stable identity of the gateway chain.</param>
    /// <param name="remoteHost">Remote host reached through the tunnel.</param>
    /// <param name="remotePort">Remote port reached through the tunnel.</param>
    /// <param name="socksProxyPort">SOCKS proxy port, or <c>0</c> when disabled.</param>
    /// <param name="remoteBindPort">Remote reverse-forward bind port, or <c>0</c> when disabled.</param>
    /// <param name="remoteLocalPort">
    /// Requested local destination of the reverse forward. A non-positive value
    /// means <paramref name="remoteBindPort"/> when reverse forwarding is enabled,
    /// and is ignored when reverse forwarding is disabled.
    /// </param>
    /// <returns>
    /// A snapshot of the exact tunnel whose reference was acquired, or <c>null</c>
    /// when no alive matching tunnel remained registered throughout acquisition.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="gatewayChainKey"/> or <paramref name="remoteHost"/> is <c>null</c>.
    /// </exception>
    /// <remarks>
    /// Liveness callbacks execute outside the registry lock. The method then
    /// re-enters the lock and verifies object identity before incrementing the
    /// reference count, preventing close/rebind ABA races.
    /// </remarks>
    public TunnelInfo? AcquireReusableTunnel(
        string gatewayChainKey,
        string remoteHost,
        int remotePort,
        int socksProxyPort,
        int remoteBindPort,
        int remoteLocalPort,
        bool preferDistinctLoopback = false)
    {
        ArgumentNullException.ThrowIfNull(gatewayChainKey);
        ArgumentNullException.ThrowIfNull(remoteHost);

        int effectiveRemoteLocalPort = ResolveEffectiveRemoteLocalPort(
            remoteBindPort,
            remoteLocalPort);
        List<ReusableTunnelCandidate> candidates = [];

        lock (_registryLock)
        {
            foreach (TunnelSession session in _activeTunnels.Values)
            {
                if (MatchesReuseIdentity(
                        session.Info,
                        gatewayChainKey,
                        remoteHost,
                        remotePort,
                        socksProxyPort,
                        remoteBindPort,
                        effectiveRemoteLocalPort)
                    && SatisfiesLoopbackPreference(session.Info, preferDistinctLoopback))
                {
                    candidates.Add(new ReusableTunnelCandidate(
                        session.Info,
                        session,
                        () => session.Client.IsConnected,
                        IsExternal: false));
                }
            }

            foreach (ExternalTunnelSession session in _externalTunnels.Values)
            {
                if (MatchesReuseIdentity(
                        session.Info,
                        gatewayChainKey,
                        remoteHost,
                        remotePort,
                        socksProxyPort,
                        remoteBindPort,
                        effectiveRemoteLocalPort)
                    && SatisfiesLoopbackPreference(session.Info, preferDistinctLoopback))
                {
                    candidates.Add(new ReusableTunnelCandidate(
                        session.Info,
                        session,
                        () => session.IsAlive,
                        IsExternal: true));
                }
            }
        }

        foreach (ReusableTunnelCandidate candidate in candidates)
        {
            if (!IsAliveOutsideRegistryLock(candidate))
            {
                continue;
            }

            lock (_registryLock)
            {
                int candidateKey = candidate.Info.EffectiveTrackingKey;
                bool isSameRegistration = candidate.IsExternal
                    ? _externalTunnels.TryGetValue(candidateKey, out ExternalTunnelSession? currentExternal)
                        && ReferenceEquals(currentExternal, candidate.RegistryEntry)
                    : _activeTunnels.TryGetValue(candidateKey, out TunnelSession? currentActive)
                        && ReferenceEquals(currentActive, candidate.RegistryEntry);
                if (!isSameRegistration)
                {
                    continue;
                }

                long leaseId = AddReferenceUnderLock(candidateKey);
                return candidate.Info with { IsAlive = true, LeaseId = leaseId };
            }
        }

        return null;
    }

    /// <summary>
    /// Registers an externally managed tunnel, such as a plink.exe process,
    /// so it participates in normal tunnel listing and cleanup.
    /// </summary>
    public bool TryRegisterExternalTunnel(
        TunnelInfo info,
        IDisposable tunnelHandle,
        Func<bool> isAlive) =>
        TryRegisterExternalTunnel(info, tunnelHandle, isAlive, out _);

    /// <summary>
    /// Registers an externally managed tunnel and hands back the lease of the one reference the
    /// registration takes, for <see cref="ReleaseReference(int, long)"/>.
    /// </summary>
    public bool TryRegisterExternalTunnel(
        TunnelInfo info,
        IDisposable tunnelHandle,
        Func<bool> isAlive,
        out long leaseId)
    {
        leaseId = 0;
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(tunnelHandle);
        ArgumentNullException.ThrowIfNull(isAlive);
        info = info with { LocalBindHost = LoopbackBinding.NormalizeHost(info.LocalBindHost) };

        return TryRegisterExternalTunnelCore(info, tunnelHandle, isAlive, out leaseId);
    }

    internal bool TryRegisterExternalTunnelCore(
        TunnelInfo info,
        IDisposable tunnelHandle,
        Func<bool> isAlive) =>
        TryRegisterExternalTunnelCore(info, tunnelHandle, isAlive, out _);

    internal bool TryRegisterExternalTunnelCore(
        TunnelInfo info,
        IDisposable tunnelHandle,
        Func<bool> isAlive,
        out long leaseId)
    {
        leaseId = 0;
        var session = new ExternalTunnelSession(info, tunnelHandle, isAlive);
        bool registered = false;

        lock (_registryLock)
        {
            if (!_disposed
                && !IsPortTracked(info.LocalPort)
                && _externalTunnels.TryAdd(info.LocalPort, session))
            {
                leaseId = AddReferenceUnderLock(info.LocalPort);
                registered = true;
            }
            else
            {
                ReleaseLoopbackAliasReservationIfUnboundUnderLock(info.LocalBindHost);
            }
        }

        if (!registered)
        {
            session.Dispose();
            return false;
        }

        RaiseTunnelOpened(info);
        return true;
    }

    /// <summary>
    /// Reserves a distinct 127.0.0.x loopback alias for a future local forward.
    /// The reservation is released when the registered tunnel is torn down, or
    /// by calling <see cref="ReleaseLoopbackAliasReservation"/> after a failed open.
    /// </summary>
    public string AllocateLoopbackAlias()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_registryLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            for (int octet = LoopbackBinding.FirstAliasOctet; octet <= LoopbackBinding.LastAliasOctet; octet++)
            {
                string candidate = LoopbackBinding.FormatAlias(octet);
                if (IsLoopbackAliasInUseUnderLock(candidate))
                {
                    continue;
                }

                _reservedLoopbackAliases.Add(candidate);
                return candidate;
            }
        }

        throw new InvalidOperationException("No loopback alias is available for tunnel binding.");
    }

    /// <summary>
    /// Releases a previously reserved loopback alias when no tunnel was registered.
    /// </summary>
    public void ReleaseLoopbackAliasReservation(string localBindHost)
    {
        localBindHost = LoopbackBinding.NormalizeHost(localBindHost);
        if (LoopbackBinding.IsDefaultHost(localBindHost))
        {
            return;
        }

        lock (_registryLock)
        {
            _reservedLoopbackAliases.Remove(localBindHost);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _livenessTimer?.Dispose();

        try
        {
            _lifetimeCts.Cancel();
        }
        catch (AggregateException ex)
        {
            Core.Logging.FileLogger.Debug($"TunnelManager lifetime cancellation callback failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }

        List<(int LocalPort, IDisposable Session)> sessions;
        lock (_registryLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            sessions = _activeTunnels
                .Select(pair => (pair.Key, (IDisposable)pair.Value))
                .Concat(_externalTunnels.Select(pair => (pair.Key, (IDisposable)pair.Value)))
                .ToList();

            _activeTunnels.Clear();
            _externalTunnels.Clear();
            _refCounts.Clear();
            _leasePorts.Clear();
            _reservedLoopbackAliases.Clear();
        }

        foreach (var (localPort, session) in sessions)
        {
            DisposeAndNotifyClosed(localPort, session);
        }
    }

    private bool IsPortTracked(int localPort)
    {
        return _activeTunnels.ContainsKey(localPort) || _externalTunnels.ContainsKey(localPort);
    }

    private static bool IsRemoteOnlyRequest(
        string remoteHost,
        int remotePort,
        int socksProxyPort,
        int remoteBindPort)
    {
        return string.IsNullOrWhiteSpace(remoteHost)
            && remotePort <= 0
            && socksProxyPort <= 0
            && remoteBindPort > 0;
    }

    private int AllocateRemoteTrackingKey() => Interlocked.Decrement(ref _nextRemoteTrackingKey);

    private bool IsRemoteBindTrackedOnGateway(string gatewayHost, string? gatewayChainKey, int remoteBindPort)
    {
        if (remoteBindPort <= 0)
        {
            return false;
        }

        foreach (TunnelSession session in _activeTunnels.Values)
        {
            if (session.Info.RemoteBindPort == remoteBindPort
                && string.Equals(session.Info.ServerName, gatewayHost, StringComparison.OrdinalIgnoreCase)
                && string.Equals(session.Info.GatewayChainKey, gatewayChainKey ?? string.Empty, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesReuseIdentity(
        TunnelInfo tunnel,
        string gatewayChainKey,
        string remoteHost,
        int remotePort,
        int socksProxyPort,
        int remoteBindPort,
        int effectiveRemoteLocalPort)
    {
        return string.Equals(tunnel.GatewayChainKey, gatewayChainKey, StringComparison.Ordinal)
            && string.Equals(tunnel.RemoteHost, remoteHost, StringComparison.Ordinal)
            && tunnel.RemotePort == remotePort
            && tunnel.SocksProxyPort == socksProxyPort
            && tunnel.RemoteBindPort == remoteBindPort
            && tunnel.EffectiveRemoteLocalPort == effectiveRemoteLocalPort;
    }

    /// <summary>
    /// A caller that asked for a distinct loopback alias (an external launch whose
    /// credential entry is keyed on the tunnel host) must not be handed a tunnel bound
    /// on the default loopback address: two such launches would collide on the same
    /// entry. Without the preference every bind host is acceptable.
    /// </summary>
    private static bool SatisfiesLoopbackPreference(TunnelInfo tunnel, bool preferDistinctLoopback)
    {
        return !preferDistinctLoopback
            || !string.Equals(
                LoopbackBinding.NormalizeHost(tunnel.LocalBindHost),
                LoopbackBinding.DefaultHost,
                StringComparison.Ordinal);
    }

    private static bool IsAliveOutsideRegistryLock(ReusableTunnelCandidate candidate)
    {
        try
        {
            return candidate.IsAlive();
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"[TunnelManager] Reusable tunnel liveness probe failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            return false;
        }
    }

    private readonly record struct ReusableTunnelCandidate(
        TunnelInfo Info,
        object RegistryEntry,
        Func<bool> IsAlive,
        bool IsExternal);

    private long AddReferenceUnderLock(int localPort)
    {
        _refCounts.AddOrUpdate(localPort, 1, (_, current) => current + 1);
        long leaseId = ++_lastLeaseId;
        _leasePorts[leaseId] = localPort;
        return leaseId;
    }

    private IDisposable? DetachTunnelUnderLock(int localPort)
    {
        _refCounts.TryRemove(localPort, out _);
        foreach (long leaseId in _leasePorts.Where(pair => pair.Value == localPort).Select(pair => pair.Key).ToList())
        {
            _leasePorts.Remove(leaseId);
        }

        if (_activeTunnels.TryRemove(localPort, out var session))
        {
            ReleaseLoopbackAliasReservationUnderLock(session.Info.LocalBindHost);
            return session;
        }

        if (_externalTunnels.TryRemove(localPort, out var externalSession))
        {
            ReleaseLoopbackAliasReservationUnderLock(externalSession.Info.LocalBindHost);
            return externalSession;
        }

        return null;
    }

    private bool IsLoopbackAliasInUseUnderLock(string localBindHost)
    {
        if (_reservedLoopbackAliases.Contains(localBindHost))
        {
            return true;
        }

        return IsLoopbackAliasBoundByTunnelUnderLock(localBindHost);
    }

    private bool IsLoopbackAliasBoundByTunnelUnderLock(string localBindHost)
        => _activeTunnels.Values.Any(session =>
               string.Equals(session.Info.LocalBindHost, localBindHost, StringComparison.Ordinal))
           || _externalTunnels.Values.Any(session =>
               string.Equals(session.Info.LocalBindHost, localBindHost, StringComparison.Ordinal));

    private void ReleaseLoopbackAliasReservationIfUnbound(string localBindHost)
    {
        localBindHost = LoopbackBinding.NormalizeHost(localBindHost);
        if (LoopbackBinding.IsDefaultHost(localBindHost))
        {
            return;
        }

        lock (_registryLock)
        {
            ReleaseLoopbackAliasReservationIfUnboundUnderLock(localBindHost);
        }
    }

    private void ReleaseLoopbackAliasReservationIfUnboundUnderLock(string localBindHost)
    {
        if (IsLoopbackAliasBoundByTunnelUnderLock(localBindHost))
        {
            return;
        }

        _reservedLoopbackAliases.Remove(localBindHost);
    }

    private void ReleaseLoopbackAliasReservationUnderLock(string localBindHost)
    {
        localBindHost = LoopbackBinding.NormalizeHost(localBindHost);
        if (!LoopbackBinding.IsDefaultHost(localBindHost))
        {
            _reservedLoopbackAliases.Remove(localBindHost);
        }
    }

    private void DisposeAndNotifyClosed(int trackingKey, IDisposable session)
    {
        int reportedPort = session is TunnelSession tunnelSession && tunnelSession.Info.IsRemoteOnly
            ? tunnelSession.Info.RemoteBindPort
            : trackingKey;
        string? error = null;
        try
        {
            session.Dispose();
        }
        catch (Exception ex)
        {
            // The exception text can carry a host, a path or library English: it is neither logged
            // nor relayed. The event names the exception type only, and the UI shows a fixed sentence.
            Core.Logging.FileLogger.Warn($"TunnelManager tunnel close failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            error = ex.GetType().Name;
        }

        RaiseTunnelClosed(reportedPort, error);
    }

    internal (int Active, int External, int References, int Reservations) GetRegistryCounts()
    {
        lock (_registryLock)
        {
            return (
                _activeTunnels.Count,
                _externalTunnels.Count,
                _refCounts.Count,
                _reservedLoopbackAliases.Count);
        }
    }

    /// <summary>
    /// Allocates an available local port for tunnel forwarding.
    /// If the requested port is available and not tracked, returns it.
    /// Otherwise, finds a free ephemeral port via the OS.
    /// </summary>
    /// <param name="preferredPort">Preferred port from the server profile.</param>
    /// <returns>An available local port number.</returns>
    public int AllocatePort(int preferredPort = 0)
    {
        if (preferredPort > 0)
        {
            if (IsPortTracked(preferredPort))
            {
                Heimdall.Core.Logging.FileLogger.Info(
                    $"TunnelManager: preferred local port {preferredPort} is already tracked by another tunnel; using ephemeral.");
            }
            else
            {
                try
                {
                    using var listener = new TcpListener(System.Net.IPAddress.Loopback, preferredPort);
                    listener.Start();
                    listener.Stop();
                    return preferredPort;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
                {
                    Heimdall.Core.Logging.FileLogger.Info(
                        $"TunnelManager: preferred local port {preferredPort} is held by another process; using ephemeral.");
                }
                catch (SocketException ex)
                {
                    Heimdall.Core.Logging.FileLogger.Warn(
                        $"TunnelManager: preferred local port bind failed ({ex.SocketErrorCode} HResult=0x{ex.HResult:X8}); using ephemeral.");
                }
            }
        }

        return GetEphemeralPort();
    }

    /// <summary>Finds an available ephemeral port by briefly binding to port 0.</summary>
    private static int GetEphemeralPort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private void RaiseTunnelOpened(TunnelInfo info)
    {
        try
        {
            TunnelOpened?.Invoke(info);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Debug($"TunnelManager.TunnelOpened subscriber failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// Closes every registered tunnel whose connection has gone, and returns how many it closed.
    /// </summary>
    /// <remarks>
    /// A tunnel used to be checked only when someone asked to reuse it. One whose gateway
    /// dropped stayed registered for good: it kept its port and loopback alias, the Tunnels pane
    /// and the tab badges kept calling it healthy, and the next connection to the same target
    /// skipped it and dialled a duplicate. Runs on a timer and whenever a tunnel's SSH client
    /// reports an error. Liveness is read outside the registry lock, and a tunnel is only
    /// detached if it is still the registration that was read, so a tunnel reopened on the same
    /// port in between is left alone.
    /// </remarks>
    internal int SweepDeadTunnels()
    {
        if (_disposed)
        {
            return 0;
        }

        List<(int LocalPort, object Entry, Func<bool> IsAlive)> candidates;
        lock (_registryLock)
        {
            candidates = _activeTunnels
                .Select(pair => (pair.Key, (object)pair.Value, (Func<bool>)(() => AreAllClientsConnected(pair.Value))))
                .Concat(_externalTunnels.Select(pair =>
                    (pair.Key, (object)pair.Value, (Func<bool>)(() => pair.Value.IsAlive))))
                .ToList();
        }

        int closed = 0;
        foreach ((int localPort, object entry, Func<bool> isAlive) in candidates)
        {
            bool alive;
            try
            {
                alive = isAlive();
            }
            catch (Exception ex)
            {
                Core.Logging.FileLogger.Warn(
                    $"[TunnelManager] Liveness check failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
                alive = false;
            }

            if (alive)
            {
                continue;
            }

            IDisposable? detached = null;
            lock (_registryLock)
            {
                bool stillRegistered =
                    (_activeTunnels.TryGetValue(localPort, out TunnelSession? active) && ReferenceEquals(active, entry))
                    || (_externalTunnels.TryGetValue(localPort, out ExternalTunnelSession? external) && ReferenceEquals(external, entry));
                if (stillRegistered)
                {
                    detached = DetachTunnelUnderLock(localPort);
                }
            }

            if (detached is null)
            {
                continue;
            }

            int reportedPort = detached is TunnelSession lostTunnel && lostTunnel.Info.IsRemoteOnly
                ? lostTunnel.Info.RemoteBindPort
                : localPort;
            Core.Logging.FileLogger.Warn(
                "[TunnelManager] A tunnel lost its connection and was closed.");

            // Before the port is closed, so the sessions on it find the reason when they drop.
            RecordLostForward(localPort, detached);
            DisposeAndNotifyClosed(localPort, detached);
            RaiseTunnelLost(reportedPort);
            RaiseTunnelLossNoticed(new TunnelLossNotice(localPort, reportedPort));
            closed++;
        }

        return closed;
    }

    // Only SSH.NET reports a failed forwarded port by itself, so a lost local forward is
    // reported here for every backend.
    private void RecordLostForward(int localPort, IDisposable detached)
    {
        TunnelInfo? info = detached switch
        {
            TunnelSession session => session.Info,
            ExternalTunnelSession external => external.Info,
            _ => null,
        };

        if (info is null || string.IsNullOrWhiteSpace(info.RemoteHost) || info.RemotePort <= 0)
        {
            return;
        }

        RaiseForwardedPortFailed(new TunnelForwardedPortFailure(
            localPort,
            info.RemoteHost,
            info.RemotePort,
            DateTimeOffset.UtcNow)
        {
            TunnelLost = true,
        });
    }

    // Every client a chained tunnel runs through has to be up: a dead hop leaves the final
    // client talking to a local forward that no longer goes anywhere.
    private static bool AreAllClientsConnected(TunnelSession session)
    {
        return IsSessionAlive(session)
            && session.IntermediateClients.All(client => client.IsConnected);
    }

    // An SSH client reports the connection it lost on its own message loop thread. Disposing the
    // client from there is not safe, so the sweep runs on the thread pool, once however many
    // clients of the chain report at the same time.
    private void OnTunnelClientError(object? sender, ExceptionEventArgs args)
    {
        Core.Logging.FileLogger.Warn(
            $"[TunnelManager] SSH tunnel client error: {args.Exception.GetType().Name} HResult=0x{args.Exception.HResult:X8}");
        if (_disposed || Interlocked.Exchange(ref _livenessSweepQueued, 1) != 0)
        {
            return;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            Volatile.Write(ref _livenessSweepQueued, 0);
            SweepDeadTunnels();
        });
    }

    private void RaiseTunnelLost(int localPort)
    {
        try
        {
            TunnelLost?.Invoke(localPort);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Debug($"TunnelManager.TunnelLost subscriber failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    private void RaiseTunnelLossNoticed(TunnelLossNotice notice)
    {
        try
        {
            TunnelLossNoticed?.Invoke(notice);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Debug($"TunnelManager.TunnelLossNoticed subscriber failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    private void RaiseTunnelClosed(int localPort, string? error)
    {
        try
        {
            TunnelClosed?.Invoke(localPort, error);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Debug($"TunnelManager.TunnelClosed subscriber failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    internal void RaiseForwardedPortFailed(TunnelForwardedPortFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        try
        {
            ForwardedPortFailed?.Invoke(failure);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Debug($"TunnelManager.ForwardedPortFailed subscriber failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

}
