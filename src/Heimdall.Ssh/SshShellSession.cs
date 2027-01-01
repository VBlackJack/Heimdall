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

using System.Runtime.ExceptionServices;
using System.Text;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Core.Terminal;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace Heimdall.Ssh;

internal interface ISshShellStream : IDisposable
{
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);

    void Write(byte[] data, int offset, int count);

    void Flush();

    void ChangeWindowSize(uint columns, uint rows, uint width, uint height);

    void Close();
}

/// <summary>
/// The failure signal of a shell stream whose transport can die without the stream ever seeing
/// an end of data. Kept apart from <see cref="ISshShellStream"/> so a stream with no such signal
/// needs nothing.
/// </summary>
internal interface ISshShellStreamSignals
{
    /// <summary>
    /// Raised once, on a thread of the SSH library, when the transport under the stream failed.
    /// A handler added after the failure is invoked at once with the same exception.
    /// </summary>
    event Action<Exception>? TransportFailed;
}

/// <summary>
/// Manages an interactive SSH shell session with PTY allocation.
/// Provides event-driven data reception and supports terminal resize.
/// Replaces the legacy plink + ConPTY / WebView2+xterm.js approach.
/// </summary>
public sealed class SshShellSession : IDisposable
{
    private const int ReadBufferSize = 8192;

    /// <summary>Terminal type requested for the PTY; matches the xterm.js front end.</summary>
    internal const string TerminalType = "xterm-256color";

    /// <summary>
    /// Best-effort wait for the read loop to honour cancellation before
    /// stream/client disposal begins.
    /// </summary>
    internal static readonly TimeSpan StopReadLoopGraceful = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Final wait before accepting that a native SSH.NET pipe read may be stuck.
    /// </summary>
    internal static readonly TimeSpan StopReadLoopFinal = TimeSpan.FromSeconds(2);

    private readonly OutputReplayGate _output = new(nameof(SshShellSession));
    private readonly TimeProvider _timeProvider;
    private readonly Transport _transport;
    private SshClient? _client;
    private PinnedFingerprintVerifier? _resolvedHostKeyVerifier;
    private ISshShellStream? _stream;
    private readonly List<ForwardedPort> _sessionForwardedPorts = [];
    private readonly List<TunnelInfo> _sessionForwardInfos = [];
    private readonly List<string> _failedPortForwards = [];
    private string _sessionForwardServerLabel = string.Empty;
    private CancellationTokenSource? _readCts;
    private Task? _readLoopTask;
    private readonly object _teardownGate = new();
    private readonly object _streamGate = new();
    private int _disconnectNotified;
    private readonly object _disconnectLock = new();
    private Action<SshSessionDisconnectInfo>? _disconnected;
    private SshSessionDisconnectInfo? _announcedDisconnect;
    private bool _teardownStarted;
    private bool _disposed;
    private bool _transportArmed;
    private int _transportLossState;
    private Action<Exception>? _transportFailedHandler;

    /// <summary>Nothing has asked for the session to end because of its transport.</summary>
    private const int TransportLossNone = 0;

    /// <summary>A transport loss was claimed and its teardown is on its way.</summary>
    private const int TransportLossRequested = 1;

    /// <summary>The read loop saw the end itself and owns the cleanup.</summary>
    private const int TransportLossReadLoop = 2;

    /// <summary>
    /// Creates a shell session.
    /// </summary>
    /// <param name="timeProvider">
    /// Clock backing both teardown waits: the caller's graceful wait for the
    /// read loop and the background final wait. With the default
    /// <see cref="TimeProvider.System"/> the graceful wait stays a plain timed
    /// task wait; any other clock drives it through a token source. Defaults to
    /// <see cref="TimeProvider.System"/>, so runtime behaviour is unchanged;
    /// tests substitute a controllable clock to drive teardown without
    /// depending on wall-clock time.
    /// </param>
    public SshShellSession(TimeProvider? timeProvider = null)
        : this(timeProvider, null)
    {
    }

    /// <summary>
    /// Creates a shell session whose network-facing steps are replaceable.
    /// </summary>
    /// <param name="timeProvider">Clock backing the background teardown wait.</param>
    /// <param name="transport">
    /// The steps of <see cref="ConnectAsync"/> that reach the network or SSH.NET.
    /// Defaults to <see cref="Transport.Default"/>, which is the production wiring.
    /// </param>
    internal SshShellSession(TimeProvider? timeProvider, Transport? transport)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _transport = transport ?? Transport.Default;
    }

    /// <summary>
    /// The four steps of <see cref="ConnectAsync"/> that reach the network or
    /// SSH.NET, so a test can stand in for any one of them and drive the session
    /// past a step it cannot perform against a real server.
    /// </summary>
    /// <param name="ResolveHostKeyAsync">Probes and pins the server host key.</param>
    /// <param name="CreateClient">Builds the SSH.NET client for the connection parameters.</param>
    /// <param name="ConnectAsync">Runs the SSH handshake on a built client.</param>
    /// <param name="CreateShellStream">Opens the PTY shell stream on a connected client.</param>
    internal sealed record Transport(
        Func<SshConnectionParams, HostKeyStore, IHostKeyVerifier, CancellationToken, Task<PinnedFingerprintVerifier>> ResolveHostKeyAsync,
        Func<SshConnectionParams, SshClient> CreateClient,
        Func<SshClient, CancellationToken, Task> ConnectAsync,
        Func<SshClient, int, int, ISshShellStream> CreateShellStream)
    {
        /// <summary>The production wiring.</summary>
        public static Transport Default { get; } = new(
            SshConnectionFactory.ResolveHostKeyAsync,
            SshConnectionFactory.CreateSshClient,
            SshConnectionFactory.ConnectWithCancellationAsync,
            CreateDefaultShellStream);
    }

    private static ISshShellStream CreateDefaultShellStream(SshClient client, int terminalColumns, int terminalRows)
    {
        ShellStream shellStream = client.CreateShellStream(
            terminalName: TerminalType,
            columns: (uint)terminalColumns,
            rows: (uint)terminalRows,
            width: 0,
            height: 0,
            bufferSize: ReadBufferSize);
        return new SshNetShellStream(shellStream);
    }

    /// <summary>Raised when data is received from the remote shell.</summary>
    public event Action<byte[]>? DataReceived
    {
        add => _output.Add(value);
        remove => _output.Remove(value);
    }

    /// <summary>
    /// Raised when the session is disconnected. The argument contains the
    /// classified SSH failure when one is available.
    /// </summary>
    /// <remarks>
    /// A handler added after the disconnect was announced is invoked at once with the same
    /// argument, so a view that attaches after a device printed a message and closed still learns
    /// the session is gone. A handler removed and added again after the disconnect is invoked again.
    /// </remarks>
    public event Action<SshSessionDisconnectInfo>? Disconnected
    {
        add
        {
            if (value is null)
            {
                return;
            }

            SshSessionDisconnectInfo? latched;
            lock (_disconnectLock)
            {
                latched = _announcedDisconnect;
                if (latched is null)
                {
                    _disconnected += value;
                }
            }

            if (latched is not null)
            {
                try
                {
                    value(latched);
                }
                catch (Exception ex)
                {
                    FileLogger.Error($"[SshShellSession] A late Disconnected subscriber threw ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
                }
            }
        }
        remove
        {
            lock (_disconnectLock)
            {
                _disconnected -= value;
            }
        }
    }

    /// <summary>
    /// Raised when a security-relevant failure occurs. Fired in addition to <see cref="Disconnected"/>.
    /// </summary>
    public event Action<SshSessionSecurityEvent>? SecurityEventOccurred;

    /// <summary>
    /// Raised whenever a session-bound port forward (<c>-L</c>/<c>-D</c>/<c>-R</c>) is added or removed.
    /// </summary>
    public event Action? SessionForwardsChanged;

    /// <summary>Whether the underlying SSH connection is active.</summary>
    public bool IsConnected => _client?.IsConnected == true && Volatile.Read(ref _stream) is not null;

    /// <summary>Exposes the underlying SSH client for multiplexed operations (e.g. health monitoring).</summary>
    public SshClient? Client => _client;

    /// <summary>
    /// Returns negotiated SSH cryptographic and transport diagnostics for the active session,
    /// or <c>null</c> when the session is not connected.
    /// </summary>
    public SshSessionDiagnostics? GetDiagnostics()
    {
        var client = _client;
        if (client is null)
        {
            return null;
        }

        try
        {
            if (!client.IsConnected)
            {
                return null;
            }

            return SshSessionDiagnostics.FromConnectionInfo(client.ConnectionInfo, ActiveForwardedPortCount);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Connects to the SSH server, allocates a PTY, and starts the interactive shell.
    /// A background read loop begins immediately after connection, raising
    /// <see cref="DataReceived"/> for each chunk of output.
    /// </summary>
    /// <param name="connectionParams">SSH connection parameters.</param>
    /// <param name="hostKeyStore">TOFU host key store for server verification.</param>
    /// <param name="hostKeyVerifier">Verifier used when a host key is unknown or changed.</param>
    /// <param name="terminalColumns">Initial terminal width in columns.</param>
    /// <param name="terminalRows">Initial terminal height in rows.</param>
    /// <param name="cancellationToken">Cancellation support.</param>
    public async Task ConnectAsync(
        SshConnectionParams connectionParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        int terminalColumns = 80,
        int terminalRows = 24,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(hostKeyVerifier);

        // Fail fast on a pre-cancelled token: without this, the linked CTS
        // and read-loop Task.Run further down would silently swallow the
        // cancellation, leaving the caller unaware that nothing happened.
        cancellationToken.ThrowIfCancellationRequested();

        lock (_teardownGate)
        {
            if (_teardownStarted)
            {
                throw new InvalidOperationException("Session teardown is in progress.");
            }

            if (_client is not null)
            {
                throw new InvalidOperationException("Session is already connected. Call Disconnect() first.");
            }

            _disconnectNotified = 0;
            _transportArmed = false;
            Volatile.Write(ref _transportLossState, TransportLossNone);
            lock (_disconnectLock)
            {
                _announcedDisconnect = null;
            }
        }

        PinnedFingerprintVerifier pinnedVerifier = await _transport.ResolveHostKeyAsync(
                connectionParams,
                hostKeyStore,
                hostKeyVerifier,
                cancellationToken)
            .ConfigureAwait(false);
        Volatile.Write(ref _resolvedHostKeyVerifier, pinnedVerifier);

        // The host key prompt can stay open for a long time, and the owner may dispose the
        // session while it is: Dispose found nothing to tear down at that point and only
        // marked the session, so the connect used to run on and leave a connected client
        // that nothing owned. Every await of the connect is followed by the same check.
        AbandonConnectIfDisposed(client: null);

        SshClient client = _transport.CreateClient(connectionParams);
        lock (_teardownGate)
        {
            _client = client;
        }

        AbandonConnectIfDisposed(client);

        SshConnectionFactory.AttachPinnedHostKeyVerification(
            client,
            connectionParams,
            pinnedVerifier);

        await SshConnectionFactory.ConnectWithTransportBoundAsync(
                client,
                connectionParams,
                token => _transport.ConnectAsync(client, token),
                cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        AbandonConnectIfDisposed(client);

        ISshShellStream shellStream = _transport.CreateShellStream(client, terminalColumns, terminalRows);
        lock (_streamGate)
        {
            _stream = shellStream;
        }

        AbandonConnectIfDisposed(client);
        StartSessionPortForwards(client, connectionParams);
        AbandonConnectIfDisposed(client);

        // The connect token governs the connect, and nothing after it. Once the
        // shell is up the session is owned through Disconnect/Dispose, which
        // every owner in the application calls; a read loop that also listened
        // to the connect token exited silently when that token was cancelled
        // after a successful connect, with no cleanup and no Disconnected
        // event, leaving a connected client and its key file alive with
        // nothing watching them.
        CancellationTokenSource readCts = new CancellationTokenSource();
        _readCts = readCts;
        _readLoopTask = Task.Run(() => ReadLoopAsync(readCts.Token), readCts.Token);

        // Armed last, once the read loop owns the stream: a transport failure signalled before this
        // point is held by the stream and delivered here, and a transport that died while the shell
        // was being set up has no signal to come, so it is looked for once.
        ArmTransportLossSignal(client, shellStream);
        if (!IsClientConnected(client))
        {
            TryBeginTransportLoss(shellStream, null, TransportLossOriginConnect);
        }

        string? initialInput = SshStartupCommandPolicy.BuildHistorySafeInitialShellInput(
            connectionParams.EnvironmentVariables,
            connectionParams.StartupCommand);
        if (!string.IsNullOrEmpty(initialInput))
        {
            try
            {
                Write(initialInput);
            }
            catch (Exception ex)
            {
                FileLogger.Warn($"[SshShellSession] initial startup command/env write failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }
    }

    /// <summary>Writes raw bytes to the shell's standard input.</summary>
    /// <param name="data">Byte data to send.</param>
    public void Write(byte[] data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        ExceptionDispatchInfo? connectionFailure = null;
        lock (_streamGate)
        {
            ISshShellStream? stream = _stream;
            if (stream is null)
            {
                throw new InvalidOperationException("Session is not connected.");
            }

            try
            {
                stream.Write(data, 0, data.Length);
                stream.Flush();
            }
            catch (SshConnectionException ex)
            {
                connectionFailure = ExceptionDispatchInfo.Capture(ex);
            }
        }

        if (connectionFailure is not null)
        {
            // The SSH library reports a write on a dead transport as a connection exception. The
            // transport is what is looked at, not the exception: it carries no cause worth
            // classifying (the library's own text for it classifies as unknown, which never
            // reconnects). The caller still gets the original failure.
            if (!IsClientConnected(_client))
            {
                TryBeginTransportLoss(null, null, TransportLossOriginWrite);
            }

            connectionFailure.Throw();
        }
    }

    /// <summary>Writes a UTF-8 encoded string to the shell's standard input.</summary>
    /// <param name="text">Text to send.</param>
    public void Write(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Write(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// Sends a terminal window-change request to the server,
    /// notifying it of the new terminal dimensions.
    /// </summary>
    /// <param name="columns">New terminal width in columns.</param>
    /// <param name="rows">New terminal height in rows.</param>
    public void Resize(int columns, int rows)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_streamGate)
        {
            ISshShellStream? stream = _stream;
            if (stream is null)
            {
                throw new InvalidOperationException("Session is not connected.");
            }

            try
            {
                stream.ChangeWindowSize((uint)columns, (uint)rows, 0u, 0u);
            }
            catch (ObjectDisposedException ex)
            {
                Core.Logging.FileLogger.Warn(
                    $"SSH window-change request skipped because the shell stream is disposed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
            catch (InvalidOperationException ex)
            {
                Core.Logging.FileLogger.Warn(
                    $"SSH window-change request failed for {columns}x{rows} ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }
    }

    /// <summary>
    /// Gracefully disconnects the SSH session, stopping the read loop and
    /// closing the shell stream and client connection.
    /// </summary>
    public void Disconnect()
    {
        BeginTeardown(SshSessionDisconnectInfo.Clean(), markDisposed: false, operationName: nameof(Disconnect));
    }

    public void Dispose()
    {
        _output.Release();
        BeginTeardown(null, markDisposed: true, operationName: nameof(Dispose));
    }

    /// <summary>
    /// Ends a connect whose session was disposed while it was awaiting. Releases the
    /// client and stream the teardown could not see when it ran, then throws so the
    /// caller never treats the session as connected.
    /// </summary>
    /// <param name="client">The client created by this connect, if one exists yet.</param>
    private void AbandonConnectIfDisposed(SshClient? client)
    {
        lock (_teardownGate)
        {
            if (!_disposed && !_teardownStarted)
            {
                return;
            }
        }

        CleanupStream();
        SshClient? owned = Interlocked.Exchange(ref _client, null) ?? client;
        if (owned is not null)
        {
            try
            {
                if (owned.IsConnected)
                {
                    owned.Disconnect();
                }

                owned.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // The teardown got to it first.
            }
            catch (Exception ex)
            {
                FileLogger.Debug($"SSH shell client cleanup after a disposed connect suppressed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }

        throw new ObjectDisposedException(nameof(SshShellSession));
    }

    /// <summary>
    /// Background loop that reads data from the shell stream and dispatches it
    /// via the <see cref="DataReceived"/> event. Runs until cancellation or disconnect.
    /// </summary>
    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        // Must stay a private, non-pooled array: an abandoned read (see below) may still
        // write into it after this loop has exited.
        var buffer = new byte[ReadBufferSize];
        SshSessionDisconnectInfo? disconnectInfo = null;
        Exception? disconnectException = null;

        try
        {
            while (!cancellationToken.IsCancellationRequested && !_disposed)
            {
                ISshShellStream? stream = Volatile.Read(ref _stream);
                if (stream is null)
                {
                    break;
                }

                int bytesRead;
                Task<int>? readTask = null;

                try
                {
                    // SSH.NET's ShellStream inherits Stream's default ReadAsync, which ignores the
                    // token once the blocking read is parked, so WaitAsync is what lets a cancel
                    // wake this loop. The abandoned read ends when teardown disposes the stream.
                    // The cancellation continuation normally runs inline on the thread that calls Cancel
                    // (StopReadLoop), so keep the cancel path of this loop cheap.
                    ValueTask<int> pendingRead = stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                    if (pendingRead.IsCompletedSuccessfully)
                    {
                        bytesRead = pendingRead.Result;
                    }
                    else
                    {
                        readTask = pendingRead.AsTask();
                        bytesRead = await readTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (readTask is not null)
                {
                    // Observe a later failure (typically ObjectDisposedException once teardown
                    // disposes the stream) of the abandoned read, so it never reaches the
                    // unobserved task exception hook.
                    _ = readTask.ContinueWith(
                        static t => _ = t.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    throw;
                }
                catch (ObjectDisposedException)
                {
                    if (!_disposed && !cancellationToken.IsCancellationRequested)
                    {
                        disconnectInfo = CreateShellEofDisconnectInfo(_client?.IsConnected == true);
                    }

                    break;
                }

                if (_disposed || cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (bytesRead <= 0)
                {
                    disconnectInfo = CreateShellEofDisconnectInfo(_client?.IsConnected == true);
                    break;
                }

                var chunk = new byte[bytesRead];
                Array.Copy(buffer, chunk, bytesRead);
                _output.Deliver(chunk);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal cancellation during Disconnect/Dispose
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                disconnectException = ex;
            }
        }

        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (disconnectException is not null || disconnectInfo is not null)
        {
            // The loop owns this end: a transport loss requested from now on has nothing left to end.
            Interlocked.Exchange(ref _transportLossState, TransportLossReadLoop);
            CleanupAfterRemoteDisconnect();
        }

        if (disconnectException is not null)
        {
            SshSessionFailureDispatcher.Dispatch(
                disconnectException,
                SecurityEventOccurred,
                NotifyDisconnected);
            return;
        }

        if (disconnectInfo is not null)
        {
            NotifyDisconnected(disconnectInfo);
        }
    }

    internal static SshSessionDisconnectInfo CreateShellEofDisconnectInfo(bool transportConnected)
    {
        if (transportConnected)
        {
            return SshSessionDisconnectInfo.Clean()
                .WithMessageKey(SshDisconnectMessageKeys.MessageKeyRemoteShellExited);
        }

        var failure = new SshFailureInfo(
            SshFailureCode.SessionDisconnected,
            "SSH session disconnected.",
            IsFatal: false);
        return SshSessionDisconnectInfo.FromFailure(failure);
    }

    private void NotifyDisconnected(SshSessionDisconnectInfo disconnectInfo)
    {
        if (Interlocked.Exchange(ref _disconnectNotified, 1) == 0)
        {
            Action<SshSessionDisconnectInfo>? handlers;
            lock (_disconnectLock)
            {
                _announcedDisconnect = disconnectInfo;
                handlers = _disconnected;
            }

            handlers?.Invoke(disconnectInfo);
        }
    }

    private void CleanupAfterRemoteDisconnect()
    {
        DisposeReadLoopCancellationSource();
        Interlocked.Exchange(ref _readLoopTask, null);
        StopSessionPortForwards();
        Volatile.Write(ref _resolvedHostKeyVerifier, null);
        CleanupStream();
        DisconnectClient();
    }

    private void BeginTeardown(
        SshSessionDisconnectInfo? notifyWith,
        bool markDisposed,
        string operationName,
        TransportLoss? loss = null)
    {
        Task? pending;
        lock (_teardownGate)
        {
            if (markDisposed)
            {
                _disposed = true;
            }

            if (_teardownStarted)
            {
                return;
            }

            if (!markDisposed && (_disposed || _client is null))
            {
                return;
            }

            // A loss belongs to the client that was lost: once the session moved on to another
            // client, ending it would tear down a healthy connection.
            if (loss is not null && !ReferenceEquals(_client, loss.Client))
            {
                return;
            }

            if (markDisposed
                && _client is null
                && Volatile.Read(ref _stream) is null
                && _readLoopTask is null
                && _readCts is null)
            {
                return;
            }

            _teardownStarted = true;
            pending = _readLoopTask;
        }

        bool loopExited = StopReadLoop();
        pending = _readLoopTask ?? pending;
        if (loopExited || pending is null || pending.IsCompleted)
        {
            ObserveCompletedReadLoop(pending);
            FinishTeardown(notifyWith, loss);
            return;
        }

        QueueBackgroundTeardown(pending, notifyWith, loss, operationName);
    }

    private void QueueBackgroundTeardown(
        Task pending,
        SshSessionDisconnectInfo? notifyWith,
        TransportLoss? loss,
        string operationName)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                Task timeout = Task.Delay(StopReadLoopFinal, _timeProvider);
                Task completed = await Task.WhenAny(pending, timeout).ConfigureAwait(false);
                if (completed == pending)
                {
                    await ObserveReadLoopAsync(pending).ConfigureAwait(false);
                }
                else
                {
                    Core.Logging.FileLogger.Error(
                        "SshShellSession: read loop is still running after a "
                        + $"{StopReadLoopFinal.TotalSeconds:F0}-second background wait during {operationName}. "
                        + "Underlying SSH.NET pipe may be stuck; task will be leaked.");
                }
            }
            catch (Exception ex)
            {
                Core.Logging.FileLogger.Debug($"SSH shell background teardown suppressed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
            finally
            {
                FinishTeardown(notifyWith, loss);
            }
        });
    }

    private static async Task ObserveReadLoopAsync(Task pending)
    {
        try
        {
            await pending.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"SshShellSession read loop teardown observed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
        }
    }

    private static void ObserveCompletedReadLoop(Task? pending)
    {
        if (pending is null || !pending.IsCompleted)
        {
            return;
        }

        try
        {
            pending.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"SshShellSession read loop teardown observed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
        }
    }

    /// <summary>
    /// The pinned host-key verifier resolved during <see cref="ConnectAsync"/>, available to
    /// companion transports (such as SFTP) that connect to the same host.
    /// </summary>
    public PinnedFingerprintVerifier? ResolvedHostKeyVerifier => Volatile.Read(ref _resolvedHostKeyVerifier);

    /// <summary>Number of active port forwards (-L/-D/-R) attached directly to this shell session.</summary>
    public int ActiveForwardedPortCount
    {
        get
        {
            lock (_teardownGate)
            {
                return _sessionForwardedPorts.Count;
            }
        }
    }

    /// <summary>Descriptions of any configured direct port forwards that failed to start on this session.</summary>
    public IReadOnlyList<string> FailedPortForwards
    {
        get
        {
            lock (_teardownGate)
            {
                return [.. _failedPortForwards];
            }
        }
    }

    /// <summary>Returns immutable snapshots of active direct port forwards bound to this session.</summary>
    public IReadOnlyList<TunnelInfo> GetActiveSessionForwards()
    {
        lock (_teardownGate)
        {
            return [.. _sessionForwardInfos];
        }
    }

    /// <summary>
    /// Hot-adds a direct port forward (<c>-L</c>, <c>-D</c>, or <c>-R</c>) onto this live SSH session
    /// without reconnecting. Local bind addresses are strictly restricted to loopback.
    /// </summary>
    public SshSessionForwardResult AddSessionPortForward(SshSessionForwardRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var client = _client;
        if (_disposed || _teardownStarted || client is null || !client.IsConnected)
        {
            return new SshSessionForwardResult(false, ErrorMessage: "SSH session is not connected.");
        }

        if (!TryBuildSessionForward(request, _sessionForwardServerLabel, out var port, out var info, out _, out var validationError))
        {
            return new SshSessionForwardResult(false, ErrorMessage: validationError);
        }

        // Start outside _teardownGate so a slow bind or remote request cannot deadlock FinishTeardown.
        try
        {
            port!.Exception += (_, args) =>
                FileLogger.Warn($"SshShellSession port forward runtime error ({args.Exception.GetType().Name} HResult=0x{args.Exception.HResult:X8})");
            client.AddForwardedPort(port);
            port.Start();
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"SshShellSession hot port forward failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            DisposeForwardedPortSafely(client, port!);
            return new SshSessionForwardResult(false, ErrorMessage: ex.Message);
        }

        bool abandoned;
        lock (_teardownGate)
        {
            abandoned = _disposed || _teardownStarted || !ReferenceEquals(_client, client);
            if (!abandoned)
            {
                _sessionForwardedPorts.Add(port);
                _sessionForwardInfos.Add(info!);
            }
        }

        if (abandoned)
        {
            DisposeForwardedPortSafely(client, port);
            return new SshSessionForwardResult(false, ErrorMessage: "SSH session closed while starting port forward.");
        }

        RaiseSessionForwardsChanged();
        return new SshSessionForwardResult(true, info);
    }

    /// <summary>
    /// Stops and removes a single session-bound port forward by its <see cref="TunnelInfo.SessionForwardId"/>
    /// without disconnecting the underlying SSH shell session.
    /// </summary>
    public bool RemoveSessionPortForward(string sessionForwardId)
    {
        if (string.IsNullOrWhiteSpace(sessionForwardId))
        {
            return false;
        }

        ForwardedPort? portToRemove = null;
        SshClient? client;
        lock (_teardownGate)
        {
            client = _client;
            int idx = _sessionForwardInfos.FindIndex(i =>
                string.Equals(i.SessionForwardId, sessionForwardId, StringComparison.Ordinal));
            if (idx < 0 || idx >= _sessionForwardedPorts.Count)
            {
                return false;
            }

            portToRemove = _sessionForwardedPorts[idx];
            _sessionForwardedPorts.RemoveAt(idx);
            _sessionForwardInfos.RemoveAt(idx);
        }

        if (client is not null)
        {
            DisposeForwardedPortSafely(client, portToRemove);
        }
        else
        {
            try
            {
                if (portToRemove.IsStarted)
                {
                    portToRemove.Stop();
                }

                portToRemove.Dispose();
            }
            catch (Exception ex)
            {
                FileLogger.Debug($"SSH shell session hot port forward teardown suppressed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }

        RaiseSessionForwardsChanged();
        return true;
    }

    internal static bool TryBuildSessionForward(
        SshSessionForwardRequest request,
        string serverLabel,
        out ForwardedPort? port,
        out TunnelInfo? info,
        out string description,
        out string? errorMessage)
    {
        port = null;
        info = null;
        description = string.Empty;
        errorMessage = null;

        var safeServerLabel = string.IsNullOrWhiteSpace(serverLabel) ? "SSH" : serverLabel;
        var bindAddress = SshLocalForwardSpec.NormalizeLoopbackBindAddress(request.LocalBindHost);
        var forwardId = Guid.NewGuid().ToString("N");

        switch (request.Kind)
        {
            case SshSessionForwardKind.Local:
                if (request.LocalPort is < 1 or > 65535)
                {
                    errorMessage = "Local port must be between 1 and 65535.";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(request.RemoteHost))
                {
                    errorMessage = "Remote host is required for local port forwarding.";
                    return false;
                }

                if (request.RemotePort is < 1 or > 65535)
                {
                    errorMessage = "Remote port must be between 1 and 65535.";
                    return false;
                }

                var trimmedHost = request.RemoteHost.Trim();
                description = $"-L {bindAddress}:{request.LocalPort}:{trimmedHost}:{request.RemotePort}";
                port = new ForwardedPortLocal(
                    bindAddress,
                    (uint)request.LocalPort,
                    ForwardTargetHost.Unbracket(trimmedHost),
                    (uint)request.RemotePort);
                info = TunnelManager.BuildTunnelInfo(
                    safeServerLabel,
                    request.LocalPort,
                    trimmedHost,
                    request.RemotePort,
                    socksProxyPort: 0,
                    remoteBindPort: 0,
                    remoteLocalPort: 0,
                    gatewayRoute: null,
                    label: string.IsNullOrWhiteSpace(request.Label) ? "Session -L" : request.Label.Trim(),
                    localBindHost: bindAddress) with
                {
                    IsSessionBound = true,
                    SessionForwardId = forwardId
                };
                return true;

            case SshSessionForwardKind.DynamicSocks:
                if (request.LocalPort is < 1 or > 65535)
                {
                    errorMessage = "SOCKS5 port must be between 1 and 65535.";
                    return false;
                }

                description = $"-D {bindAddress}:{request.LocalPort}";
                port = new ForwardedPortDynamic(bindAddress, (uint)request.LocalPort);
                info = TunnelManager.BuildTunnelInfo(
                    safeServerLabel,
                    request.LocalPort,
                    remoteHost: string.Empty,
                    remotePort: 0,
                    socksProxyPort: request.LocalPort,
                    remoteBindPort: 0,
                    remoteLocalPort: 0,
                    gatewayRoute: null,
                    label: string.IsNullOrWhiteSpace(request.Label) ? "Session SOCKS5" : request.Label.Trim(),
                    localBindHost: bindAddress) with
                {
                    IsSessionBound = true,
                    SessionForwardId = forwardId
                };
                return true;

            case SshSessionForwardKind.Remote:
                if (request.RemotePort is < 1 or > 65535)
                {
                    errorMessage = "Remote bind port must be between 1 and 65535.";
                    return false;
                }

                var localTarget = request.LocalPort is >= 1 and <= 65535 ? request.LocalPort : request.RemotePort;
                description = $"-R {request.RemotePort}->{localTarget}";
                port = new ForwardedPortRemote(
                    LoopbackBinding.DefaultHost,
                    (uint)request.RemotePort,
                    LoopbackBinding.DefaultHost,
                    (uint)localTarget);
                info = TunnelManager.BuildTunnelInfo(
                    safeServerLabel,
                    localTarget,
                    remoteHost: string.Empty,
                    remotePort: request.RemotePort,
                    socksProxyPort: 0,
                    remoteBindPort: request.RemotePort,
                    remoteLocalPort: localTarget,
                    gatewayRoute: null,
                    label: string.IsNullOrWhiteSpace(request.Label) ? $"Session -R :{request.RemotePort}" : request.Label.Trim()) with
                {
                    IsSessionBound = true,
                    SessionForwardId = forwardId
                };
                return true;

            default:
                errorMessage = "Unsupported port forward mode.";
                return false;
        }
    }

    private void RaiseSessionForwardsChanged()
    {
        try
        {
            SessionForwardsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[SshShellSession] SessionForwardsChanged subscriber failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
        }
    }

    private void StartSessionPortForwards(SshClient client, SshConnectionParams connectionParams)
    {
        _sessionForwardServerLabel = connectionParams.HostKeyVerificationHost;
        if (!client.IsConnected)
        {
            return;
        }

        var started = new List<(ForwardedPort Port, TunnelInfo Info)>();
        var failed = new List<string>();
        var serverLabel = connectionParams.HostKeyVerificationHost;

        if (connectionParams.SocksProxyPort is >= 1 and <= 65535)
        {
            var desc = $"-D {LoopbackBinding.DefaultHost}:{connectionParams.SocksProxyPort}";
            var port = new ForwardedPortDynamic(LoopbackBinding.DefaultHost, (uint)connectionParams.SocksProxyPort);
            var info = TunnelManager.BuildTunnelInfo(
                serverLabel,
                connectionParams.SocksProxyPort,
                remoteHost: string.Empty,
                remotePort: 0,
                socksProxyPort: connectionParams.SocksProxyPort,
                remoteBindPort: 0,
                remoteLocalPort: 0,
                gatewayRoute: null,
                label: "Session SOCKS5") with
            { IsSessionBound = true, SessionForwardId = Guid.NewGuid().ToString("N") };
            TryStartPortForward(client, port, desc, info, started, failed);
        }

        if (connectionParams.RemoteBindPort is >= 1 and <= 65535)
        {
            var localTarget = connectionParams.RemoteLocalPort is >= 1 and <= 65535
                ? connectionParams.RemoteLocalPort
                : connectionParams.RemoteBindPort;
            var desc = $"-R {connectionParams.RemoteBindPort}->{localTarget}";
            var port = new ForwardedPortRemote(
                LoopbackBinding.DefaultHost,
                (uint)connectionParams.RemoteBindPort,
                LoopbackBinding.DefaultHost,
                (uint)localTarget);
            var info = TunnelManager.BuildTunnelInfo(
                serverLabel,
                localTarget,
                remoteHost: string.Empty,
                remotePort: connectionParams.RemoteBindPort,
                socksProxyPort: 0,
                remoteBindPort: connectionParams.RemoteBindPort,
                remoteLocalPort: localTarget,
                gatewayRoute: null,
                label: $"Session -R :{connectionParams.RemoteBindPort}") with
            { IsSessionBound = true, SessionForwardId = Guid.NewGuid().ToString("N") };
            TryStartPortForward(client, port, desc, info, started, failed);
        }

        if (connectionParams.LocalForwards is { Count: > 0 })
        {
            foreach (var raw in connectionParams.LocalForwards)
            {
                if (!SshLocalForwardSpec.TryParse(raw, out var spec) || spec is null)
                {
                    continue;
                }

                var desc = $"-L {spec.ToCanonicalString()}";
                var port = new ForwardedPortLocal(
                    spec.BindAddress,
                    (uint)spec.LocalPort,
                    spec.RemoteHost,
                    (uint)spec.RemotePort);
                var info = TunnelManager.BuildTunnelInfo(
                    serverLabel,
                    spec.LocalPort,
                    spec.RemoteHost,
                    spec.RemotePort,
                    socksProxyPort: 0,
                    remoteBindPort: 0,
                    remoteLocalPort: 0,
                    gatewayRoute: null,
                    label: "Session -L",
                    localBindHost: spec.BindAddress) with
                { IsSessionBound = true, SessionForwardId = Guid.NewGuid().ToString("N") };
                TryStartPortForward(client, port, desc, info, started, failed);
            }
        }

        if (started.Count == 0 && failed.Count == 0)
        {
            return;
        }

        bool abandoned;
        lock (_teardownGate)
        {
            abandoned = _disposed || _teardownStarted;
            if (!abandoned)
            {
                foreach (var item in started)
                {
                    _sessionForwardedPorts.Add(item.Port);
                    _sessionForwardInfos.Add(item.Info);
                }

                if (failed.Count > 0)
                {
                    _failedPortForwards.AddRange(failed);
                }
            }
        }

        if (abandoned)
        {
            foreach (var item in started)
            {
                DisposeForwardedPortSafely(client, item.Port);
            }
        }
        else if (started.Count > 0)
        {
            RaiseSessionForwardsChanged();
        }
    }

    private static void TryStartPortForward(
        SshClient client,
        ForwardedPort port,
        string description,
        TunnelInfo info,
        List<(ForwardedPort Port, TunnelInfo Info)> started,
        List<string> failed)
    {
        try
        {
            port.Exception += (_, args) =>
                FileLogger.Warn($"SshShellSession port forward runtime error ({args.Exception.GetType().Name} HResult=0x{args.Exception.HResult:X8})");
            client.AddForwardedPort(port);
            port.Start();
            started.Add((port, info));
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"SshShellSession direct port forward setup failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            failed.Add($"{description} ({ex.Message})");
            DisposeForwardedPortSafely(client, port);
        }
    }

    private static void DisposeForwardedPortSafely(SshClient client, ForwardedPort port)
    {
        try
        {
            if (port.IsStarted)
            {
                port.Stop();
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup of failed or abandoned port forward.
        }

        try
        {
            client.RemoveForwardedPort(port);
        }
        catch (Exception)
        {
            // Client may already be disconnected or disposed.
        }

        try
        {
            port.Dispose();
        }
        catch (Exception)
        {
            // Ignore disposal races.
        }
    }

    private void StopSessionPortForwards()
    {
        List<ForwardedPort> toStop;
        lock (_teardownGate)
        {
            _sessionForwardInfos.Clear();
            if (_sessionForwardedPorts.Count == 0)
            {
                return;
            }

            toStop = [.. _sessionForwardedPorts];
            _sessionForwardedPorts.Clear();
        }

        foreach (var port in toStop)
        {
            try
            {
                if (port.IsStarted)
                {
                    port.Stop();
                }

                port.Dispose();
            }
            catch (Exception ex)
            {
                FileLogger.Debug($"SSH shell session port forward teardown suppressed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }

        RaiseSessionForwardsChanged();
    }

    private void FinishTeardown(SshSessionDisconnectInfo? notifyWith, TransportLoss? loss)
    {
        DisposeReadLoopCancellationSource();
        Interlocked.Exchange(ref _readLoopTask, null);

        StopSessionPortForwards();
        Volatile.Write(ref _resolvedHostKeyVerifier, null);
        CleanupStream();
        DisconnectClient();

        if (loss is not null)
        {
            AnnounceTransportLoss(notifyWith, loss);
        }
        else if (notifyWith is not null)
        {
            NotifyDisconnected(notifyWith);
        }

        lock (_teardownGate)
        {
            _teardownStarted = false;
        }
    }

    /// <summary>
    /// Signals the read loop to stop and waits briefly for it to complete.
    /// The cancellation source is disposed by the caller after the final wait.
    /// </summary>
    private bool StopReadLoop()
    {
        var cts = _readCts;
        if (cts is null)
        {
            return true;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return _readLoopTask is null || _readLoopTask.IsCompleted;
        }

        var task = _readLoopTask;
        if (task is null)
        {
            return true;
        }

        try
        {
            if (!WaitForReadLoopGraceful(task))
            {
                Core.Logging.FileLogger.Warn(
                    "SshShellSession: read loop did not honour cancellation within "
                    + $"{StopReadLoopGraceful.TotalMilliseconds:F0} ms; will retry during final teardown.");
                return false;
            }
        }
        catch (AggregateException ex) when (ex.InnerExceptions.All(static e => e is OperationCanceledException or ObjectDisposedException))
        {
            // Expected from task cancellation during teardown
        }
        catch (AggregateException ex)
        {
            Core.Logging.FileLogger.Warn($"SshShellSession read loop stop ({ex.GetBaseException().GetType().Name} HResult=0x{ex.GetBaseException().HResult:X8})");
        }

        return true;
    }

    /// <summary>
    /// Waits up to the graceful bound for <paramref name="task"/>. The real clock keeps
    /// the kernel timed wait, which needs no pool thread; a substituted clock uses a
    /// token source on that clock so a test can drive the bound.
    /// </summary>
    /// <returns>True when the task finished within the bound.</returns>
    private bool WaitForReadLoopGraceful(Task task)
    {
        if (ReferenceEquals(_timeProvider, TimeProvider.System))
        {
            return task.Wait(StopReadLoopGraceful);
        }

        using CancellationTokenSource graceful = new(StopReadLoopGraceful, _timeProvider);
        try
        {
            task.Wait(graceful.Token);
            return true;
        }
        catch (OperationCanceledException) when (graceful.IsCancellationRequested)
        {
            return false;
        }
    }

    private void DisposeReadLoopCancellationSource()
    {
        var cts = Interlocked.Exchange(ref _readCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>Closes and disposes the shell stream.</summary>
    private void CleanupStream()
    {
        lock (_streamGate)
        {
            ISshShellStream? stream = _stream;
            _stream = null;
            if (stream is not null)
            {
                try
                {
                    Action<Exception>? failureHandler = Interlocked.Exchange(ref _transportFailedHandler, null);
                    if (failureHandler is not null && stream is ISshShellStreamSignals signals)
                    {
                        signals.TransportFailed -= failureHandler;
                    }

                    stream.Close();
                    stream.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Expected when disposing already-closed resources.
                }
                catch (Exception ex)
                {
                    FileLogger.Debug($"SSH shell stream cleanup suppressed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
                }
            }
        }
    }

    private sealed class SshNetShellStream : ISshShellStream, ISshShellStreamSignals
    {
        private readonly ShellStream _inner;
        private readonly object _signalGate = new();
        private Action<Exception>? _transportFailed;
        private Exception? _latchedFailure;

        public SshNetShellStream(ShellStream inner)
        {
            _inner = inner;

            // The stream's own failure event, and not the client's: the stream stops listening
            // to the session when it is disposed, and it is disposed the moment the shell channel
            // closes. A shell the user exited therefore never reports the close of the
            // connection that follows it, whereas a client-level event would, and would turn
            // "exit, then the device closes the socket" into a dropped session.
            _inner.ErrorOccurred += OnInnerErrorOccurred;
        }

        public event Action<Exception>? TransportFailed
        {
            add
            {
                if (value is null)
                {
                    return;
                }

                Exception? latched;
                lock (_signalGate)
                {
                    latched = _latchedFailure;
                    if (latched is null)
                    {
                        _transportFailed += value;
                    }
                }

                if (latched is not null)
                {
                    RaiseTo(value, latched);
                }
            }
            remove
            {
                lock (_signalGate)
                {
                    _transportFailed -= value;
                }
            }
        }

        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            return _inner.ReadAsync(buffer, cancellationToken);
        }

        public void Write(byte[] data, int offset, int count)
        {
            _inner.Write(data, offset, count);
        }

        public void Flush()
        {
            _inner.Flush();
        }

        public void ChangeWindowSize(uint columns, uint rows, uint width, uint height)
        {
            _inner.ChangeWindowSize(columns, rows, width, height);
        }

        public void Close()
        {
            _inner.Close();
        }

        public void Dispose()
        {
            _inner.ErrorOccurred -= OnInnerErrorOccurred;
            _inner.Dispose();
        }

        private static void RaiseTo(Action<Exception> handler, Exception failure)
        {
            try
            {
                handler(failure);
            }
            catch (Exception ex)
            {
                // This runs on the SSH library's listener thread, or on the subscriber's: an
                // exception leaving it would end the process or skip the library's own cleanup.
                FileLogger.Error($"[SshShellSession] A transport failure subscriber threw ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }

        private void OnInnerErrorOccurred(object? sender, ExceptionEventArgs e)
        {
            try
            {
                Action<Exception>? handlers;
                lock (_signalGate)
                {
                    if (_latchedFailure is not null)
                    {
                        return;
                    }

                    _latchedFailure = e.Exception;
                    handlers = _transportFailed;
                }

                if (handlers is not null)
                {
                    RaiseTo(handlers, e.Exception);
                }
            }
            catch (Exception ex)
            {
                FileLogger.Error($"[SshShellSession] Forwarding a transport failure failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }
    }

    /// <summary>The state a transport loss carries from the claim to the teardown that ends it.</summary>
    /// <param name="Client">The client that was lost.</param>
    /// <param name="Security">The security event the failure carries, if any.</param>
    private sealed record TransportLoss(SshClient Client, SshSessionSecurityEvent? Security);

    private const string TransportLossOriginConnect = "connect";
    private const string TransportLossOriginWrite = "write";
    private const string TransportLossOriginKeepAlive = "keepalive";
    private const string TransportLossOriginStream = "stream";

    /// <summary>
    /// Ends the session when its transport is already gone, so a caller that notices it (a
    /// keepalive tick that finds the connection closed) does not leave the tab connected forever.
    /// The end is announced through <see cref="Disconnected"/> as a transient failure.
    /// </summary>
    /// <returns>
    /// True when the transport is lost and the session is being ended; false when the transport
    /// is up, or when the session already ended or ends some other way.
    /// </returns>
    public bool EndIfTransportLost()
    {
        try
        {
            SshClient? client = _client;
            if (client is null || IsClientConnected(client))
            {
                return false;
            }

            return TryBeginTransportLoss(null, null, TransportLossOriginKeepAlive)
                || Volatile.Read(ref _transportLossState) == TransportLossRequested;
        }
        catch (Exception ex)
        {
            FileLogger.Error($"[SshShellSession] Checking for a lost transport failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            return false;
        }
    }

    private static bool IsClientConnected(SshClient? client)
    {
        try
        {
            return client?.IsConnected == true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private void ArmTransportLossSignal(SshClient client, ISshShellStream shellStream)
    {
        lock (_teardownGate)
        {
            if (_disposed
                || _teardownStarted
                || !ReferenceEquals(_client, client)
                || !ReferenceEquals(Volatile.Read(ref _stream), shellStream))
            {
                return;
            }

            _transportArmed = true;
            if (shellStream is ISshShellStreamSignals signals)
            {
                Action<Exception> handler = cause => TryBeginTransportLoss(shellStream, cause, TransportLossOriginStream);
                _transportFailedHandler = handler;
                signals.TransportFailed += handler;
            }
        }
    }

    /// <summary>
    /// Claims the end of the session for a lost transport and hands the teardown to the pool.
    /// The signal arrives on the SSH library's listener thread, before that thread is marked
    /// finished; the client's own disconnect waits for it, so tearing down inline would wait on
    /// itself. The pool also keeps the caller off the read loop's grace wait.
    /// </summary>
    /// <param name="source">The stream that raised the failure, or null when the caller found the loss itself.</param>
    /// <param name="cause">The failure the library raised, or null when none was.</param>
    /// <param name="origin">Which path found the loss, for the log.</param>
    /// <returns>True when this call claimed the end of the session.</returns>
    private bool TryBeginTransportLoss(ISshShellStream? source, Exception? cause, string origin)
    {
        try
        {
            SshClient client;
            lock (_teardownGate)
            {
                SshClient? current = _client;
                if (_disposed
                    || _teardownStarted
                    || current is null
                    || !_transportArmed
                    || (source is not null && !ReferenceEquals(source, Volatile.Read(ref _stream))))
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _transportLossState, TransportLossRequested, TransportLossNone) != TransportLossNone)
                {
                    return false;
                }

                client = current;
            }

            FileLogger.Warn($"[SshShellSession] The SSH transport was lost (found by the {origin} path); ending the session");
            _ = Task.Run(() => EndSessionAfterTransportLoss(client, cause));
            return true;
        }
        catch (Exception ex)
        {
            FileLogger.Error($"[SshShellSession] Handling a transport loss failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            return false;
        }
    }

    private void EndSessionAfterTransportLoss(SshClient client, Exception? cause)
    {
        try
        {
            SshSessionSecurityEvent? security = null;
            SshSessionDisconnectInfo? disconnect = null;
            if (cause is null)
            {
                disconnect = CreateShellEofDisconnectInfo(transportConnected: false);
            }
            else
            {
                SshSessionFailureDispatcher.Dispatch(cause, found => security = found, found => disconnect = found);
                disconnect = WithLostConnectionCode(disconnect, cause);
            }

            BeginTeardown(disconnect, markDisposed: false, operationName: "TransportLoss", new TransportLoss(client, security));
        }
        catch (Exception ex)
        {
            FileLogger.Error($"[SshShellSession] Ending the session after a transport loss failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");

            // Nothing was torn down: let a later write or keepalive claim the loss again.
            Interlocked.CompareExchange(ref _transportLossState, TransportLossNone, TransportLossRequested);
        }
    }

    /// <summary>
    /// A connection the library reports as lost is a transient end whatever socket error sits under
    /// it. The classifier maps a socket error it has no entry for to an unknown failure, which is
    /// never retried; here the library itself said the connection was lost.
    /// </summary>
    private static SshSessionDisconnectInfo? WithLostConnectionCode(SshSessionDisconnectInfo? classified, Exception cause)
    {
        if (cause is SshConnectionException { DisconnectReason: DisconnectReason.ConnectionLost }
            && classified?.Failure?.Code == SshFailureCode.Unknown)
        {
            return SshSessionDisconnectInfo.FromFailure(new SshFailureInfo(
                SshFailureCode.SessionDisconnected,
                FailureClassifier.SessionDisconnectedMessage,
                IsFatal: false,
                cause));
        }

        return classified;
    }

    /// <summary>
    /// Raises the security event and the disconnect of a lost transport, only while this teardown
    /// is the one that owns the announcement: a user close that got there first announced a clean
    /// end, and a security banner for a connection the user had already closed would be noise.
    /// </summary>
    private void AnnounceTransportLoss(SshSessionDisconnectInfo? disconnect, TransportLoss loss)
    {
        // The read loop always announces once it owns the end, and it knows whether the shell
        // exited cleanly: a loss that lost the race to it must not announce a failure first.
        if (disconnect is null
            || _disposed
            || Volatile.Read(ref _transportLossState) == TransportLossReadLoop
            || Volatile.Read(ref _disconnectNotified) != 0)
        {
            return;
        }

        try
        {
            if (loss.Security is not null)
            {
                SecurityEventOccurred?.Invoke(loss.Security);
            }

            NotifyDisconnected(disconnect);
        }
        catch (Exception ex)
        {
            // A subscriber's failure must not leave the teardown unfinished: the session could
            // never connect again while it believed a teardown was still running.
            FileLogger.Error($"[SshShellSession] A subscriber to the lost transport announcement threw ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
        }
    }

    /// <summary>Disconnects and disposes the SSH client.</summary>
    private void DisconnectClient()
    {
        var client = Interlocked.Exchange(ref _client, null);
        if (client is not null)
        {
            try
            {
                if (client.IsConnected)
                {
                    client.Disconnect();
                }

                client.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Expected when disposing already-closed resources.
            }
            catch (Exception ex)
            {
                FileLogger.Debug($"SSH shell client cleanup suppressed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            }
        }
    }
}
