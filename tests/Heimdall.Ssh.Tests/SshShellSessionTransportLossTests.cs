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

using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using Heimdall.Core.Ssh;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A server that dies without a word (a killed process, a restarted container) never ends the
/// SSH.NET shell stream: its read waits for ever and the tab stays connected. The session now
/// ends itself when the library reports the transport lost, when a write finds it lost, when the
/// keepalive asks, and when it was already lost as the shell came up, and it announces one
/// transient failure, so the existing reconnect chain takes over.
/// </summary>
public sealed class SshShellSessionTransportLossTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task ALostTransportSignal_WhileTheReadIsBlocked_EndsTheSessionWithOneTransientFailure()
    {
        using Rig rig = await Rig.ConnectAsync();

        rig.Client.Connected = false;
        rig.Stream.Raise(new SshConnectionException("lost", DisconnectReason.ConnectionLost));
        await rig.FirstDisconnect.WaitAsync(Backstop);

        SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
        Assert.False(info.IsClean);
        Assert.Equal(SshFailureCode.SessionDisconnected, info.Failure?.Code);
        Assert.True(SshReconnectPolicy.AllowsAutoReconnect(info));
        Assert.Equal(1, rig.Stream.CloseCount);
        Assert.Equal(1, rig.Stream.DisposeCount);
        Assert.True(rig.Client.Disposed);
        Assert.False(rig.Session.IsConnected);
    }

    [Fact]
    public async Task TheSignalTwiceAndAnEndOfStreamAtOnce_AnnounceExactlyOnce()
    {
        for (int round = 0; round < 25; round++)
        {
            using Rig rig = await Rig.ConnectAsync();
            rig.Client.Connected = false;

            await Task.WhenAll(
                Task.Run(() =>
                {
                    rig.Stream.Raise(new SshConnectionException("lost", DisconnectReason.ConnectionLost));
                    rig.Stream.Raise(new SshConnectionException("lost again", DisconnectReason.ConnectionLost));
                }),
                Task.Run(rig.Stream.EndRead));
            await rig.FirstDisconnect.WaitAsync(Backstop);
            await rig.Client.DisposedSignal.WaitAsync(Backstop);
            await Task.Delay(50);

            Assert.Single(rig.Disconnects);
        }
    }

    [Fact]
    public async Task ALocalDisconnect_ThenALateSignal_StaysOneCleanEnd()
    {
        using Rig rig = await Rig.ConnectAsync();

        rig.Session.Disconnect();
        rig.Stream.Raise(new SshConnectionException("lost", DisconnectReason.ConnectionLost));
        bool claimed = rig.TryBeginTransportLoss(null, new SshConnectionException("lost", DisconnectReason.ConnectionLost));
        await Task.Delay(Settle);

        Assert.False(claimed);
        SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
        Assert.True(info.IsClean);
    }

    [Fact]
    public async Task ALossRequestedWhileALocalTeardownRuns_IsRefused()
    {
        using Rig rig = await Rig.ConnectAsync();
        using ManualResetEventSlim release = new(false);
        rig.Stream.CloseGate = release;
        Task disconnecting = Task.Run(rig.Session.Disconnect);
        await rig.Stream.CloseEntered.WaitAsync(Backstop);

        bool claimed = rig.TryBeginTransportLoss(null, new SshConnectionException("lost", DisconnectReason.ConnectionLost));
        release.Set();
        await disconnecting.WaitAsync(Backstop);

        Assert.False(claimed);
        SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
        Assert.True(info.IsClean);
    }

    [Fact]
    public async Task ASignalAfterDispose_AnnouncesNothingAndDoesNotThrow()
    {
        using Rig rig = await Rig.ConnectAsync();
        rig.Session.Dispose();

        Exception? thrown = Record.Exception(() =>
            rig.Stream.Raise(new SshConnectionException("lost", DisconnectReason.ConnectionLost)));
        bool claimed = rig.TryBeginTransportLoss(null, new SshConnectionException("lost", DisconnectReason.ConnectionLost));
        await Task.Delay(Settle);

        Assert.Null(thrown);
        Assert.False(claimed);
        Assert.Empty(rig.Disconnects);
    }

    [Fact]
    public async Task TheSignalReturnsAtOnce_EvenWhileTheClientTakesLongToDispose()
    {
        using Rig rig = await Rig.ConnectAsync();
        using ManualResetEventSlim release = new(false);
        rig.Client.DisposeGate = release;
        rig.Client.Connected = false;

        try
        {
            Stopwatch watch = Stopwatch.StartNew();
            await Task.Run(() => rig.Stream.Raise(new SshConnectionException("lost", DisconnectReason.ConnectionLost)))
                .WaitAsync(TimeSpan.FromSeconds(2));
            watch.Stop();

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"The signal took {watch.ElapsedMilliseconds} ms to return.");
            await rig.Client.DisposeEntered.WaitAsync(Backstop);
            Assert.Empty(rig.Disconnects);
        }
        finally
        {
            release.Set();
        }

        await rig.FirstDisconnect.WaitAsync(Backstop);
        Assert.Single(rig.Disconnects);
    }

    [Fact]
    public async Task ARejectedHostKeySignal_RaisesTheSecurityEventBeforeTheDisconnect()
    {
        using Rig rig = await Rig.ConnectAsync();
        rig.Client.Connected = false;

        rig.Stream.Raise(new HostKeyRejectedException("example.test", 22, "ssh-ed25519", "SHA256:presented", "SHA256:stored"));
        await rig.FirstDisconnect.WaitAsync(Backstop);

        Assert.Equal(["security", "disconnected"], rig.Order);
        SshSessionSecurityEvent security = Assert.Single(rig.Security);
        Assert.Equal(SshFailureCode.HostKeyMismatch, security.Code);
    }

    [Fact]
    public async Task AWriteThatFindsTheTransportDead_RethrowsTheOriginalAndEndsTheSessionOnce()
    {
        using Rig rig = await Rig.ConnectAsync();
        SshConnectionException failure = new("Client not connected.");
        rig.Stream.FlushFailure = failure;
        rig.Client.Connected = false;

        SshConnectionException thrown = Assert.Throws<SshConnectionException>(() => rig.Session.Write("x"));
        await rig.FirstDisconnect.WaitAsync(Backstop);

        Assert.Same(failure, thrown);
        SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
        Assert.Equal(SshFailureCode.SessionDisconnected, info.Failure?.Code);
        Assert.True(SshReconnectPolicy.AllowsAutoReconnect(info));
    }

    [Fact]
    public async Task AWriteFailureWhileTheTransportIsUp_LeavesTheEndToTheReadLoop()
    {
        using Rig rig = await Rig.ConnectAsync();
        rig.Stream.FlushFailure = new SshConnectionException("channel failure");

        Assert.Throws<SshConnectionException>(() => rig.Session.Write("x"));
        await Task.Delay(Settle);

        Assert.Empty(rig.Disconnects);
    }

    [Fact]
    public async Task EndIfTransportLost_IsTrueOnceTheTransportIsGone_FalseWhileUpAndAfterAClose()
    {
        using Rig rig = await Rig.ConnectAsync();
        Assert.False(rig.Session.EndIfTransportLost());

        rig.Client.Connected = false;
        Assert.True(rig.Session.EndIfTransportLost());
        await rig.FirstDisconnect.WaitAsync(Backstop);
        Assert.Single(rig.Disconnects);

        using Rig closed = await Rig.ConnectAsync();
        closed.Session.Disconnect();
        closed.Client.Connected = false;
        Assert.False(closed.Session.EndIfTransportLost());
    }

    [Fact]
    public async Task AfterALoss_AWriteThrowsNotConnected_AndNothingIsAnnouncedTwice()
    {
        using Rig rig = await Rig.ConnectAsync();
        rig.Client.Connected = false;
        rig.Stream.Raise(new SshConnectionException("lost", DisconnectReason.ConnectionLost));
        await rig.FirstDisconnect.WaitAsync(Backstop);
        await rig.Client.DisposedSignal.WaitAsync(Backstop);

        Assert.Throws<InvalidOperationException>(() => rig.Session.Write("x"));
        rig.Session.Disconnect();
        await Task.Delay(Settle);

        Assert.Single(rig.Disconnects);
    }

    [Fact]
    public async Task ASignalFromAStreamTheSessionLeft_IsIgnoredAndItsHandlerIsRemoved()
    {
        SignalingShellStream first = new();
        SignalingShellStream second = new();
        Queue<SignalingShellStream> streams = new([first, second]);
        Queue<LossClient> clients = new([new LossClient(), new LossClient()]);
        List<SshSessionDisconnectInfo> disconnects = [];
        using SshShellSession session = new(null, TransportFor(() => streams.Dequeue(), () => clients.Dequeue()));
        session.Disconnected += info =>
        {
            lock (disconnects)
            {
                disconnects.Add(info);
            }
        };

        await session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance);
        session.Disconnect();
        await session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance);
        bool claimed = TryBeginTransportLoss(session, first, new SshConnectionException("lost", DisconnectReason.ConnectionLost));
        await Task.Delay(Settle);

        Assert.False(claimed);
        Assert.Equal(0, first.HandlerCount);
        Assert.Equal(1, second.HandlerCount);
        Assert.True(session.IsConnected);
        Assert.Single(disconnects);
    }

    [Theory]
    [InlineData(SocketError.ConnectionAborted, SshFailureCode.SessionDisconnected)]
    [InlineData(SocketError.NetworkDown, SshFailureCode.SessionDisconnected)]
    [InlineData(SocketError.Shutdown, SshFailureCode.SessionDisconnected)]
    [InlineData(SocketError.ConnectionReset, SshFailureCode.NetworkReset)]
    [InlineData(SocketError.TimedOut, SshFailureCode.NetworkTimedOut)]
    public async Task ALostConnectionOverASocketError_IsClassifiedForTheReconnectPolicy(SocketError error, SshFailureCode expected)
    {
        using Rig rig = await Rig.ConnectAsync();
        rig.Client.Connected = false;

        rig.Stream.Raise(new SshConnectionException("lost", DisconnectReason.ConnectionLost, new SocketException((int)error)));
        await rig.FirstDisconnect.WaitAsync(Backstop);

        SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
        Assert.Equal(expected, info.Failure?.Code);
        Assert.True(SshReconnectPolicy.AllowsAutoReconnect(info));
    }

    [Fact]
    public async Task AFailureSignalledWhileTheShellIsCreated_IsDeliveredOnceTheSessionListens()
    {
        AdapterBackedStream stream = new();
        LossClient client = new();
        List<SshSessionDisconnectInfo> disconnects = [];
        TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SshShellSession session = new(
            null,
            TransportFor(
                () =>
                {
                    stream.RaiseLibraryFailure(new SshConnectionException("lost", DisconnectReason.ConnectionLost));
                    return stream;
                },
                () => client));
        session.Disconnected += info =>
        {
            lock (disconnects)
            {
                disconnects.Add(info);
            }

            first.TrySetResult();
        };

        await session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance);
        await first.Task.WaitAsync(Backstop);
        await Task.Delay(50);

        SshSessionDisconnectInfo info = Assert.Single(disconnects);
        Assert.Equal(SshFailureCode.SessionDisconnected, info.Failure?.Code);
    }

    [Fact]
    public async Task ATransportThatWasAlreadyDeadWhenTheShellCameUp_EndsTheSessionWithoutAnySignal()
    {
        SignalingShellStream stream = new();
        LossClient client = new();
        List<SshSessionDisconnectInfo> disconnects = [];
        TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SshShellSession session = new(
            null,
            TransportFor(
                () =>
                {
                    client.Connected = false;
                    return stream;
                },
                () => client));
        session.Disconnected += info =>
        {
            lock (disconnects)
            {
                disconnects.Add(info);
            }

            first.TrySetResult();
        };

        await session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance);
        await first.Task.WaitAsync(Backstop);
        await Task.Delay(50);

        SshSessionDisconnectInfo info = Assert.Single(disconnects);
        Assert.Equal(SshFailureCode.SessionDisconnected, info.Failure?.Code);
    }

    [Fact]
    public async Task ASignalWhilePortForwardsStart_WaitsForTheConnectToFinish()
    {
        AdapterBackedStream stream = new();
        LossClient client = new();
        int disconnectsDuringConnect = 0;
        int disconnects = 0;
        bool streamCreated = false;
        bool signalled = false;
        TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnIsConnectedRead = () =>
        {
            if (!Volatile.Read(ref streamCreated) || Interlocked.Exchange(ref signalled, true))
            {
                return;
            }

            stream.RaiseLibraryFailure(new SshConnectionException("lost", DisconnectReason.ConnectionLost));
            Thread.Sleep(Settle);
            disconnectsDuringConnect = Volatile.Read(ref disconnects);
        };
        using SshShellSession session = new(
            null,
            TransportFor(
                () =>
                {
                    Volatile.Write(ref streamCreated, true);
                    return stream;
                },
                () => client));
        session.Disconnected += _ =>
        {
            Interlocked.Increment(ref disconnects);
            first.TrySetResult();
        };

        await session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance);
        await first.Task.WaitAsync(Backstop);
        await Task.Delay(50);

        Assert.True(Volatile.Read(ref signalled));
        Assert.Equal(0, disconnectsDuringConnect);
        Assert.Equal(1, Volatile.Read(ref disconnects));
        Assert.Equal(1, stream.CloseCount);
        Assert.False(session.IsConnected);
    }

    [Fact]
    public async Task ADisconnectedSubscriberThatThrows_NeitherEscapesNorBlocksAReconnect()
    {
        SignalingShellStream first = new();
        SignalingShellStream second = new();
        Queue<SignalingShellStream> streams = new([first, second]);
        LossClient lost = new();
        Queue<LossClient> clients = new([lost, new LossClient()]);
        TaskCompletionSource thrownFrom = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SshShellSession session = new(null, TransportFor(() => streams.Dequeue(), () => clients.Dequeue()));
        Action<SshSessionDisconnectInfo> throwing = _ =>
        {
            thrownFrom.TrySetResult();
            throw new InvalidOperationException("subscriber failure");
        };
        session.Disconnected += throwing;
        await session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance);
        lost.Connected = false;

        Exception? raised = Record.Exception(
            () => first.Raise(new SshConnectionException("lost", DisconnectReason.ConnectionLost)));
        await thrownFrom.Task.WaitAsync(Backstop);
        await lost.DisposedSignal.WaitAsync(Backstop);
        session.Disconnected -= throwing;

        Assert.Null(raised);
        Assert.Equal(1, first.CloseCount);
        Assert.Equal(1, first.DisposeCount);
        Exception? reconnect = null;
        for (int attempt = 0; attempt < 100; attempt++)
        {
            reconnect = await Record.ExceptionAsync(
                () => session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance));
            if (reconnect is not InvalidOperationException)
            {
                break;
            }

            await Task.Delay(20);
        }

        Assert.Null(reconnect);
        Assert.True(session.IsConnected);
    }

    [Fact]
    public async Task AClientWhoseStateCannotBeRead_StillLetsAWriteRethrowItsOwnFailure()
    {
        using Rig rig = await Rig.ConnectAsync();
        SshConnectionException failure = new("Client not connected.");
        rig.Stream.FlushFailure = failure;
        rig.Client.StateReadFailure = new ObjectDisposedException("client");

        SshConnectionException thrown = Assert.Throws<SshConnectionException>(() => rig.Session.Write("x"));
        Exception? checkFailure = Record.Exception(() => rig.Session.EndIfTransportLost());
        await rig.FirstDisconnect.WaitAsync(Backstop);

        Assert.Same(failure, thrown);
        Assert.Null(checkFailure);
        Assert.Single(rig.Disconnects);
    }

    [Fact]
    public async Task AWriteThatFailsBecauseTheStreamWasDisposed_LeavesTheEndToTheReadLoop()
    {
        using Rig rig = await Rig.ConnectAsync();
        rig.Stream.FlushFailure = new ObjectDisposedException("stream");
        rig.Client.Connected = false;

        Assert.Throws<ObjectDisposedException>(() => rig.Session.Write("x"));
        await Task.Delay(Settle);

        Assert.Empty(rig.Disconnects);
    }

    [Fact]
    public async Task KeepAliveFindingTheTransportLostWhileTheReadLoopOwnsTheEnd_ChangesNothing()
    {
        using Rig rig = await Rig.ConnectAsync();
        using ManualResetEventSlim release = new(false);
        rig.Stream.CloseGate = release;

        rig.Stream.EndRead();
        await rig.Stream.CloseEntered.WaitAsync(Backstop);
        rig.Client.Connected = false;
        bool taken = rig.Session.EndIfTransportLost();
        release.Set();
        await rig.FirstDisconnect.WaitAsync(Backstop);
        await Task.Delay(50);

        Assert.False(taken);
        SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
        Assert.True(info.IsClean);
    }

    [Fact]
    public async Task ALossOfAnEarlierClient_NeverTearsDownTheClientThatReplacedIt()
    {
        SignalingShellStream first = new();
        SignalingShellStream second = new();
        Queue<SignalingShellStream> streams = new([first, second]);
        LossClient lost = new();
        LossClient replacement = new();
        Queue<LossClient> clients = new([lost, replacement]);
        List<SshSessionDisconnectInfo> disconnects = [];
        using SshShellSession session = new(null, TransportFor(() => streams.Dequeue(), () => clients.Dequeue()));
        session.Disconnected += info =>
        {
            lock (disconnects)
            {
                disconnects.Add(info);
            }
        };
        await session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance);
        session.Disconnect();
        await session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance);

        EndSessionAfterTransportLoss(session, lost, new SshConnectionException("lost", DisconnectReason.ConnectionLost));
        await Task.Delay(Settle);

        Assert.True(session.IsConnected);
        Assert.False(replacement.Disposed);
        Assert.Single(disconnects);
    }

    [Fact]
    public async Task ARejectedHostKeyLossAfterALocalClose_RaisesNoSecurityEvent()
    {
        using Rig rig = await Rig.ConnectAsync();
        rig.Session.Disconnect();

        EndSessionAfterTransportLoss(
            rig.Session,
            rig.Client,
            new HostKeyRejectedException("example.test", 22, "ssh-ed25519", "SHA256:presented", "SHA256:stored"));
        await Task.Delay(Settle);

        Assert.Empty(rig.Security);
        SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
        Assert.True(info.IsClean);
    }

    [Theory]
    [InlineData(SocketError.NetworkReset)]
    [InlineData(SocketError.NotConnected)]
    public async Task ALostConnectionOverFurtherSocketErrors_IsAlsoTransient(SocketError error)
    {
        using Rig rig = await Rig.ConnectAsync();
        rig.Client.Connected = false;

        rig.Stream.Raise(new SshConnectionException("lost", DisconnectReason.ConnectionLost, new SocketException((int)error)));
        await rig.FirstDisconnect.WaitAsync(Backstop);

        SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
        Assert.Equal(SshFailureCode.SessionDisconnected, info.Failure?.Code);
        Assert.True(SshReconnectPolicy.AllowsAutoReconnect(info));
    }

    [Fact]
    public async Task AConnectionFailureThatIsNotALostConnection_KeepsItsUnknownClassification()
    {
        using Rig rig = await Rig.ConnectAsync();
        rig.Client.Connected = false;

        rig.Stream.Raise(new SshConnectionException(
            "protocol",
            DisconnectReason.ProtocolError,
            new SocketException((int)SocketError.ConnectionAborted)));
        await rig.FirstDisconnect.WaitAsync(Backstop);

        SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
        Assert.Equal(SshFailureCode.Unknown, info.Failure?.Code);
        Assert.False(SshReconnectPolicy.AllowsAutoReconnect(info));
    }

    [Fact]
    public async Task ALossRacingTheReadLoopsOwnEnd_NeverAnnouncesAFailureBeforeTheCleanExit()
    {
        for (int round = 0; round < 15; round++)
        {
            using Rig rig = await Rig.ConnectAsync();
            using ManualResetEventSlim closeGate = new(false);
            using ManualResetEventSlim disposeGate = new(false);
            rig.Stream.CloseGate = closeGate;
            rig.Client.DisposeGate = disposeGate;

            rig.Stream.EndRead();
            await rig.Stream.CloseEntered.WaitAsync(Backstop);
            Task loss = Task.Run(() => EndSessionAfterTransportLoss(rig.Session, rig.Client, null));
            await Task.Delay(20);
            closeGate.Set();
            await Task.WhenAny(loss, Task.Delay(200));
            disposeGate.Set();
            await loss.WaitAsync(Backstop);
            await rig.FirstDisconnect.WaitAsync(Backstop);
            await Task.Delay(50);

            SshSessionDisconnectInfo info = Assert.Single(rig.Disconnects);
            Assert.True(info.IsClean);
        }
    }

    [Fact]
    public async Task TheAnnouncementItself_IsRaisedOnlyOncePerConnection()
    {
        using Rig rig = await Rig.ConnectAsync();
        MethodInfo? notify = typeof(SshShellSession).GetMethod("NotifyDisconnected", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(notify);

        notify!.Invoke(rig.Session, [SshSessionDisconnectInfo.Clean()]);
        notify.Invoke(rig.Session, [SshSessionDisconnectInfo.Clean()]);

        Assert.Single(rig.Disconnects);
    }

    private static bool TryBeginTransportLoss(SshShellSession session, ISshShellStream? source, Exception? cause)
    {
        MethodInfo? method = typeof(SshShellSession).GetMethod(
            "TryBeginTransportLoss",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return Assert.IsType<bool>(method!.Invoke(session, [source, cause, "test"]));
    }

    private static void EndSessionAfterTransportLoss(SshShellSession session, SshClient client, Exception? cause)
    {
        MethodInfo? method = typeof(SshShellSession).GetMethod(
            "EndSessionAfterTransportLoss",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        method!.Invoke(session, [client, cause]);
    }

    private static SshShellSession.Transport TransportFor(
        Func<ISshShellStream> createStream,
        Func<SshClient> createClient) =>
        SshShellSession.Transport.Default with
        {
            ResolveHostKeyAsync = static (parameters, _, _, _) => Task.FromResult(
                new PinnedFingerprintVerifier(parameters.Host, parameters.Port, "SHA256:pinned")),
            CreateClient = _ => createClient(),
            ConnectAsync = static (_, _) => Task.CompletedTask,
            CreateShellStream = (_, _, _) => createStream()
        };

    private static SshConnectionParams ConnectionParams() =>
        new()
        {
            Host = "example.test",
            Port = 22,
            Username = "user",
            Password = "secret"
        };

    /// <summary>One connected session over a signalling stream and a client the test can kill.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly object _gate = new();

        private Rig(SignalingShellStream stream, LossClient client)
        {
            Stream = stream;
            Client = client;
            Session = new SshShellSession(null, TransportFor(() => stream, () => client));
            Session.Disconnected += info =>
            {
                lock (_gate)
                {
                    Disconnects.Add(info);
                    Order.Add("disconnected");
                }

                FirstDisconnectSource.TrySetResult();
            };
            Session.SecurityEventOccurred += found =>
            {
                lock (_gate)
                {
                    Security.Add(found);
                    Order.Add("security");
                }
            };
        }

        public SignalingShellStream Stream { get; }

        public LossClient Client { get; }

        public SshShellSession Session { get; }

        public List<SshSessionDisconnectInfo> Disconnects { get; } = [];

        public List<SshSessionSecurityEvent> Security { get; } = [];

        public List<string> Order { get; } = [];

        public Task FirstDisconnect => FirstDisconnectSource.Task;

        private TaskCompletionSource FirstDisconnectSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static async Task<Rig> ConnectAsync()
        {
            Rig rig = new(new SignalingShellStream(), new LossClient());
            await rig.Session.ConnectAsync(ConnectionParams(), new HostKeyStore(), NeverAskedVerifier.Instance);
            await rig.Stream.FirstReadStarted.WaitAsync(Backstop);
            return rig;
        }

        public bool TryBeginTransportLoss(ISshShellStream? source, Exception? cause) =>
            SshShellSessionTransportLossTests.TryBeginTransportLoss(Session, source, cause);

        public void Dispose() => Session.Dispose();
    }

    /// <summary>A shell stream whose read waits until the session cancels it or the test ends it.</summary>
    private class SignalingShellStream : ISshShellStream, ISshShellStreamSignals
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource<int> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closeEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action<Exception>? _failed;
        private int _adds;
        private int _removes;
        private int _closeCount;
        private int _disposeCount;

        public event Action<Exception>? TransportFailed
        {
            add
            {
                Interlocked.Increment(ref _adds);
                lock (_gate)
                {
                    _failed += value;
                }
            }
            remove
            {
                Interlocked.Increment(ref _removes);
                lock (_gate)
                {
                    _failed -= value;
                }
            }
        }

        public Exception? FlushFailure { get; set; }

        public ManualResetEventSlim? CloseGate { get; set; }

        public Task FirstReadStarted => _firstRead.Task;

        public Task CloseEntered => _closeEntered.Task;

        public int HandlerCount => Volatile.Read(ref _adds) - Volatile.Read(ref _removes);

        public int CloseCount => Volatile.Read(ref _closeCount);

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public void Raise(Exception failure)
        {
            Action<Exception>? handlers;
            lock (_gate)
            {
                handlers = _failed;
            }

            handlers?.Invoke(failure);
        }

        public void EndRead() => _end.TrySetResult(0);

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            _firstRead.TrySetResult();
            using CancellationTokenRegistration registration = cancellationToken.Register(
                static state => ((TaskCompletionSource<int>)state!).TrySetCanceled(),
                _end);
            return await _end.Task.ConfigureAwait(false);
        }

        public void Write(byte[] data, int offset, int count)
        {
        }

        public void Flush()
        {
            if (FlushFailure is not null)
            {
                throw FlushFailure;
            }
        }

        public void ChangeWindowSize(uint columns, uint rows, uint width, uint height)
        {
        }

        public void Close()
        {
            Interlocked.Increment(ref _closeCount);
            _closeEntered.TrySetResult();
            CloseGate?.Wait();
        }

        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }

    /// <summary>
    /// A shell stream backed by the session's real SSH.NET adapter for the failure signal, with a
    /// read that waits until the session cancels it.
    /// </summary>
    private sealed class AdapterBackedStream : ISshShellStream, ISshShellStreamSignals
    {
        private readonly SshNetShellStreamProbe _probe = new();
        private readonly TaskCompletionSource<int> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _closeCount;

        public event Action<Exception>? TransportFailed
        {
            add => _probe.TransportFailed += value;
            remove => _probe.TransportFailed -= value;
        }

        public int CloseCount => Volatile.Read(ref _closeCount);

        public void RaiseLibraryFailure(Exception failure) => _probe.RaiseLibraryFailure(failure);

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            using CancellationTokenRegistration registration = cancellationToken.Register(
                static state => ((TaskCompletionSource<int>)state!).TrySetCanceled(),
                _end);
            return await _end.Task.ConfigureAwait(false);
        }

        public void Write(byte[] data, int offset, int count)
        {
        }

        public void Flush()
        {
        }

        public void ChangeWindowSize(uint columns, uint rows, uint width, uint height)
        {
        }

        public void Close() => Interlocked.Increment(ref _closeCount);

        public void Dispose()
        {
        }
    }

    /// <summary>A client that reports whatever connection state the test sets, and can be slow to dispose.</summary>
    private sealed class LossClient : SshClient
    {
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposeEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _connected = true;
        private volatile bool _isDisposed;

        public LossClient()
            : base(new ConnectionInfo("example.test", 22, "user", new NoneAuthenticationMethod("user")))
        {
        }

        public bool Connected
        {
            get => _connected;
            set => _connected = value;
        }

        public Exception? StateReadFailure { get; set; }

        public Action? OnIsConnectedRead { get; set; }

        public ManualResetEventSlim? DisposeGate { get; set; }

        public bool Disposed => _isDisposed;

        public Task DisposedSignal => _disposed.Task;

        public Task DisposeEntered => _disposeEntered.Task;

        public override bool IsConnected
        {
            get
            {
                OnIsConnectedRead?.Invoke();
                if (StateReadFailure is not null)
                {
                    throw StateReadFailure;
                }

                return _connected && !_isDisposed;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposeEntered.TrySetResult();
                DisposeGate?.Wait();
                _isDisposed = true;
                _disposed.TrySetResult();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class NeverAskedVerifier : IHostKeyVerifier
    {
        public static NeverAskedVerifier Instance { get; } = new();

        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("The host key is pinned before the handshake in these tests.");
    }
}
