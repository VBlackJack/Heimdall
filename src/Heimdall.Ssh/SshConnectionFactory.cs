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

using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.Ssh;

/// <summary>
/// Builds SSH.NET <see cref="ConnectionInfo"/> instances from Heimdall connection
/// parameters. Supports password authentication, private key authentication
/// (with optional passphrase), and SSH agent key authentication.
/// </summary>
public static class SshConnectionFactory
{
    /// <summary>
    /// Message of the <see cref="OperationCanceledException"/> raised when a
    /// transport failure surfaces after the connect token was cancelled.
    /// </summary>
    private const string ConnectCancelledMessage = "SSH connect was cancelled before the handshake completed.";

    /// <summary>
    /// User name offered by the host key probe when the profile has none. The probe
    /// stops before authentication, so the name only has to be a valid SSH user name.
    /// </summary>
    internal const string ProbeUsername = "heimdall-probe";

    /// <summary>
    /// Presented SSH host key captured during a pre-authentication probe.
    /// </summary>
    /// <param name="Host">Host used for trust lookup.</param>
    /// <param name="Port">Port used for trust lookup.</param>
    /// <param name="Algorithm">Presented host key algorithm.</param>
    /// <param name="Fingerprint">Presented SHA256 fingerprint.</param>
    /// <param name="HostKey">Raw host key bytes: the plain key, also when a certificate certifies it.</param>
    /// <param name="CertificateBlob">The raw host certificate the server presented, if any.</param>
    public sealed record HostKeyPresentation(
        string Host,
        int Port,
        string Algorithm,
        string Fingerprint,
        byte[] HostKey,
        byte[]? CertificateBlob = null);

    /// <summary>
    /// Creates a <see cref="ConnectionInfo"/> suitable for interactive sessions
    /// (shell, SFTP) from the supplied connection parameters.
    /// </summary>
    /// <param name="connectionParams">SSH connection parameters.</param>
    /// <returns>A fully configured <see cref="ConnectionInfo"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connectionParams"/> is null.</exception>
    /// <exception cref="ArgumentException">No authentication method could be determined.</exception>
    public static ConnectionInfo Create(SshConnectionParams connectionParams)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);

        return Create(
            connectionParams,
            SshAgentRegistry.CreateDefault(connectionParams.SshAgentPreference));
    }

    /// <summary>
    /// Creates an <see cref="SshClient"/> that owns any private-key material
    /// loaded while building its authentication methods.
    /// </summary>
    public static SshClient CreateSshClient(SshConnectionParams connectionParams)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);

        return CreateSshClient(
            connectionParams,
            SshAgentRegistry.CreateDefault(connectionParams.SshAgentPreference));
    }

    /// <summary>
    /// Creates a client that releases its parent route after its own transport and keys.
    /// Ownership of the route transfers only when this method returns successfully.
    /// </summary>
    public static SshClient CreateSshClient(SshConnectionParams connectionParams, IDisposable parentRoute)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(parentRoute);
        OwnedConnectionInfo owned = CreateOwned(
            connectionParams, SshAgentRegistry.CreateDefault(connectionParams.SshAgentPreference));
        try
        {
            return new OwnedSshClient(owned, parentRoute);
        }
        catch
        {
            owned.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates an <see cref="SftpClient"/> that owns any private-key material
    /// loaded while building its authentication methods.
    /// </summary>
    public static SftpClient CreateSftpClient(SshConnectionParams connectionParams)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);

        return CreateSftpClient(
            connectionParams,
            SshAgentRegistry.CreateDefault(connectionParams.SshAgentPreference));
    }

    internal static ConnectionInfo Create(
        SshConnectionParams connectionParams,
        SshAgentRegistry agentRegistry)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(agentRegistry);

        var authMethods = BuildAuthMethods(connectionParams, agentRegistry);

        var info = BuildConnectionInfo(connectionParams, [.. authMethods]);
        info.Timeout = ClientTimeout(connectionParams);

        ConfigureTransportOptions(info, connectionParams);
        return info;
    }

    internal static SshClient CreateSshClient(
        SshConnectionParams connectionParams,
        SshAgentRegistry agentRegistry)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(agentRegistry);

        var ownedConnectionInfo = CreateOwned(connectionParams, agentRegistry);
        try
        {
            return new OwnedSshClient(ownedConnectionInfo);
        }
        catch
        {
            ownedConnectionInfo.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Bound on ONE SFTP request/response exchange, not on a transfer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SSH.NET leaves <c>SftpClient.OperationTimeout</c> at -1, and -1 reaches
    /// <c>WaitHandle.WaitAny(..., -1)</c>. A server that stays TCP-alive but never answers an
    /// SFTP request is then bounded by nothing at all, and <c>SftpBrowser</c> holds its client
    /// lock across the call, so one such request wedges the whole pane for good. Keepalives do
    /// not rescue it: <c>BaseClient</c> sends them with <c>TrySendMessage</c> and swallows the
    /// failure, so nothing ever signals the error handle the wait is watching.
    /// </para>
    /// <para>
    /// Measured rather than argued, on 2026-09-07 against the local OpenSSH bench, by stopping
    /// the server's sftp-server subprocess so the channel stayed open with no reply possible.
    /// A directory listing that took 17 ms healthy was STILL WAITING after 45 seconds with the
    /// default; with a five second bound the same listing raised
    /// <c>SshOperationTimeoutException</c> after five seconds. The wedge is not a derivation.
    /// </para>
    /// <para>
    /// The audit parked this on "setting it blind risks interrupting a legitimate transfer".
    /// That reason is wrong, and it is worth saying why rather than just dropping it: SSH.NET
    /// re-arms this timeout for every SSH_FXP_* request, so no transfer can be killed for being
    /// LONG. What it can be killed for is being SLOW, which is a different and much smaller
    /// claim. A read stream issues up to 100 requests at once
    /// (<c>SftpFileStream</c>'s nested <c>SftpFileReader</c>, ramping to its 100 ceiling), each
    /// of min(BufferSize 32768, LocalPacketSize 65536) - 13 = 32755 bytes, and every request's
    /// clock starts when it is ISSUED, so the deepest of them waits for the whole 3,275,500-byte
    /// window to arrive. Fifteen minutes therefore aborts a read sustaining less than about
    /// 3.6 KB/s. That window applies to any read stream, not only to
    /// <c>SftpClient.DownloadFile</c>.
    /// </para>
    /// <para>
    /// Named for the exchange rather than the operation on purpose:
    /// <c>EmbeddedSftpView.SftpOperationTimeout</c> already exists and is the health timer's
    /// period, which is a different thing entirely.
    /// </para>
    /// </remarks>
    internal static readonly TimeSpan SftpExchangeTimeout = TimeSpan.FromMinutes(15);

    internal static SftpClient CreateSftpClient(
        SshConnectionParams connectionParams,
        SshAgentRegistry agentRegistry)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(agentRegistry);

        var ownedConnectionInfo = CreateOwned(connectionParams, agentRegistry);
        try
        {
            var client = new OwnedSftpClient(ownedConnectionInfo);

            // The single door every SFTP client in the product passes through, which is why
            // the bound goes here rather than beside KeepAliveInterval in SftpBrowser.
            client.OperationTimeout = SftpExchangeTimeout;
            return client;
        }
        catch
        {
            ownedConnectionInfo.Dispose();
            throw;
        }
    }

    private static OwnedConnectionInfo CreateOwned(
        SshConnectionParams connectionParams,
        SshAgentRegistry agentRegistry)
    {
        var ownedResources = new List<IDisposable>();
        try
        {
            var authMethods = BuildAuthMethods(connectionParams, agentRegistry, ownedResources);

            var info = BuildConnectionInfo(connectionParams, [.. authMethods]);
            info.Timeout = ClientTimeout(connectionParams);

            ConfigureTransportOptions(info, connectionParams);
            return new OwnedConnectionInfo(info, ownedResources);
        }
        catch
        {
            DisposeOwnedResources(ownedResources);
            throw;
        }
    }

    private const string DelayedZlibCompression = "zlib@openssh.com";

    /// <summary>
    /// Builds an SSH.NET <see cref="ConnectionInfo"/> applying optional HTTP CONNECT, SOCKS5, or SOCKS4
    /// outbound proxy configuration when enabled and valid.
    /// </summary>
    internal static ConnectionInfo BuildConnectionInfo(
        SshConnectionParams connectionParams,
        AuthenticationMethod[] authMethods,
        string? usernameOverride = null)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(authMethods);

        string effectiveUser = usernameOverride ?? connectionParams.Username;

        if (connectionParams.ProxyType != SshProxyType.None)
        {
            if (string.IsNullOrWhiteSpace(connectionParams.ProxyHost)
                || connectionParams.ProxyPort is < 1 or > 65535)
            {
                throw new ArgumentException(
                    $"Outbound SSH proxy type '{connectionParams.ProxyType}' requires a valid host and port (1-65535).",
                    nameof(connectionParams));
            }

            ProxyTypes proxyType = connectionParams.ProxyType switch
            {
                SshProxyType.Http => ProxyTypes.Http,
                SshProxyType.Socks5 => ProxyTypes.Socks5,
                SshProxyType.Socks4 => ProxyTypes.Socks4,
                _ => ProxyTypes.None
            };
            if (proxyType == ProxyTypes.None)
            {
                throw new ArgumentException(
                    $"Unsupported outbound SSH proxy type '{connectionParams.ProxyType}'.",
                    nameof(connectionParams));
            }

            return new ConnectionInfo(
                connectionParams.Host,
                connectionParams.Port,
                effectiveUser,
                proxyType,
                connectionParams.ProxyHost.Trim(),
                connectionParams.ProxyPort,
                connectionParams.ProxyUsername ?? string.Empty,
                connectionParams.ProxyPassword ?? string.Empty,
                authMethods);
        }

        return new ConnectionInfo(
            connectionParams.Host,
            connectionParams.Port,
            effectiveUser,
            authMethods);
    }

    /// <summary>
    /// Applies transport-level compression preference (<c>zlib@openssh.com</c>) and
    /// <see cref="SshCryptoPolicy"/> algorithm filtering onto an SSH.NET <see cref="ConnectionInfo"/>.
    /// </summary>
    internal static void ConfigureTransportOptions(ConnectionInfo info, SshConnectionParams connectionParams)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(connectionParams);

        if (connectionParams.Compression
            && info.CompressionAlgorithms.TryGetValue(DelayedZlibCompression, out var zlibFactory))
        {
            var existing = info.CompressionAlgorithms.ToList();
            info.CompressionAlgorithms.Clear();
            info.CompressionAlgorithms[DelayedZlibCompression] = zlibFactory;
            foreach (var kvp in existing)
            {
                if (!string.Equals(kvp.Key, DelayedZlibCompression, StringComparison.Ordinal))
                {
                    info.CompressionAlgorithms[kvp.Key] = kvp.Value;
                }
            }
        }

        ApplyCryptoPolicy(info, connectionParams.CryptoPolicy);
    }

    /// <summary>
    /// Filters the negotiated algorithm lists of <paramref name="info"/> according to <paramref name="policy"/>.
    /// In <see cref="SshCryptoPolicy.StrictModern"/>, every deprecated/weak KEX, host key, cipher, and MAC
    /// is removed so the handshake refuses downgrade to SHA-1, CBC, 3DES, RC4, Blowfish, DSS, or legacy ssh-rsa.
    /// </summary>
    internal static void ApplyCryptoPolicy(ConnectionInfo info, SshCryptoPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(info);

        if (policy != SshCryptoPolicy.StrictModern)
        {
            return;
        }

        RemoveKeysMatching(info.KeyExchangeAlgorithms, SshSessionDiagnostics.IsWeakKex);
        RemoveKeysMatching(info.HostKeyAlgorithms, SshSessionDiagnostics.IsWeakHostKey);
        RemoveKeysMatching(info.Encryptions, SshSessionDiagnostics.IsWeakCipher);
        RemoveKeysMatching(info.HmacAlgorithms, SshSessionDiagnostics.IsWeakMac);
    }

    private static void RemoveKeysMatching<TValue>(
        IDictionary<string, TValue> algorithms,
        Func<string?, bool> predicate)
    {
        var toRemove = algorithms.Keys.Where(key => predicate(key)).ToList();
        foreach (var key in toRemove)
        {
            algorithms.Remove(key);
        }
    }

    /// <summary>
    /// Attaches pre-resolved host key verification to an SSH.NET client.
    /// Call this on <see cref="Renci.SshNet.SshClient"/> or <see cref="Renci.SshNet.SftpClient"/>
    /// BEFORE calling <c>Connect()</c>.
    /// </summary>
    public static void AttachHostKeyVerification(
        Renci.SshNet.BaseClient client,
        string host,
        int port,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (verifier is not PinnedFingerprintVerifier pinnedVerifier)
        {
            throw new InvalidOperationException(
                "HostKeyReceived cannot invoke interactive verifiers. Resolve host key trust before Connect().");
        }

        AttachPinnedHostKeyVerification(client, host, port, pinnedVerifier);
    }

    /// <summary>
    /// Attaches a strict, synchronous host key pin to an SSH.NET client.
    /// </summary>
    public static void AttachPinnedHostKeyVerification(
        Renci.SshNet.BaseClient client,
        string host,
        int port,
        PinnedFingerprintVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(verifier);

        HostCertificateCapture.Attach(client.ConnectionInfo);
        client.HostKeyReceived += (sender, e) =>
        {
            HostKeyPinEvaluation outcome = EvaluatePinnedHostKey(
                host,
                port,
                e.HostKeyName,
                e.HostKey,
                verifier,
                HostCertificateCapture.BlobOf(e));
            e.CanTrust = outcome.Trusted;
            if (!outcome.Trusted)
            {
                throw new HostKeyRejectedException(
                    host,
                    port,
                    outcome.Algorithm,
                    outcome.Fingerprint,
                    outcome.Rejection is null && !verifier.IsCertificateOnly ? verifier.Fingerprint : null,
                    outcome.Rejection);
            }
        };
    }

    /// <summary>
    /// Attaches a strict host key pin using the connection's logical host
    /// identity, while the SSH.NET client still connects to Host/Port.
    /// </summary>
    public static void AttachPinnedHostKeyVerification(
        Renci.SshNet.BaseClient client,
        SshConnectionParams connectionParams,
        PinnedFingerprintVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);

        AttachPinnedHostKeyVerification(
            client,
            connectionParams.HostKeyVerificationHost,
            connectionParams.HostKeyVerificationPort,
            verifier);
    }

    /// <summary>
    /// Resolves a pinned verifier by probing the server host key before authentication.
    /// </summary>
    public static async Task<PinnedFingerprintVerifier> ResolveHostKeyAsync(
        SshConnectionParams connectionParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken cancellationToken = default)
    {
        return await ResolveHostKeyAsync(
                connectionParams,
                connectionParams.HostKeyVerificationHost,
                connectionParams.HostKeyVerificationPort,
                hostKeyStore,
                verifier,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves a pinned verifier by probing a transport endpoint while storing
    /// trust against the logical host and port.
    /// </summary>
    public static async Task<PinnedFingerprintVerifier> ResolveHostKeyAsync(
        SshConnectionParams connectionParams,
        string verificationHost,
        int verificationPort,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(verificationHost);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        var presentation = await ProbeHostKeyAsync(
                connectionParams,
                verificationHost,
                verificationPort,
                cancellationToken)
            .ConfigureAwait(false);

        bool isViaGateway = !string.Equals(connectionParams.Host, verificationHost, StringComparison.OrdinalIgnoreCase)
            || connectionParams.Port != verificationPort
            || connectionParams.ProxyType != SshProxyType.None;

        return await ResolvePresentedHostKeyAsync(
                verificationHost,
                verificationPort,
                presentation,
                hostKeyStore,
                verifier,
                cancellationToken,
                isViaGateway)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Captures the host key from a throwaway none-auth SSH.NET connection.
    /// </summary>
    public static async Task<HostKeyPresentation> ProbeHostKeyAsync(
        SshConnectionParams connectionParams,
        string verificationHost,
        int verificationPort,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(verificationHost);

        var username = string.IsNullOrWhiteSpace(connectionParams.Username)
            ? ProbeUsername
            : connectionParams.Username;
        var connectionInfo = BuildConnectionInfo(
            connectionParams,
            [new NoneAuthenticationMethod(username)],
            usernameOverride: username);
        connectionInfo.Timeout = connectionParams.ConnectTimeout;
        ApplyCryptoPolicy(connectionInfo, connectionParams.CryptoPolicy);

        HostKeyPresentation? presentation = null;
        Exception? connectFailure = null;

        using var client = new SshClient(connectionInfo);
        HostCertificateCapture.Attach(client.ConnectionInfo);
        client.HostKeyReceived += (_, e) =>
        {
            var hostKey = e.HostKey.ToArray();
            presentation = new HostKeyPresentation(
                verificationHost,
                verificationPort,
                ExtractKeyAlgorithm(e.HostKeyName, hostKey),
                HostKeyStore.ComputeFingerprint(hostKey),
                hostKey,
                HostCertificateCapture.BlobOf(e));
            e.CanTrust = false;
        };

        try
        {
            await ConnectWithCancellationAsync(client, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            connectFailure = ex;
        }
        finally
        {
            if (client.IsConnected)
            {
                try { client.Disconnect(); }
                catch (Exception ex) { Core.Logging.FileLogger.Debug($"SSH host key probe cleanup suppressed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})"); }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (presentation is not null)
        {
            return presentation;
        }

        if (connectFailure is not null)
        {
            throw connectFailure;
        }

        throw new InvalidOperationException(
            $"SSH host key probe completed without receiving a host key for {verificationHost}:{verificationPort}.");
    }

    /// <summary>
    /// Connects a client the caller built, with the same cancellation as the sessions: a cancel also
    /// ends the wait for an SSH agent that is being asked to sign.
    /// </summary>
    public static Task ConnectCancellableAsync(BaseClient client, CancellationToken cancellationToken) =>
        ConnectWithCancellationAsync(client, cancellationToken);

    /// <summary>
    /// Runs the SSH handshake on <paramref name="client"/> so that cancelling
    /// <paramref name="cancellationToken"/> interrupts it, and so that a
    /// cancelled attempt is always reported as <see cref="OperationCanceledException"/>.
    /// </summary>
    /// <remarks>
    /// SSH.NET assigns the client's session only once the whole handshake has
    /// run, so a Disconnect issued while Connect is in flight does nothing: it
    /// cannot interrupt a key exchange the server never finishes, and the attempt
    /// runs on to the connect timeout. SSH.NET's own asynchronous connect
    /// observes the token through the handshake instead. A failure that surfaces
    /// after the token was cancelled is that cancellation as the transport saw
    /// it, and is reported as such so a caller never shows a timed-out connection
    /// for one the user abandoned.
    /// </remarks>
    /// <param name="client">The client to connect.</param>
    /// <param name="cancellationToken">Cancels the handshake.</param>
    internal static async Task ConnectWithCancellationAsync(
        BaseClient client,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        cancellationToken.ThrowIfCancellationRequested();

        // Restored when this method returns: an asynchronous method keeps its ambient values to itself.
        Agents.SshAgentSignCancellation.Current = cancellationToken;
        try
        {
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(ConnectCancelledMessage, ex, cancellationToken);
        }
    }

    /// <summary>
    /// The timeout SSH.NET applies to every wait of an authenticating client.
    /// </summary>
    private static readonly TimeSpan InteractiveAgentSignMinTimeout = TimeSpan.FromSeconds(60);

    private static TimeSpan ClientTimeout(SshConnectionParams connectionParams)
    {
        var baseTimeout = connectionParams.AuthenticationTimeout ?? connectionParams.ConnectTimeout;
        if (connectionParams.ConfirmAgentSign is not null && baseTimeout < InteractiveAgentSignMinTimeout)
        {
            return InteractiveAgentSignMinTimeout;
        }

        return baseTimeout;
    }

    /// <summary>
    /// Runs <paramref name="connect"/> for <paramref name="client"/> so that the phase before the
    /// server's host key arrives is bounded by <see cref="SshConnectionParams.ConnectTimeout"/>,
    /// even when the client's own timeout is the much longer
    /// <see cref="SshConnectionParams.AuthenticationTimeout"/>.
    /// </summary>
    /// <remarks>
    /// <para>SSH.NET has a single timeout for the TCP connect, the banner, the key exchange and
    /// every authentication wait, so the two phases cannot be separated through its settings.
    /// This bound is a cancellation of its own, armed before the connect and disarmed on
    /// <see cref="BaseClient.HostKeyReceived"/>: the host key arrives inside the key exchange,
    /// after the transport has proved the server answers, and before any question can be put
    /// to the user. What remains after it (new keys, the service request) runs under the
    /// client's timeout.</para>
    /// <para>When the bound fires, the failure is an <see cref="SshOperationTimeoutException"/>,
    /// classified as a network timeout, never an <see cref="OperationCanceledException"/>: the
    /// caller's own token was not cancelled, and a cancellation would read as an authentication
    /// timeout. With no <see cref="SshConnectionParams.AuthenticationTimeout"/>, or one no longer
    /// than the connect timeout, the client's timeout already bounds the transport and
    /// <paramref name="connect"/> runs unchanged.</para>
    /// </remarks>
    internal static async Task ConnectWithTransportBoundAsync(
        BaseClient client,
        SshConnectionParams connectionParams,
        Func<CancellationToken, Task> connect,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(connect);

        if (connectionParams.AuthenticationTimeout is not { } authenticationTimeout
            || authenticationTimeout <= connectionParams.ConnectTimeout)
        {
            await connect(cancellationToken).ConfigureAwait(false);
            return;
        }

        using CancellationTokenSource transportBound =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        EventHandler<HostKeyEventArgs> disarm = (_, _) =>
        {
            try
            {
                transportBound.CancelAfter(Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // The connect already returned; nothing is left to bound.
            }
        };
        client.HostKeyReceived += disarm;
        try
        {
            transportBound.CancelAfter(connectionParams.ConnectTimeout);
            await connect(transportBound.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && transportBound.IsCancellationRequested
            && !HostKeyRejectionFinder.TryFind(ex, out _))
        {
            throw new SshOperationTimeoutException(
                string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    TransportTimeoutMessage,
                    (int)connectionParams.ConnectTimeout.TotalMilliseconds),
                ex);
        }
        finally
        {
            client.HostKeyReceived -= disarm;
        }
    }

    /// <summary>
    /// Diagnostic message of the timeout raised by <see cref="ConnectWithTransportBoundAsync"/>;
    /// the user sees the localized network-timeout sentence, not this.
    /// </summary>
    private const string TransportTimeoutMessage =
        "The server did not present its host key within {0} ms.";

    internal static async Task<PinnedFingerprintVerifier> ResolvePresentedHostKeyAsync(
        string verificationHost,
        int verificationPort,
        HostKeyPresentation presentation,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken cancellationToken = default,
        bool isViaGateway = false)
    {
        ArgumentNullException.ThrowIfNull(verificationHost);
        ArgumentNullException.ThrowIfNull(presentation);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (hostKeyStore.IsRevoked(verificationHost, verificationPort, presentation.Fingerprint))
        {
            throw new HostKeyRejectedException(
                verificationHost,
                verificationPort,
                presentation.Algorithm,
                presentation.Fingerprint,
                storedFingerprint: null,
                HostKeyRejectionReason.Revoked);
        }

        HostCertificateRules certificateRules = HostCertificateRules.FromStore(hostKeyStore);
        byte[]? certificate = HostCertificateRules.CertificateOf(presentation.CertificateBlob, presentation.HostKey);
        HostCertificateDecision certificateDecision = certificate is null
            ? HostCertificateDecision.PlainKeyDecides
            : certificateRules.Evaluate(certificate, presentation.HostKey, verificationHost, verificationPort);
        if (certificateDecision is HostCertificateDecision.Revoked or HostCertificateDecision.Invalid)
        {
            throw new HostKeyRejectedException(
                verificationHost,
                verificationPort,
                presentation.Algorithm,
                presentation.Fingerprint,
                storedFingerprint: null,
                ReasonFor(certificateDecision));
        }

        // Every pin handed out keeps the rules: the certificate presented on the pinned connect
        // need not be the one the probe saw.
        PinnedFingerprintVerifier PinFor(string fingerprint, byte[]? blob = null)
            => new(verificationHost, verificationPort, fingerprint, blob)
            {
                CertificateRules = certificateRules,
            };

        if (certificateDecision == HostCertificateDecision.Trusted)
        {
            return PinFor(presentation.Fingerprint, certificate);
        }

        var trustService = new HostKeyTrustService(hostKeyStore);
        var result = trustService.Verify(
            verificationHost,
            verificationPort,
            presentation.Fingerprint,
            presentation.Algorithm);
        if (!result.FirstUse && result.Trusted)
        {
            return PinFor(result.Fingerprint);
        }

        bool isNewAlgorithm = result.IsNewAlgorithm && result.StoredFingerprint is not null;
        var decision = isNewAlgorithm
            ? await verifier.VerifyNewAlgorithmAsync(
                    verificationHost,
                    verificationPort,
                    presentation.Algorithm,
                    result.Fingerprint,
                    result.KnownAlgorithms!,
                    result.StoredFingerprint!,
                    presentation.HostKey,
                    isViaGateway,
                    cancellationToken)
                .ConfigureAwait(false)
            : await verifier.VerifyAsync(
                    verificationHost,
                    verificationPort,
                    presentation.Algorithm,
                    result.Fingerprint,
                    result.StoredFingerprint,
                    presentation.HostKey,
                    isViaGateway,
                    cancellationToken)
                .ConfigureAwait(false);

        if (decision == HostKeyDecision.Accept && isNewAlgorithm)
        {
            // Adds the key beside the stored ones; never the replace-and-forget path of Trust().
            if (!trustService.TrustNewAlgorithm(
                    verificationHost,
                    verificationPort,
                    result.Fingerprint,
                    presentation.Algorithm,
                    HostKeySource.UserConfirmed,
                    Convert.ToBase64String(presentation.HostKey)))
            {
                // The type was added meanwhile (or the store changed): trust only what a fresh
                // verdict still accepts.
                var recheck = trustService.Verify(
                    verificationHost,
                    verificationPort,
                    result.Fingerprint,
                    presentation.Algorithm);
                if (!recheck.Trusted || recheck.FirstUse)
                {
                    throw new HostKeyRejectedException(
                        verificationHost,
                        verificationPort,
                        presentation.Algorithm,
                        result.Fingerprint,
                        storedFingerprint: null,
                        HostKeyRejectionReason.UserRejected);
                }
            }

            return PinFor(result.Fingerprint);
        }

        if (decision == HostKeyDecision.Accept)
        {
            trustService.Trust(
                verificationHost,
                verificationPort,
                result.Fingerprint,
                presentation.Algorithm,
                HostKeySource.UserConfirmed,
                Convert.ToBase64String(presentation.HostKey));
            return PinFor(result.Fingerprint);
        }

        if (decision == HostKeyDecision.TrustOnce)
        {
            trustService.TrustForSession(
                verificationHost,
                verificationPort,
                result.Fingerprint,
                presentation.Algorithm,
                Convert.ToBase64String(presentation.HostKey));
            return PinFor(result.Fingerprint);
        }

        // Declining to add a new key type is a refusal, not a changed key.
        throw new HostKeyRejectedException(
            verificationHost,
            verificationPort,
            presentation.Algorithm,
            result.Fingerprint,
            result.StoredFingerprint,
            isNewAlgorithm ? HostKeyRejectionReason.UserRejected : null);
    }

    internal static HostKeyPinEvaluation EvaluatePinnedHostKey(
        string host,
        int port,
        string? hostKeyName,
        byte[] hostKey,
        PinnedFingerprintVerifier verifier,
        byte[]? certificateBlob = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(hostKey);
        ArgumentNullException.ThrowIfNull(verifier);

        var fingerprint = HostKeyStore.ComputeFingerprint(hostKey);
        var trusted = verifier.Matches(host, port, fingerprint);
        HostKeyRejectionReason? rejection = null;
        byte[]? certificate = HostCertificateRules.CertificateOf(certificateBlob, hostKey);
        if (certificate is not null)
        {
            HostCertificateDecision decision = verifier.CertificateRules?.Evaluate(certificate, hostKey, host, port)
                ?? HostCertificateDecision.Invalid;
            if (decision is HostCertificateDecision.Revoked or HostCertificateDecision.Invalid)
            {
                trusted = false;
                rejection = ReasonFor(decision);
            }
            else if (decision == HostCertificateDecision.Trusted)
            {
                // The authority vouches for this key on this host, pinned or not.
                trusted = verifier.Port == port && string.Equals(verifier.Host, host, StringComparison.Ordinal);
            }
        }

        return new HostKeyPinEvaluation(
            trusted,
            ExtractKeyAlgorithm(hostKeyName, hostKey),
            fingerprint,
            rejection);
    }

    private static HostKeyRejectionReason ReasonFor(HostCertificateDecision refusal)
        => refusal == HostCertificateDecision.Revoked
            ? HostKeyRejectionReason.Revoked
            : HostKeyRejectionReason.CertificateInvalid;

    internal sealed record HostKeyPinEvaluation(
        bool Trusted,
        string Algorithm,
        string Fingerprint,
        HostKeyRejectionReason? Rejection = null);

    internal static string ExtractKeyAlgorithm(string? hostKeyName, byte[] hostKey)
    {
        if (!string.IsNullOrWhiteSpace(hostKeyName))
        {
            // A certificate name says how the key was certified, not what type it is, and a pin
            // is filed under the key type.
            return OpenSshHostKeyTypes.IsCertificateAlgorithm(hostKeyName)
                ? OpenSshHostKeyTypes.ResolvePinnedKeyType(hostKey) ?? "unknown"
                : hostKeyName;
        }

        if (hostKey.Length < sizeof(uint))
        {
            return "unknown";
        }

        var nameLength = BinaryPrimitives.ReadUInt32BigEndian(hostKey);
        if (nameLength == 0 || nameLength > hostKey.Length - sizeof(uint))
        {
            return "unknown";
        }

        try
        {
            return Encoding.ASCII.GetString(hostKey, sizeof(uint), (int)nameLength);
        }
        catch (DecoderFallbackException)
        {
            return "unknown";
        }
    }

    /// <summary>
    /// Determines whether plink.exe is required for features SSH.NET cannot provide.
    /// </summary>
    public static bool RequiresPlinkFallback(SshConnectionParams connectionParams)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);

        return connectionParams.AgentForwarding
            && SshAgentRegistry.CreateDefault(connectionParams.SshAgentPreference)
                .HasPlinkCompatibleAgent();
    }

    private static List<AuthenticationMethod> BuildAuthMethods(
        SshConnectionParams connectionParams,
        SshAgentRegistry agentRegistry) =>
        BuildAuthMethods(connectionParams, agentRegistry, ownedResources: null);

    private static List<AuthenticationMethod> BuildAuthMethods(
        SshConnectionParams connectionParams,
        SshAgentRegistry agentRegistry,
        ICollection<IDisposable>? ownedResources)
    {
        // A session that names one agent key is refused here, before any method is built or any
        // key file is read, so a configured password or key file cannot let the connection
        // proceed without the key the session asked for. Nothing below catches this exception.
        // Once built, that one key is declined like any other: the user may refuse to let it sign,
        // and the connection then moves on to any method of the profile that has not run yet and
        // that the server still accepts (the agent method is added last, so usually there is none).
        ISshAgentKey? chosenAgentKey = ResolveChosenAgentKey(connectionParams, agentRegistry);

        var methods = new List<AuthenticationMethod>();
        var recorder = new SshAuthenticationRecorder();

        // Private key authentication (with optional passphrase)
        ExceptionDispatchInfo? skippedKey = null;
        if (!string.IsNullOrWhiteSpace(connectionParams.KeyPath))
        {
            skippedKey = AddPrivateKeyMethod(methods, connectionParams, ownedResources, recorder);
        }

        // Password authentication.
        // Two methods are registered in sequence so SSH.NET tries them in order:
        //   1. "password" (RFC 4252 §8): supported by most servers.
        //   2. "keyboard-interactive" (RFC 4256): required when PasswordAuthentication is
        //      disabled server-side but KbdInteractiveAuthentication is enabled (common on
        //      hardened Linux). SSH.NET tries the next method automatically on rejection.
        if (!string.IsNullOrEmpty(connectionParams.Password))
        {
            AddPasswordMethods(methods, connectionParams, recorder);
        }
        else if (connectionParams.KeyboardInteractiveResponder is not null)
        {
            AddKeyboardInteractiveMethod(methods, connectionParams, recorder);
        }

        // The methods that run before the agent's are the ones a declined agent key can still
        // fall back to: the agent method asks the recorder whether any of them is left.
        foreach (AuthenticationMethod method in methods)
        {
            recorder.Track(method);
        }

        // SSH agent key authentication. Always add agent keys as supplementary
        // auth methods when available (unless explicitly disabled, e.g. isolated key-rotation verification),
        // so SSH.NET can fall back to an agent if key file or password auth is rejected.
        if (!connectionParams.DisableAgentAuthentication)
        {
            var declineLedger = new SshAgentDeclineLedger(connectionParams.AgentSigning);
            var agentMethod = chosenAgentKey is not null
                ? new SshAgentAuthenticationMethod(
                    connectionParams.Username,
                    SshAgentAlgorithmSource.BuildSources(
                        [chosenAgentKey],
                        onSigned: connectionParams.OnAgentSigned,
                        onBeforeSign: connectionParams.OnBeforeAgentSign,
                        confirmSign: connectionParams.ConfirmAgentSign,
                        targetHost: connectionParams.HostKeyVerificationHost,
                        targetPort: connectionParams.HostKeyVerificationPort,
                        declineLedger: declineLedger),
                    declineLedger,
                    recorder,
                    connectionParams.HostKeyVerificationHost,
                    connectionParams.HostKeyVerificationPort)
                : TryCreateAgentAuth(
                    connectionParams.Username,
                    agentRegistry,
                    connectionParams.HostKeyVerificationHost,
                    connectionParams.HostKeyVerificationPort,
                    connectionParams.OnBeforeAgentSign,
                    connectionParams.ConfirmAgentSign,
                    declineLedger,
                    recorder,
                    connectionParams.OnAgentSigned);
            if (agentMethod is not null)
            {
                methods.Add(agentMethod);
            }
        }

        // Decided once every other method is in: an inherited key is skipped only if one of them is left.
        if (skippedKey is not null)
        {
            if (methods.Count == 0)
            {
                skippedKey.Throw();
            }

            Exception loadFailure = skippedKey.SourceException;
            Core.Logging.FileLogger.Warn(
                $"SSH: the inherited key could not be loaded and is skipped for {Core.Logging.LogIdentity.Profile(connectionParams.ProfileId)} ({loadFailure.GetType().Name} HResult=0x{loadFailure.HResult:X8}).");
        }

        // Fallback: if still no auth method, add NoneAuthenticationMethod.
        if (methods.Count == 0)
        {
            methods.Add(new NoneAuthenticationMethod(connectionParams.Username));
        }

        return methods;
    }

    /// <summary>
    /// Resolves the agent key a session names, or returns null when it names none.
    /// </summary>
    /// <exception cref="SshAgentKeyNotLoadedException">
    /// The fingerprint is malformed, or no reachable agent holds the key. There is no fallback.
    /// </exception>
    private static ISshAgentKey? ResolveChosenAgentKey(
        SshConnectionParams connectionParams,
        SshAgentRegistry agentRegistry)
    {
        string? fingerprint = connectionParams.AgentKeyFingerprint;
        if (fingerprint is null)
        {
            return null;
        }

        ArgumentNullException.ThrowIfNull(agentRegistry);

        SshAgentIdentityMatch? match = SshAgentKeyFingerprints.IsWellFormed(fingerprint)
            ? agentRegistry.FindIdentity(fingerprint)
            : null;
        if (match is null)
        {
            Core.Logging.FileLogger.Warn(
                "The chosen SSH agent key is not loaded; connection refused.");
            throw new SshAgentKeyNotLoadedException(fingerprint);
        }

        Core.Logging.FileLogger.Info($"SSH agent {match.AgentName}: offering only the chosen key");
        return match.Key;
    }

    private static string? ResolveKeyPassphrase(SshConnectionParams connectionParams)
    {
        if (!string.IsNullOrEmpty(connectionParams.KeyPassphrase))
        {
            return connectionParams.KeyPassphrase;
        }

        if (connectionParams.UseLegacyPasswordAsKeyPassphrase
            && !string.IsNullOrEmpty(connectionParams.Password)
            && !string.IsNullOrWhiteSpace(connectionParams.KeyPath))
        {
            // The profile's short id, never its display name or the host (see LogIdentity).
            Core.Logging.FileLogger.Info(
                $"Legacy credential mapping for {Core.Logging.LogIdentity.Profile(connectionParams.ProfileId)} - configure KeyPassphrase explicitly.");
            return connectionParams.Password;
        }

        return null;
    }

    /// <summary>
    /// Resolves the OpenSSH user certificate path for <paramref name="keyPath"/>: uses an explicit
    /// path when configured, otherwise auto-discovers a sibling <c>{keyPath}-cert.pub</c> file.
    /// </summary>
    internal static string? ResolveUserCertificatePath(string keyPath, string? explicitCertificatePath)
    {
        if (!string.IsNullOrWhiteSpace(explicitCertificatePath))
        {
            return explicitCertificatePath.Trim();
        }

        if (string.IsNullOrWhiteSpace(keyPath))
        {
            return null;
        }

        var autoCertPath = keyPath + "-cert.pub";
        return File.Exists(autoCertPath) ? autoCertPath : null;
    }

    // Returns the load failure of an inherited key, for the caller to drop or raise.
    private static ExceptionDispatchInfo? AddPrivateKeyMethod(
        ICollection<AuthenticationMethod> methods,
        SshConnectionParams connectionParams,
        ICollection<IDisposable>? ownedResources,
        SshAuthenticationRecorder recorder)
    {
        var keyPath = connectionParams.KeyPath
            ?? throw new InvalidOperationException("KeyPath is required for private key authentication.");

        PrivateKeyFile? keyFile = null;
        try
        {
            var keyPassphrase = ResolveKeyPassphrase(connectionParams);
            var certPath = ResolveUserCertificatePath(keyPath, connectionParams.CertificatePath);
            if (!string.IsNullOrWhiteSpace(certPath))
            {
                keyFile = new PrivateKeyFile(keyPath, keyPassphrase, certPath);
                Core.Logging.FileLogger.Info(
                    "SSH user certificate attached");
            }
            else
            {
                keyFile = string.IsNullOrEmpty(keyPassphrase)
                    ? new PrivateKeyFile(keyPath)
                    : new PrivateKeyFile(keyPath, keyPassphrase);
            }

            methods.Add(new ObservedPrivateKeyAuthenticationMethod(connectionParams.Username, keyFile, recorder));
            ownedResources?.Add(keyFile);
            keyFile = null;
        }
        catch (Exception ex) when (CanFallBackToPasswordAfterKeyLoadFailure(ex, connectionParams))
        {
            keyFile?.Dispose();
            Core.Logging.FileLogger.Warn(
                $"SSH key file could not be loaded; trying password fallback ({ex.GetType().Name} HResult=0x{ex.HResult:X8}).");
        }
        // Any way a key fails to load: the parsers behind it throw types of their own, outside SSH.NET's.
        catch (Exception ex) when (connectionParams.KeyIsInherited
            && ex is not (OperationCanceledException or OutOfMemoryException))
        {
            keyFile?.Dispose();
            return ExceptionDispatchInfo.Capture(ex);
        }
        catch
        {
            keyFile?.Dispose();
            throw;
        }

        return null;
    }

    private static bool CanFallBackToPasswordAfterKeyLoadFailure(
        Exception ex,
        SshConnectionParams connectionParams)
    {
        if (string.IsNullOrEmpty(connectionParams.Password))
        {
            return false;
        }

        // Only a passphrase GUESSED from the legacy password mapping may be
        // abandoned in favour of that same password: the guess was never a
        // statement about the key. A passphrase the profile states explicitly
        // is one, and a key that refuses it must be reported as such; falling
        // back would drop the key silently and let the next refusal be
        // classified as a rejected key that was never offered.
        if (!connectionParams.UseLegacyPasswordAsKeyPassphrase
            || !string.IsNullOrEmpty(connectionParams.KeyPassphrase))
        {
            return false;
        }

        // SSH.NET raises typed passphrase/key parsing exceptions before it can
        // attempt later auth methods. When the legacy password fallback exists,
        // keep building the connection so password auth can still proceed.
        return ex is SshPassPhraseNullOrEmptyException
            or SshException
            or FormatException
            or ArgumentException;
    }

    private static void AddPasswordMethods(
        ICollection<AuthenticationMethod> methods,
        SshConnectionParams connectionParams,
        SshAuthenticationRecorder recorder)
    {
        string username = connectionParams.Username;
        string password = connectionParams.Password!;
        methods.Add(new ObservedPasswordAuthenticationMethod(
            username, password, connectionParams.KeyboardInteractive, recorder));

        AddKeyboardInteractiveMethod(methods, connectionParams, recorder);
    }

    private static void AddKeyboardInteractiveMethod(
        ICollection<AuthenticationMethod> methods,
        SshConnectionParams connectionParams,
        SshAuthenticationRecorder recorder)
    {
        string capturedPassword = connectionParams.Password ?? string.Empty;
        KeyboardInteractiveObservation observation = connectionParams.KeyboardInteractive;
        observation.Reset();
        ObservedKeyboardInteractiveAuthenticationMethod kbdInteractive = new(connectionParams.Username, recorder);
        kbdInteractive.AuthenticationPrompt += (_, e) =>
            AnswerKeyboardInteractivePrompts(
                e.Prompts, capturedPassword, observation, connectionParams.KeyboardInteractiveResponder);
        methods.Add(kbdInteractive);
    }

    /// <summary>
    /// Answers an authentication round. A supplied responder handles questions that cannot
    /// use the stored password; callers without a responder retain the legacy single-question
    /// password mapping. The stored password is spent at most once per connection attempt.
    /// A null interactive response cancels the exchange before any response packet is sent.
    /// </summary>
    internal static void AnswerKeyboardInteractivePrompts(
        IReadOnlyList<AuthenticationPrompt> prompts,
        string password,
        KeyboardInteractiveObservation observation,
        Func<string, string?>? responder = null)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(observation);

        bool single = prompts.Count == 1;
        foreach (AuthenticationPrompt prompt in prompts)
        {
            // Interactive callers can ask the user about ambiguous wording instead of
            // spending a stored password on a first-round verification-code challenge.
            // A prompt that names a one-time code is never a password, even when its wording
            // contains the word (pam_oath: "One-time password (OATH) for `user':").
            bool asksForThePassword = !LooksLikeOneTimeCodePrompt(prompt.Request)
                && ((responder is null && single) || LooksLikePasswordPrompt(prompt.Request));
            if (asksForThePassword && !string.IsNullOrEmpty(password) && observation.TryTakePasswordAnswer())
            {
                prompt.Response = password;
            }
            else if (responder is not null)
            {
                string? response = responder(prompt.Request);
                if (response is null)
                {
                    throw new KeyboardInteractiveCancelledException();
                }

                observation.RecordInteractiveAnswer();
                prompt.Response = response;
            }
            else
            {
                prompt.Response = string.Empty;
                observation.RecordUnanswered(prompt.Request);
            }
        }
    }

    /// <summary>
    /// Records what the "password" method's attempt means for the keyboard-interactive rounds
    /// that follow it in the same connection attempt.
    /// </summary>
    internal static void RecordPasswordMethodOutcome(
        AuthenticationResult result,
        KeyboardInteractiveObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);

        // A partial success means the server took the password as one factor and wants
        // another. That factor must not be answered with the same secret: it would reach an
        // OTP backend and spend one of its attempts. An outright refusal leaves the fallback
        // untouched: a server with PasswordAuthentication off still asks the same password
        // through keyboard-interactive.
        if (result == AuthenticationResult.PartialSuccess)
        {
            observation.MarkPasswordSpent();
        }
    }

    /// <summary>
    /// The SSH.NET password method, reporting its outcome to the connection attempt's
    /// keyboard-interactive observation.
    /// </summary>
    internal sealed class ObservedPasswordAuthenticationMethod : PasswordAuthenticationMethod
    {
        private readonly KeyboardInteractiveObservation _observation;
        private readonly SshAuthenticationRecorder? _recorder;

        public ObservedPasswordAuthenticationMethod(
            string username,
            string password,
            KeyboardInteractiveObservation observation,
            SshAuthenticationRecorder? recorder = null)
            : base(username, password)
        {
            _observation = observation ?? throw new ArgumentNullException(nameof(observation));
            _recorder = recorder;
        }

        public override AuthenticationResult Authenticate(Session session)
        {
            _recorder?.MarkInvoked(this);
            AuthenticationResult result = base.Authenticate(session);
            RecordPasswordMethodOutcome(result, _observation);
            if (result != AuthenticationResult.Success)
            {
                _recorder?.RecordAllowed(AllowedAuthentications);
            }

            return result;
        }
    }

    /// <summary>
    /// The SSH.NET key file method, reporting the server's answer to the connection's recorder
    /// so the agent method knows what the server still accepts.
    /// </summary>
    internal sealed class ObservedPrivateKeyAuthenticationMethod : PrivateKeyAuthenticationMethod
    {
        private readonly SshAuthenticationRecorder _recorder;

        public ObservedPrivateKeyAuthenticationMethod(
            string username,
            PrivateKeyFile keyFile,
            SshAuthenticationRecorder recorder)
            : base(username, keyFile)
        {
            _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        }

        public override AuthenticationResult Authenticate(Session session)
        {
            _recorder.MarkInvoked(this);
            AuthenticationResult result = base.Authenticate(session);
            if (result != AuthenticationResult.Success)
            {
                _recorder.RecordAllowed(AllowedAuthentications);
            }

            return result;
        }
    }

    /// <summary>
    /// The SSH.NET keyboard-interactive method, reporting the server's answer to the
    /// connection's recorder so the agent method knows what the server still accepts.
    /// </summary>
    internal sealed class ObservedKeyboardInteractiveAuthenticationMethod : KeyboardInteractiveAuthenticationMethod
    {
        private readonly SshAuthenticationRecorder _recorder;

        public ObservedKeyboardInteractiveAuthenticationMethod(
            string username,
            SshAuthenticationRecorder recorder)
            : base(username)
        {
            _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        }

        public override AuthenticationResult Authenticate(Session session)
        {
            _recorder.MarkInvoked(this);
            AuthenticationResult result = base.Authenticate(session);
            if (result != AuthenticationResult.Success)
            {
                _recorder.RecordAllowed(AllowedAuthentications);
            }

            return result;
        }
    }

    private static readonly string[] PasswordPromptMarkers =
    [
        "password",
        "passphrase",
        "mot de passe",
        "passwort",
        "contrase"
    ];

    /// <summary>
    /// Wording that names a one-time code, in the languages the password markers cover. Matched
    /// as whole words, so an account or host name containing one of them is not claimed.
    /// </summary>
    private static readonly Regex OneTimeCodePromptPattern = new(
        @"\b(one[- ]time|otp|verification code|token|passcode|usage unique|code de v[ée]rification|"
        + @"einmal\w*|best[äa]tigungscode|verifizierungscode|un solo uso|c[óo]digo de verificaci[óo]n)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(OneTimeCodeMatchTimeoutMilliseconds));

    /// <summary>Bound on one prompt match; prompts are short, server-controlled text.</summary>
    private const int OneTimeCodeMatchTimeoutMilliseconds = 100;

    private static bool LooksLikeOneTimeCodePrompt(string? request)
    {
        if (string.IsNullOrWhiteSpace(request))
        {
            return false;
        }

        try
        {
            return OneTimeCodePromptPattern.IsMatch(request);
        }
        catch (RegexMatchTimeoutException)
        {
            // Unreadable wording is not a password prompt: asking or leaving it unanswered
            // costs one refusal, sending the secret to the wrong factor cannot be undone.
            return true;
        }
    }

    private static bool LooksLikePasswordPrompt(string? request)
    {
        if (string.IsNullOrWhiteSpace(request))
        {
            return true;
        }

        foreach (string marker in PasswordPromptMarkers)
        {
            if (request.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Attempts to create an SSH-agent authentication method.
    /// Returns null if no configured agent is available or no keys are loaded.
    /// </summary>
    private static AuthenticationMethod? TryCreateAgentAuth(
        string username,
        SshAgentRegistry agentRegistry,
        string? targetHost = null,
        int targetPort = 0,
        Action<ISshAgentKey>? onBeforeSign = null,
        Func<ISshAgentKey, bool>? confirmSign = null,
        SshAgentDeclineLedger? declineLedger = null,
        SshAuthenticationRecorder? recorder = null,
        Action<ISshAgentKey>? onAgentSigned = null)
    {
        ArgumentNullException.ThrowIfNull(agentRegistry);
        declineLedger ??= new SshAgentDeclineLedger();
        recorder ??= new SshAuthenticationRecorder();

        foreach (var agent in agentRegistry.GetAvailableAgents())
        {
            try
            {
                var keys = agent.GetIdentities();

                if (keys.Count == 0)
                {
                    Heimdall.Core.Logging.FileLogger.Info($"SSH agent {agent.Name}: no keys loaded");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(targetHost) && targetPort > 0)
                {
                    keys = SshAgentKeyMemory.Default.Prioritize(targetHost, targetPort, keys);
                }

                Heimdall.Core.Logging.FileLogger.Info(
                    $"SSH agent {agent.Name}: using {keys.Count} key(s): {string.Join(", ", keys.Select(k => k.KeyType))}");

                Action<ISshAgentKey>? onSigned = !string.IsNullOrWhiteSpace(targetHost) && targetPort > 0
                    ? signedKey => SshAgentKeyMemory.Default.Remember(
                        targetHost,
                        targetPort,
                        SshAgentKeyFingerprints.Compute(signedKey.PublicKeyBlob))
                    : null;
                onSigned += onAgentSigned;

                // Algorithm-major order: a refused key costs one attempt per pass, not
                // three in a row, so a server that counts attempts reaches the later keys.
                var keySources = SshAgentAlgorithmSource.BuildSources(
                    keys,
                    onSigned,
                    onBeforeSign,
                    confirmSign,
                    targetHost,
                    targetPort > 0 ? targetPort : 22,
                    declineLedger);

                return new SshAgentAuthenticationMethod(
                    username,
                    keySources,
                    declineLedger,
                    recorder,
                    targetHost ?? string.Empty,
                    targetPort > 0 ? targetPort : 22);
            }
            catch (Exception ex)
            {
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"SSH agent {agent.Name}: auth setup failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }

        return null;
    }

    private static void DisposeOwnedResources(IEnumerable<IDisposable> resources)
    {
        foreach (var resource in resources)
        {
            try
            {
                resource.Dispose();
            }
            catch (Exception ex)
            {
                Core.Logging.FileLogger.Debug($"SSH authentication resource cleanup suppressed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }
    }

    private sealed class OwnedConnectionInfo : IDisposable
    {
        private readonly IReadOnlyList<IDisposable> _ownedResources;
        private int _disposed;

        public OwnedConnectionInfo(ConnectionInfo connectionInfo, IReadOnlyList<IDisposable> ownedResources)
        {
            ConnectionInfo = connectionInfo ?? throw new ArgumentNullException(nameof(connectionInfo));
            _ownedResources = ownedResources ?? throw new ArgumentNullException(nameof(ownedResources));
        }

        public ConnectionInfo ConnectionInfo { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            DisposeOwnedResources(_ownedResources);
        }
    }

    private sealed class OwnedSshClient : SshClient
    {
        private OwnedConnectionInfo? _ownedConnectionInfo;
        private IDisposable? _parentRoute;

        public OwnedSshClient(OwnedConnectionInfo ownedConnectionInfo, IDisposable? parentRoute = null)
            : base((ownedConnectionInfo ?? throw new ArgumentNullException(nameof(ownedConnectionInfo))).ConnectionInfo)
        {
            _ownedConnectionInfo = ownedConnectionInfo;
            _parentRoute = parentRoute;
        }

        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                if (disposing)
                {
                    Interlocked.Exchange(ref _ownedConnectionInfo, null)?.Dispose();
                    Interlocked.Exchange(ref _parentRoute, null)?.Dispose();
                }
            }
        }
    }

    private sealed class OwnedSftpClient : SftpClient
    {
        private OwnedConnectionInfo? _ownedConnectionInfo;

        public OwnedSftpClient(OwnedConnectionInfo ownedConnectionInfo)
            : base((ownedConnectionInfo ?? throw new ArgumentNullException(nameof(ownedConnectionInfo))).ConnectionInfo)
        {
            _ownedConnectionInfo = ownedConnectionInfo;
        }

        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                if (disposing)
                {
                    Interlocked.Exchange(ref _ownedConnectionInfo, null)?.Dispose();
                }
            }
        }
    }
}
