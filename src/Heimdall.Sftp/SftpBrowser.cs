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

using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace Heimdall.Sftp;

/// <summary>
/// SFTP browser backed by SSH.NET's native <see cref="SftpClient"/>.
/// Provides async file operations with progress reporting and cancellation support.
/// </summary>
/// <remarks>
/// Operations wrap blocking SSH.NET calls in <see cref="Task.Run"/>. The
/// <see cref="CancellationToken"/> is honoured at operation boundaries and by
/// cancellation-aware file streams during transfers.
/// </remarks>
public sealed class SftpBrowser
    : IRemoteBrowser, IRemoteNoClobberPublisher, IRemoteNoClobberCapability, IRemoteListingWithRefusals,
        IRemoteDeleteScopeCapability, IRemoteUploadScopeCapability, IRemoteCopiedTreeDeleter, IRemoteCopiedTreeDeleteCapability
{
    /// <inheritdoc/>
    /// <remarks>
    /// SFTP carries the capability because it has an exclusive publish: a temporary reserved with
    /// <c>CREAT|EXCL</c> and a hard link that fails when the destination name exists.
    /// </remarks>
    public IRemoteNoClobberPublisher? NoClobberPublisher => this;

    /// <inheritdoc/>
    public async Task PublishFileIfAbsentAsync(
        string localPath,
        string remotePath,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        // Resolved once, before a temporary path is chosen let alone created, and then carried through
        // to the commit. Without an exclusive publish nothing may reach the server: a staging file
        // written and abandoned would be a mutation performed for an operation that was never going to
        // be allowed to complete. Resolving again at commit time would defeat the check, because the
        // context can be dropped by a disconnect in between.
        ISftpExecCommandRunner runner = ResolveNoClobberExecRunner(remotePath);

        await UploadFileAsync(
            localPath,
            remotePath,
            UploadCommitMode.PublishByExclusiveLink,
            ct,
            runner).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task CreateDirectoryExclusiveAsync(string remotePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        ISftpExecCommandRunner runner = ResolveNoClobberExecRunner(remotePath);
        string command = ServerSideNoClobberPublishCommand.BuildDirectoryReservation(remotePath);

        using CancellationTokenSource commandCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        commandCts.CancelAfter(ServerSideCopyCommandTimeout);

        SftpExecResult result;
        try
        {
            result = await runner.ExecuteAsync(command, commandCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HostKeyRejectedException hostKeyRejected)
        {
            ct.ThrowIfCancellationRequested();

            string refusal = DescribeHostKeyRefusal(hostKeyRejected);
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpBrowser] {refusal} on the no-clobber directory reservation exec channel; "
                + "refusing the reservation.");

            throw new RemoteNoClobberPublishUnavailableException(
                remotePath,
                $"the exec channel host key was refused: {refusal}",
                hostKeyRejected);
        }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshException
            or System.Net.Sockets.SocketException
            or IOException
            or TimeoutException
            or ObjectDisposedException
            or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();

            LogNoClobberFailure("no-clobber directory reservation", ex);

            throw new RemoteNoClobberPublishUnavailableException(
                remotePath,
                $"the reservation outcome could not be confirmed ({ex.GetType().Name})",
                ex);
        }

        if (result.ExitStatus == SuccessfulExitStatus)
        {
            return;
        }

        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            throw ClassifyFailedPublication(GetConnectedClient(), remotePath, result.ExitStatus, ct);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <summary>
    /// Publishes an exclusively-reserved temporary onto a destination that must not exist, by hard
    /// link, and classifies a failure as a collision or as an unavailable primitive.
    /// </summary>
    /// <remarks>
    /// The link is the authority. The destination probe that follows a non-zero status exists only to
    /// say <em>why</em> the link failed; it never authorises a publication, because a probe answers
    /// about the past and the link answers about now.
    /// <para>
    /// A cancellation stays a cancellation. The exec runner tears the SSH client down to cancel, which
    /// arrives as an <see cref="Renci.SshNet.Common.SshException"/> rather than an
    /// <see cref="OperationCanceledException"/>, so the caller's token is re-checked before anything is
    /// classified as a refusal.
    /// </para>
    /// <para>
    /// An ambiguous outcome, where the link may have succeeded but the answer was lost, is reported as
    /// unavailable rather than as success. A cut must not treat it as a completed transfer, and neither
    /// the destination nor the source is ever removed on this path.
    /// </para>
    /// </remarks>
    private async Task PublishByExclusiveLink(
        SftpClient client,
        ISftpExecCommandRunner runner,
        string stagingRemotePath,
        string remotePath,
        CancellationToken ct)
    {
        string command = ServerSideNoClobberPublishCommand.BuildFilePublish(
            stagingRemotePath,
            remotePath);

        using CancellationTokenSource commandCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        commandCts.CancelAfter(ServerSideCopyCommandTimeout);

        SftpExecResult result;
        try
        {
            result = await runner.ExecuteAsync(command, commandCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HostKeyRejectedException hostKeyRejected)
        {
            // Derives straight from Exception, so it escapes the transport filter below and would
            // otherwise leave this method raw. A mismatch on a freshly opened exec channel is a
            // security event and is logged as one, with host and protocol context only.
            ct.ThrowIfCancellationRequested();

            string refusal = DescribeHostKeyRefusal(hostKeyRejected);
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpBrowser] {refusal} on the no-clobber publish exec channel; "
                + "refusing the publication.");

            throw new RemoteNoClobberPublishUnavailableException(
                remotePath,
                $"the exec channel host key was refused: {refusal}",
                hostKeyRejected);
        }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshException
            or System.Net.Sockets.SocketException
            or IOException
            or TimeoutException
            or ObjectDisposedException
            or OperationCanceledException)
        {
            // The runner cancels by tearing the client down, which surfaces here rather than at the
            // cancellation filter above. Reconcile before classifying, or a cancel is reported as a
            // server that cannot publish safely.
            ct.ThrowIfCancellationRequested();

            LogNoClobberFailure("no-clobber file publication", ex);

            throw new RemoteNoClobberPublishUnavailableException(
                remotePath,
                $"the publish outcome could not be confirmed ({ex.GetType().Name})",
                ex);
        }

        if (result.ExitStatus == SuccessfulExitStatus)
        {
            return;
        }

        throw ClassifyFailedPublication(client, remotePath, result.ExitStatus, ct);
    }

    /// <summary>
    /// Turns a non-zero publish status into a collision or an unavailable-primitive refusal, and never
    /// into a success.
    /// </summary>
    /// <remarks>
    /// The probe is wrapped because it is itself remote work that can fail. A probe failure leaves the
    /// reason unknown, which is an unconfirmed outcome, not a collision and certainly not a success.
    /// </remarks>
    private Exception ClassifyFailedPublication(
        SftpClient client,
        string remotePath,
        int exitStatus,
        CancellationToken ct)
    {
        // A cancellation that arrived while the command was running must not be reported as a
        // collision: the caller withdrew, and nothing about the destination was established.
        ct.ThrowIfCancellationRequested();

        try
        {
            bool destinationExists = TryGetEntryWithoutFollowingTarget(client, remotePath) is not null;

            // Checked again after the probe returned. A cancellation concurrent with the probe would
            // otherwise be converted into a definite verdict about the destination.
            ct.ThrowIfCancellationRequested();

            return destinationExists
                ? new RemoteDestinationExistsException(remotePath)
                : new RemoteNoClobberPublishUnavailableException(
                    remotePath,
                    $"the publish command exited {exitStatus}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception probeFailure) when (probeFailure is Renci.SshNet.Common.SshException
            or System.Net.Sockets.SocketException
            or IOException
            or TimeoutException
            or ObjectDisposedException
            or OperationCanceledException)
        {
            // Only plausible remote failures. Catching everything would turn a NullReference or an
            // ArgumentException, which are defects in this code, into a network refusal and hide them.
            ct.ThrowIfCancellationRequested();

            LogNoClobberFailure(
                "no-clobber destination classification probe",
                probeFailure,
                $"Publish command exit status {exitStatus}.");

            return new RemoteNoClobberPublishUnavailableException(
                remotePath,
                $"the publish command exited {exitStatus} and the destination could not be examined "
                + $"({probeFailure.GetType().Name})",
                probeFailure);
        }
    }

    /// <summary>
    /// Returns the non-sensitive telemetry describing why an exec channel's host key was refused.
    /// </summary>
    /// <remarks>
    /// A mismatch and a refused first use are different events. Only a mismatch indicates a key that
    /// changed under us, which is the interception signal; a first-use rejection means trust was never
    /// established and nothing suggests an attacker. Neither message carries a fingerprint or any
    /// credential.
    /// </remarks>
    private static string DescribeHostKeyRefusal(HostKeyRejectedException hostKeyRejected)
        => hostKeyRejected.IsMismatch
            ? $"host-key mismatch (possible MITM) for SFTP {hostKeyRejected.Host}:{hostKeyRejected.Port}"
            : "host-key rejection: the key was not trusted on first use for SFTP "
                + $"{hostKeyRejected.Host}:{hostKeyRejected.Port}";

    /// <summary>
    /// Emits one warning for a remote failure on the no-clobber path.
    /// </summary>
    /// <remarks>
    /// Enough to locate the failure without disclosing anything about the payload: the operation, the
    /// exception type, the protocol, and its HResult. Never the remote path, a
    /// fingerprint, a credential, or file content.
    /// </remarks>
    /// <param name="operation">Short name of the failing step.</param>
    /// <param name="failure">Observed failure.</param>
    /// <param name="detail">Optional extra non-sensitive detail, such as an exit status.</param>
    private void LogNoClobberFailure(string operation, Exception failure, string? detail = null)
    {
        string suffix = detail is null ? string.Empty : $" {detail}";

        Heimdall.Core.Logging.FileLogger.Warn(
            $"[SftpBrowser] {operation} failed over SFTP "
            + $"({failure.GetType().Name}, HResult 0x{failure.HResult:X8}).{suffix}");
    }

    /// <summary>
    /// Resolves the pinned exec runner, refusing before any staging path is created when none exists.
    /// </summary>
    private ISftpExecCommandRunner ResolveNoClobberExecRunner(string remotePath)
    {
        ISftpExecCommandRunner? runner = _injectedExecCommandRunner;
        if (runner is not null)
        {
            return runner;
        }

        SshConnectionParams? connectionParams = _connectionParams;
        PinnedFingerprintVerifier? pinnedVerifier = _pinnedHostKeyVerifier;
        if (connectionParams is null || pinnedVerifier is null)
        {
            throw new RemoteNoClobberPublishUnavailableException(
                remotePath,
                "no pinned connection context was retained for an exec channel");
        }

        return CreateExecRunner(connectionParams, pinnedVerifier);
    }

    private ISftpExecCommandRunner CreateExecRunner(
        SshConnectionParams connectionParams,
        PinnedFingerprintVerifier pinnedVerifier)
    {
        ISftpExecCommandRunner fallback = new SshNetSftpExecCommandRunner(connectionParams, pinnedVerifier);
        Func<SshClient?>? sharedAccessor = Volatile.Read(ref _sharedSshClientAccessor);
        ISftpExecCommandRunner runner = sharedAccessor is not null
            ? new SharedSshClientExecCommandRunner(sharedAccessor, fallback)
            : fallback;

        // Every command built here goes through the account's login shell, whose quoting Heimdall
        // writes for POSIX and csh shells only: a fish login shell is refused before the command.
        return new LoginShellGuardedExecRunner(runner, _loginShellCheck);
    }

    /// <summary>
    /// Attaches a companion <see cref="SshClient"/> accessor so SFTP helper exec channels
    /// (server-side copy, no-clobber publish, recursive delete, metadata preflight) multiplex
    /// directly over the already-authenticated SSH session without extra handshakes or MFA prompts.
    /// </summary>
    public void AttachSharedSshClient(Func<SshClient?>? clientAccessor)
    {
        Volatile.Write(ref _sharedSshClientAccessor, clientAccessor);
    }

    /// <summary>
    /// Selects which commit the upload core performs.
    /// </summary>
    /// <remarks>
    /// Private on purpose: the commit strategy is chosen by this class alone, and no caller, inside or
    /// outside the assembly, may select one. The guard oracles reach the invalid pairs by reflecting
    /// over the upload core's own parameter type, so keeping this hidden costs them nothing.
    /// </remarks>
    private enum UploadCommitMode
    {
        ReplaceExisting,

        /// <summary>
        /// Publish by linking the exclusively-reserved temporary onto a destination that must not
        /// exist. Never routed through the replacing commit: the link is the only commit, and a
        /// rename is not a substitute for it.
        /// </summary>
        PublishByExclusiveLink,

        /// <summary>
        /// Publish an upload whose destination the caller's listing proved absent, with the SFTP
        /// version 3 rename, which refuses an existing name and needs no exec channel. Never routed
        /// through the replacing commit, and never used by the remote copy, whose stricter contract
        /// only the link satisfies.
        /// </summary>
        PublishByExclusiveRename,
    }

    private static readonly TimeSpan DefaultDisconnectLockTimeout = TimeSpan.FromMilliseconds(250);
    private const int SuccessfulExitStatus = 0;
    private const int CommandNotFoundExitStatus = 127;
    private const string RmDiagnosticPrefix = "rm: ";
    private const string PermissionDeniedLineSuffix = ": permission denied";

    private SftpClient? _client;
    private int _disposeState;
    private readonly SemaphoreSlim _clientLock = new(1, 1);

    /// <summary>The listings of the upload batch the current call belongs to, if any.</summary>
    private readonly AsyncLocal<RememberedListings<ISftpFile>?> _batchListings = new();
    private readonly TimeSpan _disconnectLockTimeout;
    private readonly ISftpExecCommandRunner? _injectedExecCommandRunner;

    // Connection context retained so short-lived SSH exec channels can be opened later for
    // server-side copy and recursive deletion, pinned to the SAME host key resolved at connect
    // time (fail-closed: no re-prompt, no auto-accept). Both are cleared on Disconnect alongside
    // the SFTP client.
    private SshConnectionParams? _connectionParams;
    private PinnedFingerprintVerifier? _pinnedHostKeyVerifier;
    private Func<SshClient?>? _sharedSshClientAccessor;

    // What the first exec command of this connection found out about the login shell; reset with the
    // connection context.
    private readonly LoginShellCheck _loginShellCheck = new();

    // Generous bound on a server-side cp; a server-local copy is fast, but a large tree may take a
    // while. Reaching the bound refuses the copy: an unproductive exec channel is not a reason to
    // publish the destination some other, unguaranteed way.
    private static readonly TimeSpan ServerSideCopyCommandTimeout = TimeSpan.FromMinutes(10);

    public SftpBrowser()
        : this(DefaultDisconnectLockTimeout, null)
    {
    }

    internal SftpBrowser(TimeSpan disconnectLockTimeout)
        : this(disconnectLockTimeout, null)
    {
    }

    internal SftpBrowser(ISftpExecCommandRunner execCommandRunner)
        : this(
            DefaultDisconnectLockTimeout,
            execCommandRunner ?? throw new ArgumentNullException(nameof(execCommandRunner)))
    {
    }

    private SftpBrowser(
        TimeSpan disconnectLockTimeout,
        ISftpExecCommandRunner? injectedExecCommandRunner)
    {
        if (disconnectLockTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(disconnectLockTimeout));
        }

        _disconnectLockTimeout = disconnectLockTimeout;
        _injectedExecCommandRunner = injectedExecCommandRunner;
    }

    /// <summary>Raised when the current working directory changes.</summary>
    public event Action<string>? DirectoryChanged;

    /// <summary>Raised during file transfers to report progress.</summary>
    public event Action<SftpTransferProgress>? TransferProgress;

    // SFTP uploads either commit atomically or are refused, so this browser raises no operation warning;
    // the event stays because IRemoteBrowser declares it and FtpBrowser does raise it.
#pragma warning disable CS0067
    /// <inheritdoc/>
    public event Action<RemoteOperationWarning>? OperationWarningRaised;
#pragma warning restore CS0067

    /// <summary>
    /// Raised when the connection is lost. The parameter contains an error
    /// message if the disconnection was unexpected, or null for a clean disconnect.
    /// </summary>
    public event Action<string?>? Disconnected;

    /// <summary>
    /// Raised when a security-relevant failure occurs. Fired in addition to <see cref="Disconnected"/>.
    /// </summary>
    public event Action<SshSessionSecurityEvent>? SecurityEventOccurred;

    /// <summary>Current remote working directory.</summary>
    public string CurrentDirectory { get; private set; } = "/";

    /// <summary>Whether the SFTP client is connected to the remote host.</summary>
    public bool IsConnected => Volatile.Read(ref _client)?.IsConnected ?? false;

    internal static PinnedFingerprintVerifier? TrySelectPinnedHostKeyVerifier(
        SshConnectionParams connectionParams,
        HostKeyStore hostKeyStore)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);

        var verifyHost = connectionParams.HostKeyVerificationHost;
        var verifyPort = connectionParams.HostKeyVerificationPort;

        if (connectionParams.PreResolvedHostKeyVerifier is { } preResolved
            && string.Equals(preResolved.Host, verifyHost, StringComparison.OrdinalIgnoreCase)
            && preResolved.Port == verifyPort
            && !string.IsNullOrEmpty(preResolved.Fingerprint)
            && !hostKeyStore.IsRevoked(verifyHost, verifyPort, preResolved.Fingerprint))
        {
            if (preResolved.HostKeyBlob is { Length: > 0 } certBlob
                && OpenSshCertificateParser.TryParseBlob(certBlob, out _))
            {
                var certStatus = OpenSshCertificateVerifier.VerifyHostCertificate(
                    certBlob,
                    verifyHost,
                    verifyPort,
                    hostKeyStore);
                if (certStatus != HostCertificateVerificationStatus.TrustedByCertAuthority)
                {
                    return null;
                }
            }

            return preResolved;
        }

        if (!connectionParams.SkipHostKeyProbeIfTrusted)
        {
            return null;
        }

        // Counted over every spelling of the host name (case, trailing dot, IPv6 spelling): two
        // spellings holding keys can disagree, and then only a full verification may decide.
        var hostPortKey = HostKeyHostName.CanonicalKey(verifyHost, verifyPort);
        var hasMultipleAlgorithms = hostKeyStore.GetAllAlgorithmEntries()
            .Count(item => string.Equals(
                HostKeyHostName.CanonicalKeyOfStored(item.HostPort),
                hostPortKey,
                StringComparison.Ordinal)) > 1;
        if (hasMultipleAlgorithms)
        {
            return null;
        }

        var candidate = hostKeyStore.GetSessionEntry(verifyHost, verifyPort)?.Fingerprint
            ?? hostKeyStore.GetEntry(verifyHost, verifyPort)?.Fingerprint;
        if (string.IsNullOrEmpty(candidate) || hostKeyStore.IsRevoked(verifyHost, verifyPort, candidate))
        {
            return null;
        }

        return new PinnedFingerprintVerifier(verifyHost, verifyPort, candidate)
        {
            CertificateRules = HostCertificateRules.FromStore(hostKeyStore),
        };
    }

    /// <summary>
    /// Connects to the remote host using the supplied SSH connection parameters.
    /// </summary>
    /// <param name="connectionParams">SSH connection parameters (host, credentials, etc.).</param>
    /// <param name="hostKeyStore">TOFU host key store for server verification.</param>
    /// <param name="hostKeyVerifier">Verifier used when a host key is unknown or changed.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="ObjectDisposedException">This instance has been disposed.</exception>
    /// <exception cref="InvalidOperationException">Already connected.</exception>
    public async Task ConnectAsync(
        SshConnectionParams connectionParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(hostKeyVerifier);

        if (Volatile.Read(ref _client)?.IsConnected == true)
        {
            throw new InvalidOperationException("SFTP browser is already connected.");
        }

        PinnedFingerprintVerifier pinnedVerifier = TrySelectPinnedHostKeyVerifier(connectionParams, hostKeyStore)
            ?? await SshConnectionFactory.ResolveHostKeyAsync(
                    connectionParams,
                    hostKeyStore,
                    hostKeyVerifier,
                    ct)
                .ConfigureAwait(false);

        var client = SshConnectionFactory.CreateSftpClient(connectionParams);
        if (connectionParams.KeepAliveIntervalSeconds is > 0)
        {
            client.KeepAliveInterval = TimeSpan.FromSeconds(connectionParams.KeepAliveIntervalSeconds.Value);
        }

        Volatile.Write(ref _client, client);

        SshConnectionFactory.AttachPinnedHostKeyVerification(
            client,
            connectionParams,
            pinnedVerifier);

        // Retain the resolved params + pinned verifier for later trusted SSH exec channels.
        _loginShellCheck.Reset();
        _connectionParams = connectionParams;
        _pinnedHostKeyVerifier = pinnedVerifier;

        client.ErrorOccurred += OnErrorOccurred;

        try
        {
            // Not Task.Run around the blocking Connect: SSH.NET assigns the session only
            // once the handshake has run, so a token cancelled meanwhile changed nothing
            // and the attempt ran on to the connect timeout. This helper is the SSH side's,
            // it observes the token through the handshake, and its cancellation oracle
            // lives with it in Heimdall.Ssh.Tests.
            await SshConnectionFactory.ConnectWithTransportBoundAsync(
                    client,
                    connectionParams,
                    token => SshConnectionFactory.ConnectWithCancellationAsync(client, token),
                    ct)
                .ConfigureAwait(false);
        }
        catch
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _client, null, client), client))
            {
                client.ErrorOccurred -= OnErrorOccurred;
                client.Dispose();
                DropConnectionContext();
            }

            throw;
        }

        CurrentDirectory = client.WorkingDirectory ?? "/";
        DirectoryChanged?.Invoke(CurrentDirectory);
    }

    /// <summary>
    /// Lists all entries in the specified directory, or the current directory if
    /// <paramref name="path"/> is null.
    /// </summary>
    /// <param name="path">Remote directory path, or null for the current directory.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A read-only list of file/directory entries (excluding "." and "..").</returns>
    public async Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(
        string? path = null,
        CancellationToken ct = default)
        => (await ListDirectoryWithRefusalsAsync(path, ct).ConfigureAwait(false)).Entries;

    /// <inheritdoc/>
    public async Task<RemoteListing> ListDirectoryWithRefusalsAsync(
        string? path = null,
        CancellationToken ct = default)
    {
        string targetPath = path ?? CurrentDirectory;

        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            var entries = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return client.ListDirectory(targetPath);
            }, ct).ConfigureAwait(false);

            var result = new List<SftpFileInfo>();
            int refused = 0;
            foreach (ISftpFile entry in entries)
            {
                if (entry.Name is "." or "..")
                {
                    continue;
                }

                // The server names the entry, and that name becomes a path every operation
                // trusts: delete, download, rename, copy, and the privileged fallbacks. A
                // name that is not a single clean segment is refused here, where the
                // untrusted value enters, rather than by each consumer separately.
                if (!IsListableEntryName(entry.Name))
                {
                    refused++;
                    continue;
                }

                result.Add(ToSftpFileInfo(entry));
            }

            if (refused > 0)
            {
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"[SftpBrowser] a directory listing skipped {refused} entries with an unsafe name");
            }

            return new RemoteListing(result, refused);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <summary>Returns the current remote working directory path.</summary>
    /// <param name="ct">Cancellation token.</param>
    public async Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default)
    {
        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            string dir = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return client.WorkingDirectory ?? "/";
            }, ct).ConfigureAwait(false);

            return dir;
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <summary>
    /// Reads the size and modification time of one remote file with a single attribute query.
    /// </summary>
    /// <param name="path">Remote path of the file.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The stamp, or null when the server reports no such file.</returns>
    public async Task<RemoteFileStamp?> GetFileStampAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    SftpFileAttributes attributes = client.GetAttributes(path);
                    return (RemoteFileStamp?)RemoteFileStamp.From(attributes.Size, attributes.LastWriteTimeUtc);
                }
                catch (Renci.SshNet.Common.SftpPathNotFoundException)
                {
                    return null;
                }
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <summary>
    /// Changes the current directory to <paramref name="path"/> and raises
    /// <see cref="DirectoryChanged"/>.
    /// </summary>
    /// <param name="path">Absolute or relative remote path.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task ChangeDirectoryAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string? changedDirectory = null;
        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                client.ChangeDirectory(path);
            }, ct).ConfigureAwait(false);

            CurrentDirectory = client.WorkingDirectory ?? "/";
            changedDirectory = CurrentDirectory;
        }
        finally
        {
            _clientLock.Release();
        }

        if (changedDirectory is not null)
        {
            DirectoryChanged?.Invoke(changedDirectory);
        }
    }

    /// <summary>
    /// Downloads a remote file to a local path, reporting progress via
    /// <see cref="TransferProgress"/>.
    /// </summary>
    /// <param name="remotePath">Full remote file path.</param>
    /// <param name="localPath">Local destination path.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task DownloadFileAsync(
        string remotePath,
        string localPath,
        CancellationToken ct = default)
        => DownloadFileAsync(remotePath, localPath, overwrite: true, ct);

    /// <inheritdoc/>
    public async Task DownloadFileAsync(string remotePath, string localPath, bool overwrite, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        string fileName = Path.GetFileName(remotePath);
        long totalBytes = 0;
        string tempPath = AtomicLocalFile.CreateTempPath(localPath);

        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            // Retrieve file size for progress reporting
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var attrs = client.GetAttributes(remotePath);
                totalBytes = attrs.Size;
            }, ct).ConfigureAwait(false);

            try
            {
                await using (var fileStream = new FileStream(
                    tempPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true))
                {
                    using CancellationAwareStream outputStream = new(fileStream, ct);

                    await Task.Run(() =>
                    {
                        ct.ThrowIfCancellationRequested();
                        client.DownloadFile(remotePath, outputStream, bytesTransferred =>
                        {
                            if (ct.IsCancellationRequested)
                            {
                                return;
                            }

                            TransferProgress?.Invoke(new SftpTransferProgress(
                                fileName,
                                (long)bytesTransferred,
                                totalBytes,
                                IsUpload: false));
                        });
                        ct.ThrowIfCancellationRequested();
                    }, ct).ConfigureAwait(false);
                }

                ct.ThrowIfCancellationRequested();
                AtomicLocalFile.Commit(tempPath, localPath, overwrite);
            }
            catch
            {
                AtomicLocalFile.Rollback(tempPath);
                throw;
            }
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <summary>
    /// Uploads a local file to a remote path, reporting progress via
    /// <see cref="TransferProgress"/>.
    /// </summary>
    /// <param name="localPath">Local source file path.</param>
    /// <param name="remotePath">Full remote destination path.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task UploadFileAsync(
        string localPath,
        string remotePath,
        CancellationToken ct = default)
    {
        return UploadFileAsync(localPath, remotePath, UploadCommitMode.ReplaceExisting, ct);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Without consent to replace, the upload commits with the version 3 rename, which refuses a
    /// destination that appeared after the caller's listing. It needs no exec channel and no second
    /// connection: routing every new file through the exec-based publisher made uploads fail on
    /// servers that refuse exec, and cost one SSH handshake per file.
    /// </remarks>
    public Task UploadFileAsync(
        string localPath,
        string remotePath,
        bool overwrite,
        CancellationToken ct = default)
    {
        return UploadFileAsync(localPath, remotePath, CommitModeFor(overwrite), ct);
    }

    private async Task UploadFileAsync(
        string localPath,
        string remotePath,
        UploadCommitMode commitMode,
        CancellationToken ct,
        ISftpExecCommandRunner? noClobberRunner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        // Before the temporary path is chosen, before the lock, and before anything is opened either
        // locally or remotely. Validating at commit time would refuse only after a staging file had
        // been created and its bytes written, which is a mutation performed for a publication that was
        // never going to be attempted.
        //
        // The equivalence is enforced in BOTH directions on purpose. A one-directional guard would
        // still accept a replacing mode carrying a publish runner, so changing a single token here
        // from PublishByExclusiveLink to ReplaceExisting would skip every no-clobber branch, let the
        // existing destination's metadata be copied, and reach the replacing commit. Requiring the
        // two to agree makes that mutation refuse instead of silently replacing.
        bool publishesByLink = commitMode == UploadCommitMode.PublishByExclusiveLink;
        if (publishesByLink != (noClobberRunner is not null))
        {
            throw new RemoteNoClobberPublishUnavailableException(
                remotePath,
                publishesByLink
                    ? "no publish runner was supplied to the no-clobber upload"
                    : "a publish runner was supplied to a replacing upload");
        }

        string fileName = Path.GetFileName(localPath);
        FileInfo fileInfo = LocalUploadSource.GetRequiredRegularFile(localPath);
        long totalBytes = fileInfo.Length;

        // Before the temporary path is even chosen, let alone created. A replacement that cannot
        // put back what it removes must not begin: refusing after the upload would make the
        // operator pay for a transfer that was never allowed to land. The same invariant now
        // covers the destination's kind - a symlink, FIFO, socket or device used to be refused
        // only after every byte had been staged - and it is also what tells a creation from a
        // replacement: a destination that is absent needs no metadata preflight, which used to
        // cost every new file two exec channels it had no use for.
        if (commitMode == UploadCommitMode.ReplaceExisting)
        {
            // Only this early check may answer from the listing of a batch: the check made before
            // publication reads the folder again.
            RemoteEntryKind? destinationKind =
                await TryGetEntryKindWithoutFollowingAsync(remotePath, ct, _batchListings.Value)
                    .ConfigureAwait(false);
            SftpAtomicUpload.EnsureUploadTargetSupported(remotePath, destinationKind);
            if (destinationKind is not null)
            {
                await EnsureReplacementPreservesMetadataAsync(remotePath, ct).ConfigureAwait(false);
            }
        }

        string tempRemotePath = SftpAtomicUpload.CreateRemoteTempPath(remotePath);

        // Set only once the exclusive open has returned, and read by the rollback path so a cleanup
        // by name can never remove a staging file this upload did not create.
        bool stagingOwned = false;

        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SftpClient client = GetConnectedClient();
            try
            {
                await using FileStream fileStream = new FileStream(
                    localPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 81920,
                    useAsync: true);
                using CancellationAwareStream inputStream = new(fileStream, ct);

                await Task.Run(() =>
                {
                    // The staged upload replaces SftpClient.UploadFile, which created the temporary
                    // AND filled it in one call: its content therefore sat under the server's
                    // default mode - typically world-readable - for the whole copy. Creating the
                    // file empty first lets it be tightened to owner-only before any byte lands.
                    SftpModePreservation.RunStagedUpload(
                        new SftpModePreservation.StagedUploadOperations(
                            OpenTempExclusive: (mode, access) =>
                            {
                                Stream stagingStream = client.Open(tempRemotePath, mode, access);

                                // Ownership is established by the exclusive open returning, and only
                                // then. Rollback deletes by name, so cleaning up a staging path we
                                // did not create would delete somebody else's file.
                                stagingOwned = true;
                                return stagingStream;
                            },
                            ReadTempMode: () => GetPermissionMode(client.GetAttributes(tempRemotePath)),
                            ApplyTempMode: mode =>
                            {
                                SftpFileAttributes attributes = client.GetAttributes(tempRemotePath);
                                ApplyPermissionMode(attributes, mode);
                                client.SetAttributes(tempRemotePath, attributes);
                            },
                            ReadTargetAttributesAfterUpload: () =>
                            {
                                // The no-clobber paths are a creation or a refusal, never a
                                // replacement, so a destination that already exists must not have its
                                // metadata copied onto the staging file. Reporting no target keeps the
                                // creation semantics; the commit, not this probe, decides the collision.
                                if (commitMode != UploadCommitMode.ReplaceExisting)
                                {
                                    return null;
                                }

                                ISftpFile? targetEntry = TryGetEntryWithoutFollowingTarget(client, remotePath);
                                RemoteEntryKind? targetKind = targetEntry is null
                                    ? null
                                    : GetRemoteEntryKind(targetEntry);
                                SftpAtomicUpload.EnsureUploadTargetSupported(remotePath, targetKind);

                                if (targetEntry is not { IsRegularFile: true })
                                {
                                    return null;
                                }

                                // The destination's own mode and group, taken here and nowhere
                                // else. Timestamps are deliberately not read: the server dates the
                                // overwritten file when the content lands.
                                SftpFileAttributes targetAttributes = targetEntry.Attributes;
                                return new SftpModePreservation.SftpPublicationAttributes(
                                    GetPermissionMode(targetAttributes),
                                    targetAttributes.GroupId);
                            },
                            // Mode still routed through the existing helper, so a mode that cannot
                            // be set refuses the commit rather than publishing wrong permissions.
                            // Only mode and group are set. SSH.NET sends just the fields that were
                            // changed, so no timestamp is written and the server's own write time
                            // stands.
                            ApplyPublicationAttributes: desired =>
                            {
                                SftpFileAttributes attributes = client.GetAttributes(tempRemotePath);
                                // Changing group can clear special mode bits. Apply ownership first,
                                // then fetch fresh attributes before restoring the mode.
                                if (desired.GroupId is { } groupId && attributes.GroupId != groupId)
                                {
                                    attributes.GroupId = groupId;
                                    client.SetAttributes(tempRemotePath, attributes);
                                    attributes = client.GetAttributes(tempRemotePath);
                                }
                                ApplyPublicationAttributesBeforeCommit(
                                    remotePath,
                                    desired,
                                    GetPermissionMode(attributes),
                                    modeToApply =>
                                    {
                                        ApplyPermissionMode(attributes, modeToApply);
                                        client.SetAttributes(tempRemotePath, attributes);
                                    });
                            },
                            ReadTempAttributesAfterApply: () =>
                            {
                                SftpFileAttributes applied = client.GetAttributes(tempRemotePath);
                                return new SftpModePreservation.SftpPublicationAttributes(
                                    GetPermissionMode(applied),
                                    applied.GroupId);
                            },
                            Commit: () =>
                            {
                                // Second characterisation, immediately before publication. The
                                // first one is stale by now: a long upload leaves a window in
                                // which the destination can acquire an ACL, a security attribute
                                // or a capability, and publishing on the strength of the earlier
                                // verdict would authorise destroying metadata that did not exist
                                // when it was taken.
                                if (commitMode == UploadCommitMode.ReplaceExisting)
                                {
                                    EnsureReplacementPreservesMetadataAsync(remotePath, ct)
                                        .GetAwaiter()
                                        .GetResult();
                                }

                                // A new file commits by the version 3 rename, which refuses an
                                // existing name; it must never reach the replacing commit either.
                                if (commitMode == UploadCommitMode.PublishByExclusiveRename)
                                {
                                    SftpAtomicUpload.CommitCreate(
                                        tempRemotePath,
                                        remotePath,
                                        plainRename: (temp, final) => client.RenameFile(temp, final, isPosix: false),
                                        remoteExists: final => TryGetEntryWithoutFollowingTarget(client, final) is not null);
                                    return;
                                }

                                // The no-clobber path commits by linking the temporary this upload
                                // reserved. It must never reach the replacing commit: a rename can
                                // overwrite the destination, which is the whole thing being avoided.
                                if (commitMode == UploadCommitMode.PublishByExclusiveLink)
                                {
                                    // The runner resolved before staging, carried here. Resolving a
                                    // fresh one at this point would reintroduce the very window the
                                    // pre-resolution exists to close.
                                    PublishByExclusiveLink(
                                            client,
                                            noClobberRunner
                                                ?? throw new RemoteNoClobberPublishUnavailableException(
                                                    remotePath,
                                                    "no publish runner was carried to the commit"),
                                            tempRemotePath,
                                            remotePath,
                                            ct)
                                        .GetAwaiter()
                                        .GetResult();
                                    return;
                                }

                                CommitUploadedTemp(
                                    client,
                                    tempRemotePath,
                                    remotePath,
                                    commitMode);
                            }),
                        inputStream,
                        written => TransferProgress?.Invoke(new SftpTransferProgress(
                            fileName,
                            written,
                            totalBytes,
                            IsUpload: true)),
                        ct);
                }, ct).ConfigureAwait(false);
            }
            catch
            {
                // Only a staging path this upload reserved may be removed. A failure before the
                // exclusive open, a cancellation for instance, leaves nothing of ours to clean and
                // must not delete a path of that name that somebody else owns. The final destination
                // and the source are never touched here.
                if (stagingOwned)
                {
                    await Task.Run(
                            () => SftpAtomicUpload.Rollback(
                                tempRemotePath,
                                temp =>
                                {
                                    if (client.Exists(temp))
                                    {
                                        client.DeleteFile(temp);
                                    }
                                }))
                        .ConfigureAwait(false);
                }

                throw;
            }
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <summary>
    /// Refuses the replacement unless the destination's security metadata can be reproduced.
    /// </summary>
    /// <remarks>
    /// Fail-closed at every step. No trusted exec channel means the question cannot be asked, and
    /// an unasked question is a refusal, not a pass; it carries its own reason rather than the
    /// tooling one, which specifically claims getcap, getfattr or getfacl is missing from the
    /// server and would misdiagnose an unavailable route.
    /// <para>
    /// The remote command's standard error is deliberately not propagated to the caller: it is
    /// unlocalized and may quote server-side paths the operator cannot act on. The verdict alone
    /// crosses the boundary, as a localization key.
    /// </para>
    /// </remarks>
    internal async Task EnsureReplacementPreservesMetadataAsync(string remotePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        ISftpExecCommandRunner? runner = _injectedExecCommandRunner;
        if (runner is null)
        {
            SshConnectionParams? connectionParams = _connectionParams;
            PinnedFingerprintVerifier? pinnedVerifier = _pinnedHostKeyVerifier;
            if (connectionParams is null || pinnedVerifier is null)
            {
                throw new SftpMetadataPreservationException(
                    SftpMetadataPreflightVerdict.ExecUnavailable,
                    remotePath);
            }

            runner = CreateExecRunner(connectionParams, pinnedVerifier);
        }

        SftpExecResult result;
        try
        {
            result = await runner
                .ExecuteAsync(SftpMetadataPreflight.Build(remotePath), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshException
            or System.Net.Sockets.SocketException
            or IOException
            or TimeoutException
            or ObjectDisposedException
            or OperationCanceledException)
        {
            // The runner cancels by tearing the client down, which surfaces here rather than
            // as a cancellation. Reconcile before classifying.
            ct.ThrowIfCancellationRequested();

            // A server that allows SFTP but refuses exec - ForceCommand internal-sftp, a
            // chrooted account, a nologin shell - used to let the raw SshException escape,
            // and no file could be uploaded at all. It is the verdict the vocabulary already
            // names, with its own localized refusal.
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpBrowser] metadata preflight exec channel unavailable ({ex.GetType().Name}); refusing the replacement.");
            throw new SftpMetadataPreservationException(
                SftpMetadataPreflightVerdict.ExecUnavailable,
                remotePath);
        }

        SftpMetadataPreflightVerdict verdict = SftpMetadataPreflight.Classify(result.ExitStatus);
        if (!SftpMetadataPreflight.AllowsReplacement(verdict))
        {
            // The verdict and the exit status only: no path, and never the remote stderr, which
            // is unlocalized and can name accounts and files.
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpBrowser] metadata preflight refused the replacement: {verdict} (exit {result.ExitStatus})");
            throw new SftpMetadataPreservationException(verdict, remotePath);
        }
    }

    private static void CommitUploadedTemp(
        SftpClient client,
        string tempRemotePath,
        string remotePath,
        UploadCommitMode commitMode)
    {
        if (commitMode != UploadCommitMode.ReplaceExisting)
        {
            throw new ArgumentOutOfRangeException(nameof(commitMode), commitMode, null);
        }

        SftpAtomicUpload.CommitRename(
            tempRemotePath,
            remotePath,
            atomicRename: (temp, final) => client.RenameFile(temp, final, isPosix: true),
            plainRename: (temp, final) => client.RenameFile(temp, final),
            remoteExists: client.Exists,
            canDemoteAtomicRenameFailure: IsAtomicRenameCapabilityFailure);
    }

    /// <summary>Creates a directory on the remote host.</summary>
    /// <param name="path">Full remote path for the new directory.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                client.CreateDirectory(path);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <summary>
    /// Deletes a file or directory. Directories are deleted recursively.
    /// </summary>
    /// <param name="path">Full remote path to delete.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task DeleteAsync(string path, CancellationToken ct = default)
        => DeleteAsync(path, remembered: null, ct);

    /// <inheritdoc />
    public IRemoteDeleteScope OpenDeleteScope() => new DeleteScope(this);

    /// <inheritdoc />
    public IRemoteUploadScope OpenUploadScope() => new UploadScope(this);

    private async Task DeleteAsync(string path, RememberedListings<ISftpFile>? remembered, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        SftpPathGuard.ThrowIfProtectedRoot(path, "delete");

        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SftpClient client = GetConnectedClient();
            string? directoryPath = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                (ISftpFile Entry, string DeletePath) target =
                    GetEntryWithoutFollowingTarget(client, path, remembered);

                if (target.Entry.IsSymbolicLink)
                {
                    // SftpClient.DeleteFile canonicalizes through SSH_FXP_REALPATH and can delete the link target.
                    // ISftpFile.Delete acts on the listed entry's stored path instead.
                    target.Entry.Delete();
                    return null;
                }

                if (target.Entry.IsDirectory)
                {
                    return target.DeletePath;
                }

                target.Entry.Delete();
                return null;
            }, ct).ConfigureAwait(false);

            if (directoryPath is not null)
            {
                await DeleteDirectoryViaExecAsync(directoryPath, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <inheritdoc/>
    IRemoteCopiedTreeDeleter? IRemoteCopiedTreeDeleteCapability.CopiedTreeDeleter => this;

    /// <inheritdoc/>
    bool IRemoteCopiedTreeDeleter.ComparesWithCopy => true;

    /// <inheritdoc/>
    public Task DeleteCopiedTreeAsync(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<string> directoryPaths,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(directoryPaths);

        return RemoveCopiedAsync(
            filePaths.Select(static path => (path, (CopiedSourceFile?)null)).ToList(),
            directoryPaths,
            ct);
    }

    /// <inheritdoc/>
    public Task DeleteUnchangedCopiedTreeAsync(
        IReadOnlyList<CopiedSourceFile> files,
        IReadOnlyList<string> directoryPaths,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(directoryPaths);

        return RemoveCopiedAsync(
            files.Select(static file => (file.Path, (CopiedSourceFile?)file)).ToList(),
            directoryPaths,
            ct);
    }

    /// <summary>
    /// Removes each copied file, then each copied directory, deepest first. Nothing is followed and
    /// nothing recurses: a directory that still holds something is refused by the server and stays.
    /// </summary>
    private async Task RemoveCopiedAsync(
        IReadOnlyList<(string Path, CopiedSourceFile? AsCopied)> files,
        IReadOnlyList<string> directoryPaths,
        CancellationToken ct)
    {
        List<string> directories = directoryPaths
            .OrderByDescending(static path => path.Count(static c => c == '/'))
            .ToList();

        // Every path is checked before the first removal.
        foreach (string path in files.Select(static file => file.Path).Concat(directories))
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            SftpPathGuard.ThrowIfProtectedRoot(path, "delete");
        }

        RememberedListings<ISftpFile> remembered = new();
        int refused = 0;
        int changed = 0;

        foreach ((string path, CopiedSourceFile? asCopied) in files)
        {
            CopiedEntryRemoval removal = await RemoveCopiedEntryAsync(
                    path, RemoteEntryKind.File, asCopied, remembered, ct)
                .ConfigureAwait(false);
            if (removal != CopiedEntryRemoval.Removed)
            {
                refused++;
            }

            if (removal == CopiedEntryRemoval.Changed)
            {
                changed++;
            }
        }

        foreach (string directory in directories)
        {
            if (await RemoveCopiedEntryAsync(directory, RemoteEntryKind.Directory, null, remembered, ct)
                .ConfigureAwait(false) != CopiedEntryRemoval.Removed)
            {
                refused++;
            }
        }

        if (refused > 0)
        {
            throw new RemoteCopiedTreeNotRemovedException(refused, changed);
        }
    }

    private enum CopiedEntryRemoval
    {
        Removed,
        Refused,

        /// <summary>The file is no longer as it was copied, so it was not asked for.</summary>
        Changed,
    }

    /// <summary>
    /// Removes one copied entry through its listed entry. An entry that is already gone counts as
    /// removed.
    /// </summary>
    private async Task<CopiedEntryRemoval> RemoveCopiedEntryAsync(
        string path,
        RemoteEntryKind copiedKind,
        CopiedSourceFile? asCopied,
        RememberedListings<ISftpFile> remembered,
        CancellationToken ct)
    {
        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SftpClient client = GetConnectedClient();
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    ISftpFile entry = GetEntryWithoutFollowingTarget(client, path, remembered).Entry;
                    if (GetRemoteEntryKind(entry) != copiedKind)
                    {
                        // A copied file that is now a link or a folder was kept for that change,
                        // not because the server would not remove it.
                        return asCopied is not null
                            ? CopiedEntryRemoval.Changed
                            : CopiedEntryRemoval.Refused;
                    }

                    if (asCopied is not null && !IsStillAsCopied(client, entry, asCopied))
                    {
                        return CopiedEntryRemoval.Changed;
                    }

                    // ISftpFile.Delete acts on the listed entry's own path: SftpClient's deletions
                    // resolve links first, and on a directory it is a plain, non-recursive rmdir.
                    entry.Delete();
                    return CopiedEntryRemoval.Removed;
                }
                catch (Renci.SshNet.Common.SftpPathNotFoundException)
                {
                    return CopiedEntryRemoval.Removed;
                }
                catch (Renci.SshNet.Common.SshException ex) when (ex is not (
                    Renci.SshNet.Common.SshConnectionException
                    or Renci.SshNet.Common.SshOperationTimeoutException))
                {
                    return CopiedEntryRemoval.Refused;
                }
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    // The listed entry can be as old as the first removal in its folder, so the file is asked for
    // again when its turn comes: one path resolution and one LSTAT per file, never a new listing.
    // What is written between this answer and the removal request is still lost. Get resolves a
    // link first, so a path that now resolves elsewhere is no longer the copied file.
    // ISftpFile.UpdateStatus is not a refresh: it writes the listed attributes back to the server.
    private static bool IsStillAsCopied(SftpClient client, ISftpFile listed, CopiedSourceFile copied)
    {
        ISftpFile current = client.Get(listed.FullName);
        return string.Equals(current.FullName, listed.FullName, StringComparison.Ordinal)
            && GetRemoteEntryKind(current) == RemoteEntryKind.File
            && IsAsCopied(current, copied);
    }

    // SFTP carries whole seconds, while another listing may carry a finer time, and the root
    // listing carries local time where the server listing carries UTC.
    private static bool IsAsCopied(ISftpFile entry, CopiedSourceFile copied)
    {
        DateTime copiedUtc = copied.LastModified.Kind == DateTimeKind.Local
            ? copied.LastModified.ToUniversalTime()
            : copied.LastModified;
        return entry.Attributes.Size == copied.Size
            && entry.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerSecond
                == copiedUtc.Ticks / TimeSpan.TicksPerSecond;
    }

    /// <summary>
    /// Changes the POSIX permissions of a remote file or directory.
    /// </summary>
    /// <param name="path">Full remote path.</param>
    /// <param name="mode">Permission mode as a short (e.g., 0x1ED for 755 octal).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// Only the nine standard rwx permission bits are applied; setuid, setgid
    /// and sticky bits are not modified by this method. The mode value is a
    /// permissions bitmask (for example 0x1FF for 777), not decimal digits.
    /// </remarks>
    public async Task ChmodAsync(string path, short mode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                // GetAttributes and SetAttributes canonicalize through REALPATH and follow
                // a symbolic link, so a chmod on a listed link changed its target's mode,
                // anywhere on the server, while reporting success on the link. Rename got
                // this guard; chmod did not.
                ISftpFile? entry = TryGetEntryWithoutFollowingTarget(client, path);
                if (entry is not null)
                {
                    EnsureChmodTargetSupported(path, GetRemoteEntryKind(entry));
                }

                var attrs = client.GetAttributes(path);

                // The whole mode, special bits included: the nine rwx flags set one by one
                // could neither set nor clear setuid, setgid or sticky.
                attrs.SetPermissions(SftpPermissionMode.ToOctalCoded(mode));

                client.SetAttributes(path, attrs);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <summary>Renames (moves) a remote file or directory.</summary>
    /// <param name="oldPath">Current remote path.</param>
    /// <param name="newPath">New remote path.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task RenameAsync(
        string oldPath,
        string newPath,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath);

        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                client.RenameFile(oldPath, newPath);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    /// <summary>Copies a remote file or directory to another path on the same server.</summary>
    /// <param name="sourcePath">Existing remote source path.</param>
    /// <param name="destinationPath">New remote destination path; must not already exist.</param>
    /// <param name="recursive">When the source is a directory, copies it and its contents recursively.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// Performs the copy with a server-side command over a pinned SSH exec channel: instant, no client
    /// bandwidth, and it preserves POSIX mode/timestamps (<c>cp -p</c>/<c>cp -a</c>). That command is
    /// also what makes the no-overwrite contract real, because it reserves the destination exclusively
    /// (a hard link for a file, <c>mkdir</c> without <c>-p</c> for a directory root) and fails if it
    /// already exists.
    /// <para>
    /// When that command is unavailable the copy is <b>refused</b>, not attempted another way. There
    /// used to be a download-to-temp and re-upload fallback, published through a plain rename; a server
    /// whose rename silently overwrites the destination made it succeed with no exception and no
    /// warning, so the documented no-overwrite contract was not honoured on that path. Refusing keeps
    /// the promise instead of degrading it.
    /// </para>
    /// <para>
    /// Cancelling stays a cancellation: it raises <see cref="OperationCanceledException"/> and is never
    /// reported as a refusal, because the user stopping a copy and the server being unable to perform
    /// one safely are different outcomes.
    /// </para>
    /// </remarks>
    /// <exception cref="RemoteCopyUnsupportedException">
    /// The server-side command could not be used, so no safe copy is possible.
    /// </exception>
    public async Task CopyAsync(
        string sourcePath,
        string destinationPath,
        bool recursive,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        // Containment first, before any probe and before any server command. This guard used to live
        // in the roundtrip planner, which a successful server-side copy already bypassed; with the
        // roundtrip gone it would have disappeared entirely, leaving a directory copied into its own
        // subtree to the server's discretion.
        if (RemoteCopyPathGuard.IsSameOrDescendantPath(sourcePath, destinationPath))
        {
            throw new IOException(
                "Refused to copy: the destination is the source or lies inside it: " +
                $"{sourcePath} -> {destinationPath}");
        }

        if (await RemoteExistsAsync(destinationPath, ct).ConfigureAwait(false))
        {
            throw new IOException($"Refused to copy: destination already exists: {destinationPath}");
        }

        // Classified without following: client.Get canonicalizes through REALPATH, so a
        // symbolic link to a directory read as a directory and "cp -a -- 'LINK'/." then
        // duplicated the whole target tree, possibly outside the browsed subtree.
        RemoteEntryKind sourceKind = await GetEntryKindWithoutFollowingAsync(sourcePath, ct).ConfigureAwait(false);
        EnsureCopySourceSupported(sourcePath, sourceKind);
        bool sourceIsDirectory = sourceKind == RemoteEntryKind.Directory;
        if (sourceIsDirectory && !recursive)
        {
            throw new IOException("Source is a directory; set recursive=true.");
        }

        ServerSideCopyOutcome outcome = await TryServerSideCopyAsync(
            sourcePath,
            destinationPath,
            recursive,
            ct).ConfigureAwait(false);
        if (outcome == ServerSideCopyOutcome.Succeeded)
        {
            return;
        }

        // Thrown here on purpose, outside TryServerSideCopyAsync. That method catches IOException to
        // decline, and this refusal IS an IOException, so constructing it inside would let the decline
        // filter swallow it and silently restore the old fall-through behaviour.
        throw new RemoteCopyUnsupportedException(sourcePath, destinationPath, outcome);
    }

    /// <summary>
    /// Attempts the server-side copy command over a short-lived SSH exec channel pinned to the host key
    /// resolved at connect time, and reports which outcome occurred.
    /// </summary>
    /// <remarks>
    /// The result is a named outcome rather than a boolean because the caller has to tell a decline
    /// apart from a transport failure: both used to collapse into <c>false</c>, which was adequate only
    /// while every non-success degraded to the same fallback. Cancellation is not among the outcomes;
    /// it leaves as <see cref="OperationCanceledException"/>.
    /// <para>
    /// The exec channel is driven by <see cref="ISftpExecCommandRunner"/>, which tears the SSH client
    /// down on cancellation so the request reaches the running command. Tearing the client down surfaces
    /// as an <see cref="Renci.SshNet.Common.SshException"/>, not as an
    /// <see cref="OperationCanceledException"/>, so the transport handler re-checks the caller's token
    /// before classifying: without that, a user pressing cancel would be told the server cannot copy
    /// safely, which is not what happened.
    /// </para>
    /// </remarks>
    internal async Task<ServerSideCopyOutcome> TryServerSideCopyAsync(
        string sourcePath,
        string destinationPath,
        bool recursive,
        CancellationToken ct)
    {
        SshConnectionParams? connectionParams = _connectionParams;
        PinnedFingerprintVerifier? pinnedVerifier = _pinnedHostKeyVerifier;
        ISftpExecCommandRunner? runner = _injectedExecCommandRunner;
        if (runner is null)
        {
            if (connectionParams is null || pinnedVerifier is null)
            {
                return ServerSideCopyOutcome.NoPinnedContext;
            }

            runner = CreateExecRunner(connectionParams, pinnedVerifier);
        }

        string command = ServerSideCopyCommand.Build(sourcePath, destinationPath, recursive);

        // A generous cap on the command itself, distinct from the caller's token: reaching it means the
        // exec channel is unproductive, not that the user asked to stop.
        using CancellationTokenSource commandCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        commandCts.CancelAfter(ServerSideCopyCommandTimeout);

        try
        {
            SftpExecResult result = await runner.ExecuteAsync(command, commandCts.Token)
                .ConfigureAwait(false);

            if (result.ExitStatus == SuccessfulExitStatus)
            {
                return ServerSideCopyOutcome.Succeeded;
            }

            // Collision, EXDEV and missing-tool failures share one outcome on purpose. Parsing stderr
            // would be server-specific, and every one of them means the same thing to the caller: the
            // exclusive reservation did not happen, so no safe copy took place.
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpBrowser] SFTP server-side copy exited {result.ExitStatus}; refusing the copy.");
            return ServerSideCopyOutcome.NonZeroExit;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpBrowser] SFTP server-side copy exceeded "
                + $"{ServerSideCopyCommandTimeout.TotalMinutes:0} minutes; refusing the copy.");
            return ServerSideCopyOutcome.CommandTimedOut;
        }
        catch (HostKeyRejectedException)
        {
            // A host-key mismatch on the freshly-opened exec connection is a potential MITM signal, so it
            // gets its own explicit log line rather than being lumped in with routine failures. The line
            // is fixed text: no host, no port, no credentials.
            Heimdall.Core.Logging.FileLogger.Warn(
                "[SftpBrowser] host-key mismatch on the server-side copy exec channel "
                + "(possible MITM); refusing the copy.");
            return ServerSideCopyOutcome.HostKeyRejected;
        }
        catch (Exception ex) when (
            ex is Renci.SshNet.Common.SshException
                or System.Net.Sockets.SocketException
                or IOException
                or TimeoutException)
        {
            // The runner tears the SSH client down to cancel, and that surfaces here as an SshException
            // rather than as an OperationCanceledException. Reconcile against the caller's token before
            // classifying, or a cancelled copy would be reported as a server that cannot copy safely.
            ct.ThrowIfCancellationRequested();

            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpBrowser] SFTP server-side copy unavailable ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}); "
                + "refusing the copy.");
            return ServerSideCopyOutcome.TransportFailed;
        }
    }

    private async Task<bool> RemoteExistsAsync(string path, CancellationToken ct)
    {
        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return client.Exists(path);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    private async Task<bool> RemoteIsDirectoryAsync(string path, CancellationToken ct)
    {
        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return client.Get(path).IsDirectory;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    private async Task<IReadOnlyList<string>> ListChildNamesAsync(string path, CancellationToken ct)
    {
        IReadOnlyList<SftpFileInfo> entries = await ListDirectoryAsync(path, ct).ConfigureAwait(false);
        var names = new List<string>(entries.Count);
        foreach (SftpFileInfo entry in entries)
        {
            names.Add(entry.Name);
        }

        return names;
    }

    /// <summary>Disconnects from the remote host and releases the SFTP client.</summary>
    public void Disconnect()
    {
        bool lockTaken = _clientLock.Wait(_disconnectLockTimeout);
        bool disconnected = false;
        try
        {
            SftpClient? client = DetachClient();
            if (client is null)
            {
                return;
            }

            client.ErrorOccurred -= OnErrorOccurred;

            if (lockTaken && client.IsConnected)
            {
                try
                {
                    client.Disconnect();
                }
                catch (Exception ex)
                {
                    Heimdall.Core.Logging.FileLogger.Warn($"[SftpBrowser] disconnect failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
                }
            }

            try
            {
                client.Dispose();
            }
            catch (Exception ex)
            {
                string teardownKind = lockTaken ? "dispose" : "forced dispose";
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"[SftpBrowser] {teardownKind} during disconnect suppressed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            }

            disconnected = true;
        }
        finally
        {
            if (lockTaken)
            {
                _clientLock.Release();
            }
        }

        if (disconnected)
        {
            Disconnected?.Invoke(null);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        Disconnect();
    }

    // ------------------------------------------------------------------
    // Private helpers
    // ------------------------------------------------------------------

    private SftpClient GetConnectedClient()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);

        SftpClient? client = Volatile.Read(ref _client);
        if (client is null || !client.IsConnected)
        {
            throw new InvalidOperationException("SFTP browser is not connected.");
        }

        return client;
    }

    private SftpClient? DetachClient()
    {
        SftpClient? client = Interlocked.Exchange(ref _client, null);
        DropConnectionContext();
        return client;
    }

    private void DropConnectionContext()
    {
        Interlocked.Exchange(ref _connectionParams, null);
        Interlocked.Exchange(ref _pinnedHostKeyVerifier, null);
        _loginShellCheck.Reset();
    }

    private static bool IsAtomicRenameCapabilityFailure(Exception exception)
    {
        return exception is NotSupportedException
            or Renci.SshNet.Common.SftpException { StatusCode: StatusCode.OperationUnsupported };
    }

    /// <summary>
    /// Applies the mode to the staged file before it is published.
    /// </summary>
    /// <remarks>
    /// Only the mode travels here. The timestamps are never copied from the replaced file and never
    /// written by Heimdall: the server dates the overwritten file with its own write time, and the
    /// editors re-read that stamp after their own upload. A mode that already matches the staging
    /// mode needs no write, and the read-back in <see cref="SftpModePreservation.RunStagedUpload"/>
    /// still verifies what landed.
    /// </remarks>
    internal static void ApplyPublicationAttributesBeforeCommit(
        string finalRemotePath,
        SftpModePreservation.SftpPublicationAttributes desired,
        uint tempPermissions,
        Action<uint> applyMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(finalRemotePath);
        ArgumentNullException.ThrowIfNull(applyMode);

        ApplyUploadModeBeforeCommit(finalRemotePath, desired.Mode, tempPermissions, applyMode);
    }

    internal static void ApplyUploadModeBeforeCommit(
        string finalRemotePath,
        uint targetPermissions,
        uint tempPermissions,
        Action<uint> applyMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(finalRemotePath);
        ArgumentNullException.ThrowIfNull(applyMode);

        uint? modeToApply = SftpModePreservation.ResolveModeToApply(
            targetPermissions,
            tempPermissions);
        if (modeToApply is null)
        {
            return;
        }

        try
        {
            applyMode(modeToApply.Value);
        }
        catch (Exception ex)
        {
            string targetMode = FormatPermissionMode(targetPermissions);
            string tempMode = FormatPermissionMode(tempPermissions);
            if (SftpModePreservation.ShouldRefuseCommitAfterApplyFailure(
                    targetPermissions,
                    tempPermissions))
            {
                throw new InvalidOperationException(
                    $"SFTP mode preservation failed for '{finalRemotePath}': target mode {targetMode}, "
                    + $"temporary mode {tempMode}; commit refused because exact mode preservation is required.",
                    ex);
            }

            Heimdall.Core.Logging.FileLogger.Warn(
                $"SFTP mode preservation failed (target mode {targetMode}, temporary mode {tempMode}); "
                + $"commit will continue because permissions are not widened ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
        }
    }

    private static void ApplyPermissionMode(SftpFileAttributes attributes, uint mode)
    {
        attributes.IsUIDBitSet = (mode & SftpModePreservation.SetUserIdBit) != 0;
        attributes.IsGroupIDBitSet = (mode & SftpModePreservation.SetGroupIdBit) != 0;
        attributes.IsStickyBitSet = (mode & SftpModePreservation.StickyBit) != 0;
        attributes.OwnerCanRead = (mode & SftpModePreservation.OwnerReadBit) != 0;
        attributes.OwnerCanWrite = (mode & SftpModePreservation.OwnerWriteBit) != 0;
        attributes.OwnerCanExecute = (mode & SftpModePreservation.OwnerExecuteBit) != 0;
        attributes.GroupCanRead = (mode & SftpModePreservation.GroupReadBit) != 0;
        attributes.GroupCanWrite = (mode & SftpModePreservation.GroupWriteBit) != 0;
        attributes.GroupCanExecute = (mode & SftpModePreservation.GroupExecuteBit) != 0;
        attributes.OthersCanRead = (mode & SftpModePreservation.OthersReadBit) != 0;
        attributes.OthersCanWrite = (mode & SftpModePreservation.OthersWriteBit) != 0;
        attributes.OthersCanExecute = (mode & SftpModePreservation.OthersExecuteBit) != 0;
    }

    private static uint GetPermissionMode(SftpFileAttributes attributes)
    {
        uint mode = 0;
        if (attributes.IsUIDBitSet) mode |= SftpModePreservation.SetUserIdBit;
        if (attributes.IsGroupIDBitSet) mode |= SftpModePreservation.SetGroupIdBit;
        if (attributes.IsStickyBitSet) mode |= SftpModePreservation.StickyBit;
        if (attributes.OwnerCanRead) mode |= SftpModePreservation.OwnerReadBit;
        if (attributes.OwnerCanWrite) mode |= SftpModePreservation.OwnerWriteBit;
        if (attributes.OwnerCanExecute) mode |= SftpModePreservation.OwnerExecuteBit;
        if (attributes.GroupCanRead) mode |= SftpModePreservation.GroupReadBit;
        if (attributes.GroupCanWrite) mode |= SftpModePreservation.GroupWriteBit;
        if (attributes.GroupCanExecute) mode |= SftpModePreservation.GroupExecuteBit;
        if (attributes.OthersCanRead) mode |= SftpModePreservation.OthersReadBit;
        if (attributes.OthersCanWrite) mode |= SftpModePreservation.OthersWriteBit;
        if (attributes.OthersCanExecute) mode |= SftpModePreservation.OthersExecuteBit;
        return mode;
    }

    private static string FormatPermissionMode(uint permissions)
    {
        return Convert.ToString(SftpModePreservation.GetMode(permissions), 8).PadLeft(4, '0');
    }

    /// <summary>
    /// Whether a server-supplied entry name may enter the model. One clean path segment,
    /// no separators, no control characters; the same rule the transfer planners apply.
    /// </summary>
    internal static bool IsListableEntryName(string name) => SftpPathGuard.IsValidChildName(name);

    /// <summary>The kinds a copy source may have; a link would be dereferenced by cp.</summary>
    internal static void EnsureCopySourceSupported(string sourcePath, RemoteEntryKind kind)
    {
        if (kind is RemoteEntryKind.File or RemoteEntryKind.Directory)
        {
            return;
        }

        throw new IOException(
            $"Refused to copy: the source is a {kind}, which the server-side copy would dereference: {sourcePath}");
    }

    /// <summary>A chmod on a symbolic link would change its target; it is refused.</summary>
    internal static void EnsureChmodTargetSupported(string path, RemoteEntryKind kind)
    {
        if (kind != RemoteEntryKind.SymbolicLink)
        {
            return;
        }

        throw new IOException(
            $"Refused to change the permissions of a symbolic link, which would change its target instead: {path}");
    }

    /// <summary>The entry's own kind, never its target's; throws when the path is absent.</summary>
    private async Task<RemoteEntryKind> GetEntryKindWithoutFollowingAsync(string path, CancellationToken ct)
    {
        RemoteEntryKind? kind = await TryGetEntryKindWithoutFollowingAsync(path, ct).ConfigureAwait(false);
        return kind ?? throw new Renci.SshNet.Common.SftpPathNotFoundException($"Remote path not found: {path}");
    }

    /// <summary>The entry's own kind, never its target's; null when the path is absent.</summary>
    private async Task<RemoteEntryKind?> TryGetEntryKindWithoutFollowingAsync(
        string path,
        CancellationToken ct,
        RememberedListings<ISftpFile>? remembered = null)
    {
        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = GetConnectedClient();
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                ISftpFile? entry = TryGetEntryWithoutFollowingTarget(client, path, remembered);
                return entry is null ? (RemoteEntryKind?)null : GetRemoteEntryKind(entry);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _clientLock.Release();
        }
    }

    private static ISftpFile? TryGetEntryWithoutFollowingTarget(
        SftpClient client,
        string path,
        RememberedListings<ISftpFile>? remembered = null)
    {
        try
        {
            return GetEntryWithoutFollowingTarget(client, path, remembered).Entry;
        }
        catch (Renci.SshNet.Common.SftpPathNotFoundException)
        {
            return null;
        }
    }

    private static UploadCommitMode CommitModeFor(bool overwrite)
        => overwrite ? UploadCommitMode.ReplaceExisting : UploadCommitMode.PublishByExclusiveRename;

    private sealed class UploadScope(SftpBrowser browser) : IRemoteUploadScope
    {
        // Read and written under the client lock of the browser.
        private readonly RememberedListings<ISftpFile> _remembered = new();

        public async Task UploadFileAsync(
            string localPath,
            string remotePath,
            bool overwrite,
            CancellationToken ct = default)
        {
            // Seen by this call and what it awaits only: the value set in an async method is
            // dropped when it returns, so an upload made outside the batch reads the folder itself.
            browser._batchListings.Value = _remembered;
            await browser.UploadFileAsync(localPath, remotePath, overwrite, ct).ConfigureAwait(false);
        }
    }

    private sealed class DeleteScope(SftpBrowser browser) : IRemoteDeleteScope
    {
        // Read and written under the client lock of the browser.
        private readonly RememberedListings<ISftpFile> _remembered = new();

        public Task DeleteAsync(string path, CancellationToken ct = default)
            => browser.DeleteAsync(path, _remembered, ct);
    }

    private void OnErrorOccurred(object? sender, Renci.SshNet.Common.ExceptionEventArgs e)
    {
        SshSessionFailureDispatcher.Dispatch(
            e.Exception,
            SecurityEventOccurred,
            info => Disconnected?.Invoke(info.Message));
    }

    private static (ISftpFile Entry, string DeletePath) GetEntryWithoutFollowingTarget(
        SftpClient client,
        string path,
        RememberedListings<ISftpFile>? remembered = null)
    {
        var trimmedPath = path.TrimEnd('/');
        var normalizedPath = trimmedPath.Length == 0 ? "/" : trimmedPath;

        if (normalizedPath == "/")
        {
            return (client.Get(normalizedPath), normalizedPath);
        }

        var lastSlash = normalizedPath.LastIndexOf('/');
        var parentPath = lastSlash switch
        {
            < 0 => ".",
            0 => "/",
            _ => normalizedPath[..lastSlash]
        };
        var entryName = lastSlash < 0
            ? normalizedPath
            : normalizedPath[(lastSlash + 1)..];

        // Get/GetAttributes canonicalize via REALPATH first, so they answer about the
        // TARGET of a symlink and never about the link. A parent listing gives
        // lstat-style entries, so a symlink, including a broken one, is unlinked as the
        // entry it is instead of following where it points. Verified against SSH.NET
        // 2026.0.0, the version this repository pins; the note used to cite 2025.1.0,
        // which the tree has not carried for some time.
        if (remembered is not null)
        {
            ISftpFile? known = remembered.Take(
                client,
                parentPath,
                entryName,
                folder => client.ListDirectory(folder),
                static entry => entry.Name);
            if (known is not null)
            {
                return (known, normalizedPath);
            }
        }
        else
        {
            foreach (ISftpFile entry in client.ListDirectory(parentPath))
            {
                if (string.Equals(entry.Name, entryName, StringComparison.Ordinal))
                {
                    return (entry, normalizedPath);
                }
            }
        }

        throw new Renci.SshNet.Common.SftpPathNotFoundException(
            $"Remote path not found: {path}");
    }

    internal async Task DeleteDirectoryViaExecAsync(string path, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ct.ThrowIfCancellationRequested();

        ISftpExecCommandRunner? runner = _injectedExecCommandRunner;
        if (runner is null)
        {
            SshConnectionParams? connectionParams = _connectionParams;
            PinnedFingerprintVerifier? pinnedVerifier = _pinnedHostKeyVerifier;
            if (connectionParams is null || pinnedVerifier is null)
            {
                throw new RemoteRecursiveDeleteException(
                    RemoteRecursiveDeleteFailureReason.ExecUnavailable);
            }

            runner = CreateExecRunner(connectionParams, pinnedVerifier);
        }

        string command = RemoteDeleteCommand.Build(path);

        // The same ceiling every other exec in this file has: without it a recursive
        // delete whose exec channel stalls ran for as long as the connection lived.
        using CancellationTokenSource commandCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        commandCts.CancelAfter(ServerSideCopyCommandTimeout);

        SftpExecResult result;
        try
        {
            result = await runner.ExecuteAsync(command, commandCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested
            && (commandCts.IsCancellationRequested || ex.CancellationToken.IsCancellationRequested))
        {
            // Nobody asked to stop: the command outran its own limit.
            throw RecursiveDeleteTimedOut(ex);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HostKeyRejectedException ex)
        {
            string rejectionKind = ex.IsMismatch ? "mismatch" : "rejection";
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpBrowser] host-key {rejectionKind} on recursive-delete exec channel; "
                + "recursive deletion refused.");
            throw new RemoteRecursiveDeleteException(
                RemoteRecursiveDeleteFailureReason.ExecUnavailable,
                ex);
        }
        catch (Exception ex) when (
            ex is Renci.SshNet.Common.SshException
                or System.Net.Sockets.SocketException
                or IOException
                or TimeoutException)
        {
            // The runner tears the client down to cancel, which surfaces here.
            ct.ThrowIfCancellationRequested();
            if (commandCts.IsCancellationRequested)
            {
                throw RecursiveDeleteTimedOut(ex);
            }

            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpBrowser] recursive-delete exec channel unavailable ({ex.GetType().Name}); "
                + "recursive deletion refused.");
            throw new RemoteRecursiveDeleteException(
                RemoteRecursiveDeleteFailureReason.ExecUnavailable,
                ex);
        }

        if (result.ExitStatus == SuccessfulExitStatus)
        {
            return;
        }

        string standardError = result.StandardError ?? string.Empty;
        Heimdall.Core.Logging.FileLogger.Warn(
            $"[SftpBrowser] recursive-delete command exited {result.ExitStatus}.");

        RemoteRecursiveDeleteFailureReason reason = result.ExitStatus switch
        {
            CommandNotFoundExitStatus => RemoteRecursiveDeleteFailureReason.ShellOrRmUnavailable,
            _ when IsRmPermissionDenied(standardError) => RemoteRecursiveDeleteFailureReason.PermissionDenied,
            _ => RemoteRecursiveDeleteFailureReason.CommandFailed,
        };

        throw new RemoteRecursiveDeleteException(reason);
    }

    private static RemoteRecursiveDeleteException RecursiveDeleteTimedOut(Exception inner)
    {
        Heimdall.Core.Logging.FileLogger.Warn(
            $"[SftpBrowser] recursive delete exceeded {ServerSideCopyCommandTimeout.TotalMinutes:0} minutes.");
        return new RemoteRecursiveDeleteException(RemoteRecursiveDeleteFailureReason.TimedOut, inner);
    }

    /// <summary>
    /// True when some stderr line is rm's own permission error: it starts with "rm: " and ends with
    /// ": permission denied". The sudo fallback hangs on this answer, so the words alone anywhere in
    /// stderr (an entry name, a login-shell message) must not count. GNU rm escapes control characters in
    /// names and appends the reason last, so a name cannot forge the line ending. BusyBox
    /// and toybox do not quote, so a nested name containing a newline could forge a matching line;
    /// the impact is nil because the user is still asked for consent and the held script refuses
    /// anything but GNU coreutils.
    /// </summary>
    private static bool IsRmPermissionDenied(string standardError)
    {
        foreach (string rawLine in standardError.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.StartsWith(RmDiagnosticPrefix, StringComparison.Ordinal)
                && line.EndsWith(PermissionDeniedLineSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static SftpFileInfo ToSftpFileInfo(ISftpFile entry)
    {
        // Build a rwxrwxrwx permission string from the file attributes
        string permissions = FormatPermissions(entry);
        RemoteEntryKind kind = GetRemoteEntryKind(entry);

        return new SftpFileInfo(
            Name: entry.Name,
            FullPath: entry.FullName,
            Kind: kind,
            Size: entry.Attributes.Size,
            LastModified: entry.LastWriteTimeUtc,
            Permissions: permissions,
            Owner: entry.Attributes.GetOwnerIdOrDefault().ToString(),
            Group: entry.Attributes.GetGroupIdOrDefault().ToString());
    }

    private static RemoteEntryKind GetRemoteEntryKind(ISftpFile entry)
    {
        if (entry.IsSymbolicLink)
        {
            return RemoteEntryKind.SymbolicLink;
        }

        if (entry.IsDirectory)
        {
            return RemoteEntryKind.Directory;
        }

        if (entry.IsNamedPipe)
        {
            return RemoteEntryKind.Fifo;
        }

        if (entry.IsSocket)
        {
            return RemoteEntryKind.Socket;
        }

        if (entry.IsBlockDevice || entry.IsCharacterDevice)
        {
            return RemoteEntryKind.Device;
        }

        if (entry.IsRegularFile)
        {
            return RemoteEntryKind.File;
        }

        // Every positive test failed, so nothing about this entry says it holds file content. Calling
        // it a file was the defect: it made an object nobody could classify transferable like any
        // other, and the file-only paths downstream had no way to tell the difference.
        Heimdall.Core.Logging.FileLogger.Debug(
            "SftpBrowser: remote entry type could not be determined.");
        return RemoteEntryKind.Unknown;
    }

    private static string FormatPermissions(ISftpFile entry)
        => SftpPermissionMode.FormatSymbolic(entry.Attributes.GetPermissionsOrDefault());
}

/// <summary>
/// Extension helpers to safely read SSH.NET <see cref="SftpFileAttributes"/> fields
/// that may not be present in all SFTP server implementations.
/// These fields are listing metadata only; missing values must not fail the browser.
/// </summary>
internal static class SftpFileAttributesExtensions
{
    public static int GetOwnerIdOrDefault(this SftpFileAttributes attrs)
    {
        try { return attrs.UserId; }
        catch (Exception ex) { Heimdall.Core.Logging.FileLogger.Warn($"[SftpBrowser] read UserId ({ex.GetType().Name}, HResult 0x{ex.HResult:X8})."); return -1; }
    }

    public static int GetGroupIdOrDefault(this SftpFileAttributes attrs)
    {
        try { return attrs.GroupId; }
        catch (Exception ex) { Heimdall.Core.Logging.FileLogger.Warn($"[SftpBrowser] read GroupId ({ex.GetType().Name}, HResult 0x{ex.HResult:X8})."); return -1; }
    }

    public static int GetPermissionsOrDefault(this SftpFileAttributes attrs)
    {
        try
        {
            // SftpFileAttributes exposes permissions as bools. Compose the raw
            // Unix bitmask here; the display layer converts it back to octal digits.
            int mode = 0;
            if (attrs.OwnerCanRead) mode |= 0x100;
            if (attrs.OwnerCanWrite) mode |= 0x080;
            if (attrs.OwnerCanExecute) mode |= 0x040;
            if (attrs.GroupCanRead) mode |= 0x020;
            if (attrs.GroupCanWrite) mode |= 0x010;
            if (attrs.GroupCanExecute) mode |= 0x008;
            if (attrs.OthersCanRead) mode |= 0x004;
            if (attrs.OthersCanWrite) mode |= 0x002;
            if (attrs.OthersCanExecute) mode |= 0x001;
            if (attrs.IsUIDBitSet) mode |= SftpPermissionMode.SetUid;
            if (attrs.IsGroupIDBitSet) mode |= SftpPermissionMode.SetGid;
            if (attrs.IsStickyBitSet) mode |= SftpPermissionMode.Sticky;
            return mode;
        }
        catch (Exception ex)
        {
            // These attributes are display-only; some servers omit or reject them.
            Heimdall.Core.Logging.FileLogger.Warn($"[SftpBrowser] read permissions ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            return 0;
        }
    }
}

/// <summary>Represents a file or directory entry from a remote SFTP listing.</summary>
/// <param name="Name">File or directory name (without path).</param>
/// <param name="FullPath">Full remote path.</param>
/// <param name="Kind">Remote filesystem entry type.</param>
/// <param name="Size">File size in bytes (0 for directories).</param>
/// <param name="LastModified">Last modification time (UTC).</param>
/// <param name="Permissions">POSIX permission string, e.g., "rwxr-xr-x".</param>
/// <param name="Owner">Owner as the listing reports it: the numeric ID over SFTP, the user name in a privileged listing (the number when the ID has no name).</param>
/// <param name="Group">Group as the listing reports it: the numeric ID over SFTP, the group name in a privileged listing (the number when the ID has no name).</param>
public sealed record SftpFileInfo(
    string Name,
    string FullPath,
    RemoteEntryKind Kind,
    long Size,
    DateTime LastModified,
    string Permissions,
    string Owner,
    string Group)
{
    /// <summary>Gets whether this entry is a directory.</summary>
    public bool IsDirectory => Kind == RemoteEntryKind.Directory;

    /// <summary>Gets whether this entry is a regular file (not a directory, link, fifo, socket or device).</summary>
    public bool IsRegularFile => Kind == RemoteEntryKind.File;
}

/// <summary>Progress information for an SFTP file transfer.</summary>
/// <param name="FileName">Name of the file being transferred.</param>
/// <param name="BytesTransferred">Number of bytes transferred so far.</param>
/// <param name="TotalBytes">Total file size in bytes.</param>
/// <param name="IsUpload">True for uploads, false for downloads.</param>
public sealed record SftpTransferProgress(
    string FileName,
    long BytesTransferred,
    long TotalBytes,
    bool IsUpload);

internal sealed class CancellationAwareStream : Stream
{
    private readonly Stream _inner;
    private readonly CancellationToken _ct;

    public CancellationAwareStream(Stream inner, CancellationToken ct)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _ct = ct;
    }

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => _inner.CanWrite;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush()
    {
        _ct.ThrowIfCancellationRequested();
        _inner.Flush();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        _ct.ThrowIfCancellationRequested();
        int bytesRead = _inner.Read(buffer, offset, count);
        _ct.ThrowIfCancellationRequested();
        return bytesRead;
    }

    public override int Read(Span<byte> buffer)
    {
        _ct.ThrowIfCancellationRequested();
        int bytesRead = _inner.Read(buffer);
        _ct.ThrowIfCancellationRequested();
        return bytesRead;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        _ct.ThrowIfCancellationRequested();
        return _inner.Seek(offset, origin);
    }

    public override void SetLength(long value)
    {
        _ct.ThrowIfCancellationRequested();
        _inner.SetLength(value);
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        _ct.ThrowIfCancellationRequested();
        _inner.Write(buffer, offset, count);
        _ct.ThrowIfCancellationRequested();
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _ct.ThrowIfCancellationRequested();
        _inner.Write(buffer);
        _ct.ThrowIfCancellationRequested();
    }
}
