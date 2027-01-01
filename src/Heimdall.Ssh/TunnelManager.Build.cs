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

using System.Net.Sockets;
using Heimdall.Core.Ssh;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.Ssh;

public sealed partial class TunnelManager
{
    private const int DefaultMaxStartAttempts = 3;
    private const int DefaultRetryDelayMs = 50;

    private static async Task<PinnedFingerprintVerifier> ResolvePinnedVerifierAsync(
        SshConnectionParams connectionParams,
        string verificationHost,
        int verificationPort,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        return await SshConnectionFactory.ResolveHostKeyAsync(
                connectionParams,
                verificationHost,
                verificationPort,
                hostKeyStore,
                verifier,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task ConnectSshClientWithCancellationAsync(
        SshClient client,
        string verificationHost,
        int verificationPort,
        PinnedFingerprintVerifier pinnedVerifier,
        CancellationToken cancellationToken,
        string cancelLogMessage)
    {
        SshConnectionFactory.AttachPinnedHostKeyVerification(
            client,
            verificationHost,
            verificationPort,
            pinnedVerifier);

        try
        {
            await SshConnectionFactory.ConnectWithCancellationAsync(client, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            Core.Logging.FileLogger.Debug($"{cancelLogMessage}: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            throw;
        }
    }

    private int WireFinalForwardedPorts(
        TunnelBuildContext context,
        string remoteHost,
        int remotePort,
        int localPort,
        int socksProxyPort,
        int remoteBindPort,
        int remoteLocalPort,
        bool isChained,
        string localBindHost)
    {
        var finalClient = context.FinalClient
            ?? throw new InvalidOperationException("Final SSH client must be connected before wiring forwarded ports.");

        localBindHost = LoopbackBinding.NormalizeHost(localBindHost);
        bool hasLocalForward = !string.IsNullOrWhiteSpace(remoteHost) && remotePort > 0;
        int boundLocalPort;

        if (hasLocalForward)
        {
            context.FinalPort = new ForwardedPortLocal(
                localBindHost,
                (uint)localPort,
                ForwardTargetHost.Unbracket(remoteHost),
                (uint)remotePort);
            context.FinalPort.Exception += (_, args) =>
            {
                int reportedLocalPort = ResolveStartedLocalPortOrDefault(context.FinalPort, localPort);
                Core.Logging.FileLogger.Error(
                    $"SSH forwarded port exception: {args.Exception.GetType().Name} HResult=0x{args.Exception.HResult:X8}");
                RaiseForwardedPortFailed(new TunnelForwardedPortFailure(
                    reportedLocalPort,
                    remoteHost,
                    remotePort,
                    DateTimeOffset.UtcNow));
            };

            boundLocalPort = _startLocalForward(
                finalClient,
                context.FinalPort,
                localPort,
                DescribeLocalPort(localPort));
        }
        else if (socksProxyPort > 0 || remoteBindPort > 0)
        {
            boundLocalPort = socksProxyPort > 0
                ? socksProxyPort
                : (remoteLocalPort > 0 ? remoteLocalPort : (localPort > 0 ? localPort : remoteBindPort));
        }
        else
        {
            throw new ArgumentException("Either a local forward target, a SOCKS5 port, or a remote bind port is required.");
        }

        var logSuffix = isChained ? " (chained tunnel)" : string.Empty;
        if (socksProxyPort > 0)
        {
            context.DynamicPort = new ForwardedPortDynamic(localBindHost, (uint)socksProxyPort);

            // Only the main forward reported its failures; a SOCKS or reverse forward that failed
            // at run time did so without a trace.
            context.DynamicPort.Exception += (_, args) => Core.Logging.FileLogger.Error(
                $"SOCKS5 proxy{logSuffix} exception: {args.Exception.GetType().Name} HResult=0x{args.Exception.HResult:X8}");
            finalClient.AddForwardedPort(context.DynamicPort);
            StartForwardedPortWithRetry(context.DynamicPort, "SOCKS5 proxy");
            Core.Logging.FileLogger.Info(
                $"SOCKS5 proxy started on {localBindHost}:{socksProxyPort}{logSuffix}");
        }

        if (remoteBindPort > 0)
        {
            int localFwd = remoteLocalPort > 0 ? remoteLocalPort : remoteBindPort;
            context.RemotePortForward = new ForwardedPortRemote(
                LoopbackBinding.DefaultHost, (uint)remoteBindPort,
                LoopbackBinding.DefaultHost, (uint)localFwd);
            context.RemotePortForward.Exception += (_, args) => Core.Logging.FileLogger.Error(
                $"Remote forward{logSuffix} exception: {args.Exception.GetType().Name} HResult=0x{args.Exception.HResult:X8}");
            finalClient.AddForwardedPort(context.RemotePortForward);
            context.RemotePortForward.Start();
            Core.Logging.FileLogger.Info(
                $"Remote forward started{logSuffix}");
        }

        return boundLocalPort;
    }

    private static int StartLocalForwardOnClient(
        SshClient client,
        ForwardedPortLocal port,
        int requestedLocalPort,
        string logContext)
    {
        client.AddForwardedPort(port);
        StartForwardedPortWithRetry(port, logContext);
        return ResolveStartedLocalPort(port, requestedLocalPort);
    }

    private static string DescribeLocalPort(int localPort)
        => localPort > 0 ? $"local port {localPort}" : "OS-assigned local port";

    private static int ResolveStartedLocalPort(ForwardedPortLocal port, int requestedLocalPort)
    {
        uint boundPort = port.BoundPort;
        if (boundPort > 0)
        {
            return checked((int)boundPort);
        }

        if (requestedLocalPort > 0)
        {
            return requestedLocalPort;
        }

        throw new InvalidOperationException("SSH.NET did not report a bound local port after starting the forward.");
    }

    private static int ResolveStartedLocalPortOrDefault(ForwardedPortLocal port, int requestedLocalPort)
    {
        try
        {
            return ResolveStartedLocalPort(port, requestedLocalPort);
        }
        catch (InvalidOperationException)
        {
            return requestedLocalPort;
        }
    }

    /// <summary>
    /// Builds the record for one tunnel, including the gateway route it was dialled through.
    /// </summary>
    /// <remarks>
    /// <para>Public because it is the ONLY place a tunnel record is built. It was internal while
    /// a second, hand-written construction existed for the Plink fallback in the application
    /// layer, and that duplicate was outside every test covering this one - so a route added here
    /// was simply absent there, and the absence was invisible.</para>
    /// <para><b><paramref name="gatewayRoute"/> is required, and sits before the optional tail so
    /// that it can be.</b> It arrived as an optional trailing argument, and an optional argument
    /// that is forgotten is a tunnel with no route and no diagnostic - the exact shape that
    /// shipped. Passing null is still allowed and still means "no chain to name"; what is no
    /// longer allowed is not saying.</para>
    /// </remarks>
    public static TunnelInfo BuildTunnelInfo(
        string gatewayHost,
        int localPort,
        string remoteHost,
        int remotePort,
        int socksProxyPort,
        int remoteBindPort,
        int remoteLocalPort,
        string? gatewayRoute,
        string? label = null,
        string? gatewayChainKey = null,
        string localBindHost = LoopbackBinding.DefaultHost)
    {
        return new TunnelInfo(
            gatewayHost,
            localPort,
            remoteHost,
            remotePort,
            DateTime.UtcNow,
            IsAlive: true)
        {
            SocksProxyPort = socksProxyPort,
            RemoteBindPort = remoteBindPort,
            EffectiveRemoteLocalPort = ResolveEffectiveRemoteLocalPort(
                remoteBindPort,
                remoteLocalPort),
            LocalBindHost = LoopbackBinding.NormalizeForwardBindHost(localBindHost),
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
            GatewayChainKey = gatewayChainKey ?? string.Empty,

            // Set here rather than assigned once the tunnel is up, because there is no single
            // "once it is up": the establishment delay runs after registration, and the Plink
            // fallback returns from a branch of its own. Both left a registered, reusable tunnel
            // carrying no route.
            GatewayRoute = string.IsNullOrWhiteSpace(gatewayRoute) ? null : gatewayRoute
        };
    }

    private static int ResolveEffectiveRemoteLocalPort(int remoteBindPort, int remoteLocalPort)
    {
        if (remoteBindPort <= 0)
        {
            return 0;
        }

        return remoteLocalPort > 0 ? remoteLocalPort : remoteBindPort;
    }

    internal TunnelResult RegisterTunnelSession(
        TunnelSession session,
        int localPort,
        TunnelInfo info)
    {
        bool registered = false;
        bool rejectedBecauseDisposed = false;
        long leaseId = 0;

        lock (_registryLock)
        {
            if (_disposed)
            {
                rejectedBecauseDisposed = true;
                ReleaseLoopbackAliasReservationIfUnboundUnderLock(info.LocalBindHost);
            }
            else if (!IsPortTracked(localPort)
                && (!info.IsRemoteOnly || !IsRemoteBindTrackedOnGateway(info.ServerName, info.GatewayChainKey, info.RemoteBindPort))
                && _activeTunnels.TryAdd(localPort, session))
            {
                leaseId = AddReferenceUnderLock(localPort);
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
            if (rejectedBecauseDisposed)
            {
                return new TunnelResult(
                    false,
                    null,
                    "Tunnel manager was disposed before registration.",
                    SshFailureCode.Cancelled)
                {
                    MessageKey = TunnelMessageKeys.MessageKeyManagerDisposed
                };
            }

            return new TunnelResult(false, null, $"Local port {localPort} was claimed concurrently.", SshFailureCode.PortInUse)
            {
                MessageKey = TunnelMessageKeys.MessageKeyLocalPortClaimedConcurrently
            };
        }

        session.Client.ErrorOccurred += OnTunnelClientError;
        foreach (SshClient intermediate in session.IntermediateClients)
        {
            intermediate.ErrorOccurred += OnTunnelClientError;
        }

        RaiseTunnelOpened(info);
        return new TunnelResult(true, info with { LeaseId = leaseId }, null, null);
    }

    /// <summary>
    /// Runs the cleanup and turns the exception that ended a tunnel opening into a result.
    /// </summary>
    /// <remarks>
    /// Only what is specific to opening a tunnel is decided here: a cancellation, a host key
    /// refusal, a local port already taken, and a refused sign-in, which stays
    /// <see cref="SshFailureCode.AuthRejected"/> because the caller's agent context and Plink
    /// fallback are keyed on it. Everything else goes to <see cref="FailureClassifier"/>. This
    /// switch used to keep its own, shorter table, so a connect or banner timeout, a proxy
    /// error, a missing or wrong key passphrase and a socket error wrapped in an
    /// <see cref="IOException"/> all reached the user as an unknown failure.
    /// </remarks>
    /// <param name="ex">The exception that ended the opening.</param>
    /// <param name="cleanup">Releases what the opening had acquired.</param>
    /// <param name="isChained">Whether the tunnel went through more than one gateway.</param>
    /// <param name="connectionParams">
    /// The gateway that was dialled, when there was only one; it tells a wrong passphrase
    /// apart from an unreadable key file.
    /// </param>
    internal static TunnelResult ClassifyAndBuildFailureResult(
        Exception ex,
        Action cleanup,
        bool isChained,
        SshConnectionParams? connectionParams = null)
    {
        cleanup();

        // Type and HResult only: an exception message can hold a host, a port, a path, a user
        // name or a fingerprint. None of them belongs in the log, and they reach the user's text
        // only through a typed property, never through the message.
        string failureLog = $"Tunnel opening failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}";
        if (ex is OperationCanceledException)
        {
            Core.Logging.FileLogger.Debug(failureLog);
        }
        else
        {
            Core.Logging.FileLogger.Warn(failureLog);
        }

        if (HostKeyRejectionFinder.TryFind(ex, out HostKeyRejectedException? rejectedHostKey))
        {
            return BuildHostKeyRejectionResult(rejectedHostKey);
        }

        return ex switch
        {
            OperationCanceledException => new TunnelResult(
                false,
                null,
                isChained ? "Chained tunnel establishment was cancelled." : "Tunnel establishment was cancelled.",
                SshFailureCode.Cancelled)
            {
                MessageKey = isChained
                    ? TunnelMessageKeys.MessageKeyChainedEstablishmentCancelled
                    : TunnelMessageKeys.MessageKeyEstablishmentCancelled
            },
            HostKeyRejectedException directHostKeyRejected => BuildHostKeyRejectionResult(directHostKeyRejected),
            SshAuthenticationException authEx when connectionParams?.AgentSigning.AnyDeclined != true =>
                BuildRefusedSignInResult(authEx),
            SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } => BuildDescribedByCodeResult(
                SshFailureCode.PortInUse),
            // The code's own sentence names Pageant, whichever agent was asked.
            _ when FailureClassifier.IsAgentNotAnswering(ex) => BuildDescribedByCodeResult(SshFailureCode.AuthTimeout) with
            {
                MessageKey = TunnelMessageKeys.MessageKeyAgentNotAnswering
            },
            // Only gateways are dialled here, so the sentence can always say gateway.
            SshAgentKeyNotLoadedException notLoaded => BuildDescribedByCodeResult(SshFailureCode.AgentKeyNotLoaded) with
            {
                MessageKey = TunnelMessageKeys.MessageKeyGatewayAgentKeyNotLoaded,
                MessageArguments = [ServerPromptText.Sanitize(notLoaded.Fingerprint)]
            },
            _ => BuildDescribedByCodeResult(FailureClassifier.Classify(ex, connectionParams).Code)
        };
    }

    /// <summary>
    /// A failure whose sentence the application composes from the code alone. The exception
    /// text is not copied: the library and the operating system word it in English, and it
    /// can name the host, the port or a path. <see cref="TunnelResult.ErrorMessage"/> is null
    /// rather than a placeholder, so a caller that skips the localizer falls back to its own
    /// generic sentence instead of showing English.
    /// </summary>
    private static TunnelResult BuildDescribedByCodeResult(SshFailureCode code)
    {
        return new TunnelResult(false, null, null, code) { DescribeByFailureCode = true };
    }

    private static TunnelResult BuildHostKeyRejectionResult(HostKeyRejectedException rejection)
    {
        SshFailureCode code = MapHostKeyRejectionCode(rejection);
        TunnelResult result = BuildDescribedByCodeResult(code);

        // Both fingerprints or none, read from the typed properties: the message of the
        // exception also carries the host and the port.
        if (code == SshFailureCode.HostKeyMismatch
            && !string.IsNullOrWhiteSpace(rejection.StoredFingerprint)
            && !string.IsNullOrWhiteSpace(rejection.PresentedFingerprint))
        {
            return result with { MessageArguments = [rejection.StoredFingerprint, rejection.PresentedFingerprint] };
        }

        return result;
    }

    /// <summary>
    /// A refused sign-in keeps the sentence the gateway's authentication exchange produced.
    /// </summary>
    /// <remarks>
    /// This is a deliberate exception to the rule that exception text never reaches the
    /// user. The library composes it from the methods the server offered ("Permission denied
    /// (publickey,password)."), the user cannot see which methods the gateway accepts
    /// anywhere else, and a wrong stored password and an unloaded agent key both arrive as
    /// the same refusal. It is passed through <see cref="ServerPromptText.Sanitize"/>
    /// because the server chose those words. When nothing is left after sanitising, the
    /// application describes the refusal from its code instead.
    /// </remarks>
    private static TunnelResult BuildRefusedSignInResult(SshAuthenticationException authEx)
    {
        string relayed = ServerPromptText.Sanitize(authEx.Message);
        if (string.IsNullOrEmpty(relayed))
        {
            return BuildDescribedByCodeResult(SshFailureCode.AuthRejected);
        }

        return new TunnelResult(false, null, relayed, SshFailureCode.AuthRejected);
    }

    private static SshFailureCode MapHostKeyRejectionCode(HostKeyRejectedException ex)
    {
        return ex.Reason switch
        {
            HostKeyRejectionReason.Revoked => SshFailureCode.HostKeyRevoked,
            HostKeyRejectionReason.CertificateInvalid => SshFailureCode.HostCertificateInvalid,
            HostKeyRejectionReason.Mismatch => SshFailureCode.HostKeyMismatch,
            _ => SshFailureCode.Cancelled
        };
    }

    private static SshConnectionParams CreateLoopbackHopParams(
        SshConnectionParams nextGateway,
        int intermediateLocalPort)
    {
        return new SshConnectionParams
        {
            Host = LoopbackBinding.DefaultHost,
            Port = intermediateLocalPort,
            Username = nextGateway.Username,
            KeyPath = nextGateway.KeyPath,
            CertificatePath = nextGateway.CertificatePath,
            Password = nextGateway.Password,
            KeyPassphrase = nextGateway.KeyPassphrase,
            SshAgentPreference = nextGateway.SshAgentPreference,
            AgentKeyFingerprint = nextGateway.AgentKeyFingerprint,
            DisableAgentAuthentication = nextGateway.DisableAgentAuthentication,
            ConfirmAgentSign = nextGateway.ConfirmAgentSign,
            OnBeforeAgentSign = nextGateway.OnBeforeAgentSign,
            OnAgentSigned = nextGateway.OnAgentSigned,
            UseLegacyPasswordAsKeyPassphrase = nextGateway.UseLegacyPasswordAsKeyPassphrase,
            LegacyCredentialName = nextGateway.LegacyCredentialName,
            ProfileId = nextGateway.ProfileId,
            AgentForwarding = nextGateway.AgentForwarding,
            Compression = nextGateway.Compression,
            CryptoPolicy = nextGateway.CryptoPolicy,
            ConnectTimeout = nextGateway.ConnectTimeout,

            // The rest of the hop's own settings travel too: the copy used to stop at the
            // timeout, so a hop that needed a keyboard-interactive answer or a longer sign-in
            // wait only got one as the first hop of a chain.
            LogicalHost = nextGateway.HostKeyVerificationHost,
            LogicalPort = nextGateway.HostKeyVerificationPort,
            AuthenticationTimeout = nextGateway.AuthenticationTimeout,
            KeepAliveIntervalSeconds = nextGateway.KeepAliveIntervalSeconds,
            KeyboardInteractive = nextGateway.KeyboardInteractive,
            AgentSigning = nextGateway.AgentSigning,
            KeyboardInteractiveResponder = nextGateway.KeyboardInteractiveResponder
        };
    }

    internal static void StartForwardedPortWithRetry(
        ForwardedPort port,
        string logContext,
        int maxAttempts = DefaultMaxStartAttempts,
        TimeSpan? retryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(port);

        ExecuteStartWithRetry(
            port.Start,
            logContext,
            maxAttempts,
            retryDelay ?? TimeSpan.FromMilliseconds(DefaultRetryDelayMs));
    }

    internal static void ExecuteStartWithRetry(
        Action startAction,
        string logContext,
        int maxAttempts,
        TimeSpan retryDelay,
        Action<TimeSpan>? sleep = null)
    {
        ArgumentNullException.ThrowIfNull(startAction);

        if (maxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), maxAttempts, "Maximum attempts must be at least 1.");
        }

        sleep ??= Thread.Sleep;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                startAction();
                return;
            }
            catch (SocketException ex) when (IsLocalBindAlreadyInUse(ex) && attempt < maxAttempts)
            {
                Core.Logging.FileLogger.Info(
                    $"Forwarded port {logContext} bind failed, retrying (attempt {attempt}/{maxAttempts}): {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
                sleep(retryDelay);
            }
        }
    }

    private static bool IsLocalBindAlreadyInUse(SocketException ex)
    {
        return ex.SocketErrorCode == SocketError.AddressAlreadyInUse;
    }

    private static void SafeDispose(IDisposable? resource, string logMessage)
    {
        if (resource is null) { return; }
        try { resource.Dispose(); }
        catch (Exception ex) { Core.Logging.FileLogger.Debug($"{logMessage}: {ex.GetType().Name} HResult=0x{ex.HResult:X8}"); }
    }

    internal sealed class TunnelBuildContext
    {
        public List<SshClient> IntermediateClients { get; } = [];
        public List<ForwardedPortLocal> IntermediatePorts { get; } = [];
        public SshClient? FinalClient { get; set; }
        public ForwardedPortLocal? FinalPort { get; set; }
        public ForwardedPortDynamic? DynamicPort { get; set; }
        public ForwardedPortRemote? RemotePortForward { get; set; }

        public TunnelSession CreateSession(TunnelInfo info)
        {
            if (FinalPort is null && DynamicPort is null && RemotePortForward is null)
            {
                throw new InvalidOperationException("No forwarded port was created for the tunnel session.");
            }

            return new TunnelSession(
                FinalClient ?? throw new InvalidOperationException("Final SSH client was not created."),
                FinalPort,
                info,
                IntermediateClients,
                IntermediatePorts)
            { DynamicPort = DynamicPort, RemotePort = RemotePortForward };
        }

        public void Cleanup()
        {
            SafeDispose(DynamicPort, "Dynamic port dispose suppressed");
            SafeDispose(RemotePortForward, "Remote port forward dispose suppressed");
            CleanupPortAndClient(FinalPort, FinalClient, "final");

            for (int i = IntermediatePorts.Count - 1; i >= 0; i--)
            {
                CleanupPort(IntermediatePorts[i], $"intermediate port[{i}]");
            }

            for (int i = IntermediateClients.Count - 1; i >= 0; i--)
            {
                CleanupClient(IntermediateClients[i], $"intermediate client[{i}]");
            }
        }

        private static void CleanupPortAndClient(
            ForwardedPortLocal? port,
            SshClient? client,
            string label)
        {
            CleanupPort(port, $"{label} port");
            CleanupClient(client, $"{label} client");
        }

        private static void CleanupPort(ForwardedPortLocal? port, string label)
        {
            try
            {
                if (port is { IsStarted: true })
                {
                    port.Stop();
                }

                port?.Dispose();
            }
            catch (Exception ex)
            {
                Core.Logging.FileLogger.Warn($"[TunnelManager] Cleanup {label}: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            }
        }

        private static void CleanupClient(SshClient? client, string label)
        {
            try
            {
                if (client is { IsConnected: true })
                {
                    client.Disconnect();
                }

                client?.Dispose();
            }
            catch (Exception ex)
            {
                Core.Logging.FileLogger.Warn($"[TunnelManager] Cleanup {label}: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            }
        }
    }

    private sealed class ExternalTunnelSession : IDisposable
    {
        private readonly IDisposable _tunnelHandle;
        private readonly Func<bool> _isAlive;

        public ExternalTunnelSession(TunnelInfo info, IDisposable tunnelHandle, Func<bool> isAlive)
        {
            Info = info;
            _tunnelHandle = tunnelHandle;
            _isAlive = isAlive;
        }

        public TunnelInfo Info { get; }

        public bool IsAlive
        {
            get
            {
                try
                {
                    return _isAlive();
                }
                catch (Exception ex)
                {
                    Heimdall.Core.Logging.FileLogger.Warn($"[TunnelManager.ExternalTunnelSession] IsAlive: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
                    return false;
                }
            }
        }

        public void Dispose()
        {
            _tunnelHandle.Dispose();
        }
    }
}
