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


using System.Windows;
using Heimdall.App.Localization;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;
using Renci.SshNet;

namespace Heimdall.App.Services;

/// <summary>
/// Inner cause of a gateway refusal that has no exception of its own: it carries the failure code.
/// </summary>
internal sealed class GatewayFailureCodeException(SshFailureCode code) : Exception
{
    public SshFailureCode Code { get; } = code;
}

/// <summary>Opens the complete configured gateway route for a network tool.</summary>
internal static class ToolGatewayConnector
{
    /// <summary>Locale key of the refusal raised when the application's services are absent.</summary>
    internal const string ToolGatewayServicesUnavailableKey = "ErrorToolGatewayServicesUnavailable";

    /// <summary>
    /// Connects without blocking the tool UI. The returned client owns the complete
    /// parent route; disposing it releases the forwarding ports, sessions and keys.
    /// Every hop must already have a trusted host key. Pass <paramref name="backgroundPrompts"/>
    /// when nobody asked for this connection: it then records a question instead of asking it.
    /// </summary>
    public static async Task<SshClient> ConnectAsync(
        SshGatewayDto gateway, CancellationToken ct, BackgroundPromptRecorder? backgroundPrompts = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ct.ThrowIfCancellationRequested();
        // Without the application's services there is no localizer either, so the refusal carries
        // its locale key, the same stand-in LocalizationManager returns for a missing entry.
        IServiceProvider services = (Application.Current as App)?.Services
            ?? throw new InvalidOperationException(ToolGatewayServicesUnavailableKey);
        IConfigManager config = services.GetRequiredService<IConfigManager>();
        HostKeyStore hostKeyStore = services.GetRequiredService<HostKeyStore>();
        IHostKeyTrustService trust = services.GetRequiredService<IHostKeyTrustService>();
        LocalizationManager localizer = services.GetRequiredService<LocalizationManager>();
        AppSettings settings = await config.LoadSettingsAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        // Local agent/key preparation can perform synchronous I/O too. Keep all of it
        // off the dispatcher, while the transport itself observes the cancellation token.
        return await Task.Run(async () =>
        {
            List<SshGatewayDto> gateways = GatewayChainResolver.ResolveChainDtos(gateway.Id, settings.SshGateways);
            List<SshConnectionParams> chain = GatewayChainResolver.ToConnectionParams(
                gateways, CredentialProtector.Unprotect, settings.SshAgentPreference, settings.SshCryptoPolicy);
            Action<ISshAgentKey> beforeAgentSign = BuildBeforeAgentSign(
                SshAgentSignConfirmHelper.BuildBeforeSignNotification(localizer, reportStatus: null),
                backgroundPrompts);
            Action<ISshAgentKey>? agentSigned = BuildAgentSigned(backgroundPrompts);
            chain = chain.Select(hop => new SshConnectionParams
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
                OnAgentSigned = agentSigned,
                ConfirmAgentSign = BuildAgentConfirm(settings, hop, localizer, backgroundPrompts, ct),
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
                AuthenticationTimeout = hop.AuthenticationTimeout,
                KeepAliveIntervalSeconds = hop.KeepAliveIntervalSeconds,
                KeyboardInteractive = hop.KeyboardInteractive,
                AgentSigning = hop.AgentSigning,
                KeyboardInteractiveResponder = hop.KeyboardInteractiveResponder
            }).ToList();
            return await ConnectCoreAsync(
                    chain,
                    trust,
                    localizer,
                    settings.SshKeepAliveIntervalSeconds,
                    ct,
                    hostKeyStore: hostKeyStore)
                .ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    internal static Func<ISshAgentKey, bool>? BuildAgentConfirm(
        AppSettings settings, SshConnectionParams hop, LocalizationManager? localizer,
        BackgroundPromptRecorder? backgroundPrompts, CancellationToken ct)
        => backgroundPrompts is null
            ? SshAgentSignConfirmHelper.BuildConfirmCallback(
                settings, hop.HostKeyVerificationHost, hop.HostKeyVerificationPort, localizer, ct)
            : BackgroundPrompts.AgentConfirm(settings, backgroundPrompts);

    /// <summary>
    /// The notification before an agent signature; a background connection also records that one
    /// was asked for, so a time limit that cuts it is not mistaken for a silent gateway.
    /// </summary>
    internal static Action<ISshAgentKey> BuildBeforeAgentSign(
        Action<ISshAgentKey> notify, BackgroundPromptRecorder? backgroundPrompts)
        => backgroundPrompts is null
            ? notify
            : key =>
            {
                backgroundPrompts.AgentSignaturePending = true;
                notify(key);
            };

    /// <summary>Clears that record once the signature has come back.</summary>
    internal static Action<ISshAgentKey>? BuildAgentSigned(BackgroundPromptRecorder? backgroundPrompts)
        => backgroundPrompts is null ? null : _ => backgroundPrompts.AgentSignaturePending = false;

    internal sealed record ParentRoute(string Host, int Port, IDisposable Lifetime);
    internal delegate Task<ParentRoute> OpenParentRoute(
        IReadOnlyList<SshConnectionParams> parents, SshConnectionParams target,
        IHostKeyVerifier verifier, int keepAliveSeconds, CancellationToken ct);

    internal static async Task<SshClient> ConnectCoreAsync(
        IReadOnlyList<SshConnectionParams> chain, IHostKeyTrustService trust,
        LocalizationManager localizer, int keepAliveSeconds, CancellationToken ct,
        OpenParentRoute? openParents = null,
        Func<SshConnectionParams, IDisposable?, SshClient>? createClient = null,
        Func<SshClient, CancellationToken, Task>? connectClient = null,
        HostKeyStore? hostKeyStore = null)
    {
        ct.ThrowIfCancellationRequested();
        if (chain.Count == 0) throw new ArgumentException(localizer["ErrorGatewayRouteEmpty"], nameof(chain));
        Dictionary<(string Host, int Port), string> fingerprints = [];
        foreach (SshConnectionParams hop in chain)
        {
            // No pin to require: the hop is accepted by its certificate or not at all.
            if (HostCertificateRules.IsTrustedOnlyThroughAuthority(trust, hop.Host, hop.Port))
            {
                continue;
            }

            // Keys stored under two spellings of the hop's name that disagree are not a pin.
            string fingerprint = (trust.FindSpellingConflict(hop.Host, hop.Port, null, null) is null
                    ? trust.GetEffectiveEntry(hop.Host, hop.Port)?.Fingerprint
                    : null)
                ?? throw Refusal(NotTrustedMessage(localizer, hop.Host, hop.Port), SshFailureCode.HostKeyUnavailable);
            if (trust.IsRevoked(hop.Host, hop.Port, fingerprint))
            {
                throw Refusal(localizer[SshLocalizationKeys.ErrorSshHostKeyRevoked], SshFailureCode.HostKeyRevoked);
            }

            fingerprints[(hop.Host, hop.Port)] = fingerprint;
        }
        ChainPreflightResult preflight = AuthPreflightChecker.CheckChain(chain, isTunnelMode: true);
        if (!preflight.Result.Success)
        {
            throw new InvalidOperationException(TunnelFailureMessageResolver.ResolvePreflightMessage(preflight.Result, localizer));
        }
        openParents ??= (parents, target, verifier, interval, token) =>
            OpenParentsAsync(parents, target, verifier, interval, token, localizer, hostKeyStore);
        createClient ??= (parameters, route) => route is null
            ? SshConnectionFactory.CreateSshClient(parameters)
            : SshConnectionFactory.CreateSshClient(parameters, route);
        connectClient ??= (client, token) => SshConnectionFactory.ConnectCancellableAsync(client, token);
        SshConnectionParams target = chain[^1];
        RouteVerifier routeVerifier = new(fingerprints, trust);
        ParentRoute? parentRoute = null;
        SshClient? client = null;
        try
        {
            SshConnectionParams dial = target;
            if (chain.Count > 1)
            {
                parentRoute = await openParents(chain.Take(chain.Count - 1).ToArray(), target,
                    routeVerifier, keepAliveSeconds, ct).ConfigureAwait(false);
                dial = new SshConnectionParams
                {
                    Host = parentRoute.Host,
                    Port = parentRoute.Port,
                    LogicalHost = target.Host,
                    LogicalPort = target.Port,
                    Username = target.Username,
                    Password = target.Password,
                    KeyPath = target.KeyPath,
                    CertificatePath = target.CertificatePath,
                    KeyPassphrase = target.KeyPassphrase,
                    SshAgentPreference = target.SshAgentPreference,
                    AgentKeyFingerprint = target.AgentKeyFingerprint,
                    OnBeforeAgentSign = target.OnBeforeAgentSign,
                    OnAgentSigned = target.OnAgentSigned,
                    ConfirmAgentSign = target.ConfirmAgentSign,
                    UseLegacyPasswordAsKeyPassphrase = target.UseLegacyPasswordAsKeyPassphrase,
                    LegacyCredentialName = target.LegacyCredentialName,
                    ProfileId = target.ProfileId,
                    AgentForwarding = target.AgentForwarding,
                    Compression = target.Compression,
                    CryptoPolicy = target.CryptoPolicy,
                    X11Forwarding = target.X11Forwarding,
                    ConnectTimeout = target.ConnectTimeout,
                    AuthenticationTimeout = target.AuthenticationTimeout,
                    KeepAliveIntervalSeconds = target.KeepAliveIntervalSeconds,
                    KeyboardInteractive = target.KeyboardInteractive,
                    AgentSigning = target.AgentSigning,
                    KeyboardInteractiveResponder = target.KeyboardInteractiveResponder
                };
            }
            ct.ThrowIfCancellationRequested();
            client = createClient(dial, parentRoute?.Lifetime);
            // The factory transfers lifetime ownership only when it returns a client.
            parentRoute = null;
            client.KeepAliveInterval = TimeSpan.FromSeconds(keepAliveSeconds);
            HostCertificateRules rules = HostCertificateRules.FromTrustService(trust);
            SshConnectionFactory.AttachPinnedHostKeyVerification(client, target.Host, target.Port,
                fingerprints.TryGetValue((target.Host, target.Port), out string? pinned)
                    ? new PinnedFingerprintVerifier(target.Host, target.Port, pinned) { CertificateRules = rules }
                    : PinnedFingerprintVerifier.CertificateOnly(target.Host, target.Port, rules));
            await connectClient(client, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Heimdall.Core.Logging.FileLogger.Info(
                $"Tool gateway connected through {chain.Count} hop(s).");
            return client;
        }
        catch (Exception ex)
        {
            client?.Dispose();
            parentRoute?.Lifetime.Dispose();
            ct.ThrowIfCancellationRequested();

            // A hop with no pin has no interactive session to be sent to but the one that would
            // create it: say so, where the tunnel layer only knows that nobody accepted the key.
            if (routeVerifier.RefusedUnpinnedHop is { } refused)
            {
                throw new InvalidOperationException(NotTrustedMessage(localizer, refused.Host, refused.Port), ex);
            }

            if (FindHostKeyRejection(ex) is { } rejection)
            {
                fingerprints.TryGetValue((target.Host, target.Port), out string? pinnedKey);
                throw new InvalidOperationException(
                    DescribeRejection(rejection, trust, localizer, target.Host, target.Port, pinnedKey), ex);
            }

            // The last hop is dialled here, not by the tunnel manager, and the exception's own
            // message is English and speaks of a session.
            if (ex is SshAgentKeyNotLoadedException or SshAgentSigningDeclinedException
                || FailureClassifier.IsAgentNotAnswering(ex))
            {
                throw new InvalidOperationException(TunnelFailureMessageResolver.DescribeException(ex, localizer), ex);
            }

            throw;
        }
    }

    private static string NotTrustedMessage(LocalizationManager localizer, string host, int port)
        => localizer.Format("ErrorGatewayHostKeyNotTrusted", host, port);

    private static HostKeyRejectedException? FindHostKeyRejection(Exception? exception)
    {
        while (exception is not null and not HostKeyRejectedException)
        {
            exception = exception.InnerException;
        }

        return exception as HostKeyRejectedException;
    }

    private static string DescribeRejection(
        HostKeyRejectedException rejection, IHostKeyTrustService trust,
        LocalizationManager localizer, string host, int port, string? pinnedKey)
    {
        if (rejection.Reason == HostKeyRejectionReason.Revoked
            || trust.IsRevoked(host, port, rejection.PresentedFingerprint))
        {
            return localizer[SshLocalizationKeys.ErrorSshHostKeyRevoked];
        }

        if (rejection.Reason == HostKeyRejectionReason.CertificateInvalid)
        {
            return localizer[SshLocalizationKeys.ErrorSshHostCertificateInvalid];
        }

        // With a pin, the key was trusted already and the server presented another one.
        return pinnedKey is null
            ? NotTrustedMessage(localizer, host, port)
            : SshFailureMessageBuilder.HostKeyMismatch(localizer, pinnedKey, rejection.PresentedFingerprint);
    }

    /// <summary>The refusal of a parent hop, with the classification a retry decision needs.</summary>
    internal static InvalidOperationException ParentFailure(TunnelResult result, LocalizationManager localizer)
        => Refusal(
            result.ErrorMessage ?? localizer[SshLocalizationKeys.ErrorTunnelFailed],
            result.FailureCode ?? SshFailureCode.Unknown);

    private static InvalidOperationException Refusal(string message, SshFailureCode code)
        => new(message, new GatewayFailureCodeException(code));

    private static async Task<ParentRoute> OpenParentsAsync(
        IReadOnlyList<SshConnectionParams> parents, SshConnectionParams target,
        IHostKeyVerifier verifier, int keepAliveSeconds, CancellationToken ct, LocalizationManager localizer,
        HostKeyStore? hostKeyStore = null)
    {
        TunnelManager manager = new();
        try
        {
            TunnelResult result = await manager.OpenChainedTunnelAsync(parents,
                target.Host, target.Port, 0, hostKeyStore ?? new HostKeyStore(), verifier,
                cancellationToken: ct, keepAliveIntervalSeconds: keepAliveSeconds).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            result = TunnelFailureMessageResolver.Localize(result, localizer);
            if (!result.Success || result.Tunnel is null)
            {
                throw ParentFailure(result, localizer);
            }
            return new ParentRoute(result.Tunnel.LocalBindHost, result.Tunnel.LocalPort, manager);
        }
        catch
        {
            manager.Dispose();
            throw;
        }
    }

    private sealed class RouteVerifier(
        IReadOnlyDictionary<(string Host, int Port), string> fingerprints,
        IHostKeyTrustService trust) : IHostKeyVerifier
    {
        /// <summary>The first hop with no pin whose key was refused.</summary>
        public (string Host, int Port)? RefusedUnpinnedHop { get; private set; }

        public Task<HostKeyDecision> VerifyAsync(string host, int port, string algorithm,
            string presentedFingerprint, string? storedFingerprint, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (trust.IsRevoked(host, port, presentedFingerprint))
            {
                return Task.FromResult(HostKeyDecision.Reject);
            }

            bool pinned = fingerprints.TryGetValue((host, port), out string? fingerprint);
            if (!pinned)
            {
                RefusedUnpinnedHop ??= (host, port);
            }

            bool trusted = fingerprint is not null
                && new PinnedFingerprintVerifier(host, port, fingerprint).Matches(host, port, presentedFingerprint);
            return Task.FromResult(trusted ? HostKeyDecision.TrustOnce : HostKeyDecision.Reject);
        }
    }
}
