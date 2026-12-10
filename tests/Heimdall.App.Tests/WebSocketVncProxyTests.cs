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
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// The proxy end to end, through a real WebSocket client on a real loopback listener: who may
/// connect (the token and the page's origin), what happens when the VNC server cannot be reached,
/// and that one bad request does not stop the proxy serving the next.
/// </summary>
public sealed class WebSocketVncProxyTests
{
    private const string PageOrigin = "https://heimdall-vnc.local";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    // Far above the longest refusal a loaded machine takes, far below the host's hang detector.
    private static readonly TimeSpan RefusalPatience = TimeSpan.FromSeconds(60);

    private const int RelayedPayloadLength = 16;

    private static readonly TimeSpan AdvancePollInterval = TimeSpan.FromMilliseconds(1);

    private static readonly byte[] Banner = Encoding.ASCII.GetBytes("RFB 003.008\n");

    // ---- S3-2: the token and the origin ----

    // Kills: a token that is not random per proxy (a constant, or the port), or one that is not
    // the 32 bytes the design names.
    [Fact]
    public void TheToken_IsRandomPerProxy_AndThirtyTwoBytesOfBase64Url()
    {
        using var first = new WebSocketVncProxy("127.0.0.1", 1);
        using var second = new WebSocketVncProxy("127.0.0.1", 1);

        Assert.NotEqual(first.Token, second.Token);
        Assert.Matches(new Regex("^[A-Za-z0-9_-]{43}$"), first.Token);
        Assert.EndsWith("/" + first.Token, first.WebSocketUrl, StringComparison.Ordinal);
    }

    // noVNC logs the URL it connects to and the page's console reaches the log file: the token
    // would sit in a file that is read and shared long after the proxy is gone.
    // Kills: the redaction removed.
    [Fact]
    public void TheToken_IsBlankedInALoggedText()
    {
        using var proxy = new WebSocketVncProxy("127.0.0.1", 1);

        string logged = WebSocketVncProxy.RedactToken($"connecting to {proxy.WebSocketUrl}", proxy.Token);

        Assert.DoesNotContain(proxy.Token, logged, StringComparison.Ordinal);
        Assert.Equal($"connecting to ws://127.0.0.1:{proxy.ListenPort}/{WebSocketVncProxy.RedactedToken}", logged);
        Assert.Equal("nothing to hide", WebSocketVncProxy.RedactToken("nothing to hide", null));
    }

    // A client that does not hold the token never reaches the target, whatever else it sends.
    // Kills: the token check removed (the connect then succeeds with the page's origin).
    [Theory]
    [InlineData("wrong")]
    [InlineData("")]
    [InlineData("suffix")]
    [InlineData("prefix")]
    public async Task AClientWithoutTheToken_GetsForbidden(string variant)
    {
        using var server = new FakeVncServer();
        using var proxy = StartProxy(server.Port);

        string path = variant switch
        {
            "wrong" => new string('A', proxy.Token.Length),
            "" => string.Empty,
            "suffix" => proxy.Token + "x",
            _ => proxy.Token[..^1],
        };

        var (status, connected) = await TryConnectAsync(
            $"ws://127.0.0.1:{proxy.ListenPort}/{path}", PageOrigin);

        Assert.False(connected);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(0, server.Accepted);
    }

    [Fact]
    public async Task AClientWithTheToken_AndThePageOrigin_ConnectsAndReceivesTheServersBanner()
    {
        using var server = new FakeVncServer();
        using var proxy = StartProxy(server.Port);

        using var client = await ConnectAsync(proxy.WebSocketUrl, PageOrigin);

        Assert.Equal(WebSocketState.Open, client.State);
        Assert.Equal(Banner, await ReadAsync(client, Banner.Length));
    }

    // A wrong password reconnects on the same proxy: the token must outlive the first connection.
    // Kills: a token spent by its first use.
    [Fact]
    public async Task TheToken_StaysValidForALaterConnectionOnTheSameProxy()
    {
        using var server = new FakeVncServer();
        using var proxy = StartProxy(server.Port);

        using (var first = await ConnectAsync(proxy.WebSocketUrl, PageOrigin))
        {
            Assert.Equal(Banner, await ReadAsync(first, Banner.Length));
            await first.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None);
        }

        using var second = await ConnectAsync(proxy.WebSocketUrl, PageOrigin);
        Assert.Equal(Banner, await ReadAsync(second, Banner.Length));
    }

    // The token alone is not enough: another loopback page that learned it still has the wrong
    // origin. Kills: the loopback allowlist the origin check used to carry.
    [Theory]
    [InlineData("http://localhost")]
    [InlineData("http://127.0.0.1:8088")]
    [InlineData("https://localhost")]
    [InlineData("")]
    public async Task AClientWithTheToken_ButNotThePageOrigin_GetsForbidden(string origin)
    {
        using var server = new FakeVncServer();
        using var proxy = StartProxy(server.Port);

        var (status, connected) = await TryConnectAsync(proxy.WebSocketUrl, origin);

        Assert.False(connected);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(0, server.Accepted);
    }

    // ---- R3-1: why the server could not be reached ----

    // Kills: one reason for every failure.
    [Fact]
    public async Task ARefusedTarget_RaisesRefused()
    {
        VncTargetFailure failure = await FailureOfAsync(
            (_, _, _) => throw new SocketException((int)SocketError.ConnectionRefused),
            TimeSpan.FromSeconds(30));

        Assert.Equal(VncTargetFailure.Refused, failure);
    }

    // Kills: the timeout reported as the generic failure, or no timeout at all (the connector
    // below never returns, so the proxy would wait for it).
    [Fact]
    public async Task ATargetThatNeverAnswers_RaisesTimedOut_AfterTheConnectTimeout()
    {
        VncTargetFailure failure = await FailureOfAsync(
            async (_, _, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Stream.Null;
            },
            TimeSpan.FromMilliseconds(150));

        Assert.Equal(VncTargetFailure.TimedOut, failure);
    }

    [Theory]
    [InlineData(SocketError.HostUnreachable)]
    [InlineData(SocketError.NetworkUnreachable)]
    [InlineData(SocketError.HostNotFound)]
    public async Task AnUnreachableTarget_RaisesUnreachable(SocketError error)
    {
        VncTargetFailure failure = await FailureOfAsync(
            (_, _, _) => throw new SocketException((int)error),
            TimeSpan.FromSeconds(30));

        Assert.Equal(VncTargetFailure.Unreachable, failure);
    }

    [Fact]
    public void TheConnectTimeout_IsTenSeconds()
    {
        Assert.Equal(10, WebSocketVncProxy.TargetConnectTimeoutSeconds);
    }

    [Fact]
    public async Task ARefusedConnect_ToARealClosedPort_RaisesRefused()
    {
        // The default connector, on a port nothing listens on: the real mapping, not a stand-in.
        // The port stays bound, and not listening, for the whole test: nothing else can take it
        // (a listener stopped before the connect leaves a port another test may bind), and the
        // connect is refused.
        using var closed = new ClosedLoopbackPort();

        VncTargetFailure failure = await FailureOfDefaultConnectorAsync(closed.Port);

        Assert.Equal(VncTargetFailure.Refused, failure);
    }

    // ---- R3-7: one failed request does not end the proxy ----

    // An upgrade request that cannot be accepted (no WebSocket key) used to end the accept loop;
    // the next connect then waited on a proxy nobody served.
    // Kills: the per-request catch removed.
    [Fact]
    public async Task AnAbortedUpgrade_DoesNotStopTheProxyServingTheNextClient()
    {
        using var server = new FakeVncServer();
        using var proxy = StartProxy(server.Port);

        using (var raw = new TcpClient())
        {
            using var bound = new CancellationTokenSource(Patience);
            await raw.ConnectAsync(IPAddress.Loopback, proxy.ListenPort, bound.Token);
            string request =
                $"GET /{proxy.Token} HTTP/1.1\r\nHost: 127.0.0.1:{proxy.ListenPort}\r\n"
                + "Upgrade: websocket\r\nConnection: Upgrade\r\n"
                + $"Origin: {PageOrigin}\r\n\r\n";
            await raw.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request), bound.Token);
            await raw.GetStream().FlushAsync(bound.Token);
        }

        using var client = await ConnectAsync(proxy.WebSocketUrl, PageOrigin);

        Assert.Equal(WebSocketState.Open, client.State);
        Assert.Equal(Banner, await ReadAsync(client, Banner.Length));
    }

    // ---- the end of a session: the WebSocket is ended by the session's teardown, and only there ----
    //
    // The proxy once handed its own cancellation token to the WebSocket's receive and send. Cancelling
    // it ran the WebSocket's abort inline on the cancelling thread (the caller of Dispose, the UI
    // thread in the application), while the teardown of the session closed the same WebSocket from
    // a pool thread: two locks taken in opposite orders, and both threads waited forever. The race
    // is not reproduced by luck here; the structure that makes it impossible is proved with a
    // WebSocket that records every call.

    // Kills: the teardown closing the WebSocket unconditionally (a close waits on the pending
    // receive, which only an abort ends).
    [Fact]
    public async Task ACancelledSession_AbortsTheWebSocket_AndNeverClosesItWhileAReceiveIsPending()
    {
        await using var session = await LiveSession.StartAsync();

        session.Cancel();
        await session.Task.WaitAsync(Patience);

        Assert.Equal(1, session.Socket.AbortCount);
        Assert.Equal(0, session.Socket.CloseCount);
        Assert.Equal(0, session.Socket.CloseOutputCount);
        Assert.Equal(1, session.Socket.DisposeCount);
        Assert.True(session.Socket.LastReceive!.IsCompleted, "the receive relay did not end");
        Assert.True(session.Target.ReadEnded, "the send relay is still in a read");
        Assert.True(session.Target.Disposed);
    }

    // Kills: the proxy token handed to the WebSocket again (a cancelled token runs its abort on the
    // cancelling thread).
    [Fact]
    public async Task TheTokenHandedToTheWebSocket_CannotBeCancelled()
    {
        await using var session = await LiveSession.StartAsync();

        session.Target.Feed(new byte[RelayedPayloadLength]);
        await session.Socket.SendSeen.Task.WaitAsync(Patience);

        Assert.NotEmpty(session.Socket.ReceiveTokens);
        Assert.NotEmpty(session.Socket.SendTokens);
        Assert.All(session.Socket.ReceiveTokens, token => Assert.False(token.CanBeCanceled));
        Assert.All(session.Socket.SendTokens, token => Assert.False(token.CanBeCanceled));
    }

    // Kills: a clean close of the peer answered with an abort (the peer then sees an abnormal end).
    [Fact]
    public async Task APeerThatClosesTheWebSocket_IsAnsweredWithAClose_NotAnAbort()
    {
        await using var session = await LiveSession.StartAsync();

        session.Socket.CompleteReceiveWithClose();
        await session.Task.WaitAsync(Patience);

        Assert.Equal(1, session.Socket.CloseOutputCount + session.Socket.CloseCount);
        Assert.Equal(0, session.Socket.AbortCount);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, session.Socket.LastCloseStatus);
        Assert.Equal(WebSocketState.Closed, session.Socket.State);
        Assert.True(session.Target.Disposed);
        Assert.Equal(1, session.Socket.DisposeCount);
    }

    // The regression guard of the deadlock: the cancel runs the callbacks registered on the token on
    // the calling thread, so it must find none that touches the WebSocket. The fake behaves like the
    // real one when it is given a cancellable token: its callback aborts and waits on a gate held
    // by the test, as the real abort waits on the lock the close holds.
    // Kills: any registration of the proxy token on the WebSocket (the cancel then blocks).
    [Fact]
    public async Task CancellingASessionWithAReceivePending_DoesNotBlockTheCancellingThread()
    {
        await using var session = await LiveSession.StartAsync();

        Task cancel = Task.Run(session.Cancel);
        try
        {
            await cancel.WaitAsync(Patience);

            // Read before anything can release the gate: a callback of the proxy token on the
            // WebSocket has been entered, whether or not the cancel has since returned.
            Assert.False(session.Socket.TokenCallbackEntered);
        }
        finally
        {
            session.Socket.ReleaseAbortGate();
        }

        await session.Task.WaitAsync(Patience);
        Assert.Equal(0, session.Socket.CloseCount + session.Socket.CloseOutputCount);
    }

    // The same, on the real proxy, a real listener and a real client: Dispose returns.
    // Kills: the same registrations, seen from the public entry point.
    [Fact]
    public async Task DisposingTheProxyDuringALiveSession_ReturnsPromptly()
    {
        using var server = new FakeVncServer();
        var proxy = StartProxy(server.Port);
        using var client = await ConnectAsync(proxy.WebSocketUrl, PageOrigin);
        Assert.Equal(Banner, await ReadAsync(client, Banner.Length));

        await Task.Run(proxy.Dispose).WaitAsync(Patience);
    }

    // On a wrong password the VNC server sends the reason and closes: an abort can reset the
    // connection and drop those last bytes, and the page then reports a lost connection instead of
    // the sign-in failure. The page is told with a close frame, as before the teardown moved.
    // This test replaces one that expected an abort when the target closes: the meaning changed
    // on purpose.
    // Kills: aborting when the target closes by itself.
    [Fact]
    public async Task WhenTheTargetCloses_ThePageIsToldWithACloseFrame_AndItsAnswerEndsTheSession()
    {
        await using var session = await LiveSession.StartAsync();

        session.Target.EndOfStream();
        await session.Socket.CloseOutputSeen.Task.WaitAsync(Patience);
        session.Socket.CompleteReceiveWithClose();
        await session.Task.WaitAsync(Patience);

        Assert.Equal(1, session.Socket.CloseOutputCount);
        Assert.Equal(0, session.Socket.CloseCount);
        Assert.Equal(0, session.Socket.AbortCount);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, session.Socket.LastCloseStatus);
        Assert.True(session.Socket.LastReceive!.IsCompleted);
    }

    // Kills: an unbounded wait for the page's answer after the close frame (the serial accept loop
    // would wait on a page that never answers).
    [Fact]
    public async Task WhenTheTargetClosesAndThePageNeverAnswers_TheSessionIsAbortedPastTheBound()
    {
        var clock = new FakeTimeProvider();
        await using var session = await LiveSession.StartAsync(clock);

        session.Target.EndOfStream();
        await session.Socket.CloseOutputSeen.Task.WaitAsync(Patience);

        // Nothing ends it before the clock passes the bound.
        Assert.False(session.Task.IsCompleted);
        Assert.Equal(0, session.Socket.AbortCount);

        await CompleteByAdvancingClockAsync(session.Task, clock);

        Assert.Equal(1, session.Socket.AbortCount);
        Assert.Equal(1, session.Socket.CloseOutputCount);
        Assert.True(session.Socket.LastReceive!.IsCompleted);
    }

    // The close handshake runs with no receive pending when the target cannot be reached (and when
    // a write to the target failed): a page that never answers must not hold the accept loop.
    // Kills: an unbounded CloseAsync.
    [Fact]
    public async Task ACloseThePageNeverAnswers_IsAbortedPastTheBound()
    {
        var clock = new FakeTimeProvider();
        var socket = new RecordingWebSocket { HoldClose = true };
        using var proxy = new WebSocketVncProxy(
            "127.0.0.1",
            1,
            (_, _, _) => throw new SocketException((int)SocketError.ConnectionRefused),
            Patience,
            clock);
        using var cts = new CancellationTokenSource();

        Task session = proxy.HandleConnectionAsync(socket, cts.Token);
        await socket.CloseSeen.Task.WaitAsync(Patience);

        Assert.False(session.IsCompleted);
        Assert.Equal(0, socket.AbortCount);

        await CompleteByAdvancingClockAsync(session, clock);

        Assert.Equal(1, socket.AbortCount);
        Assert.Equal(1, socket.DisposeCount);
    }

    // Kills: a failed send leaving the receive pending (the session would wait for the page).
    [Fact]
    public async Task WhenASendFailsWhileAReceiveIsPending_TheSessionEnds_WithAnAbort()
    {
        await using var session = await LiveSession.StartAsync();

        session.Socket.FailSends = true;
        session.Target.Feed(new byte[RelayedPayloadLength]);
        await session.Task.WaitAsync(Patience);

        Assert.Equal(1, session.Socket.AbortCount);
        Assert.Equal(0, session.Socket.CloseCount + session.Socket.CloseOutputCount);
        Assert.True(session.Socket.LastReceive!.IsCompleted);
    }

    // Kills: a page that drops its connection leaving the session waiting: the receive faults.
    [Fact]
    public async Task WhenThePageDropsItsConnection_TheSessionEnds_WithoutAClose()
    {
        await using var session = await LiveSession.StartAsync();

        session.Socket.FaultReceive();
        await session.Task.WaitAsync(Patience);

        Assert.Equal(0, session.Socket.CloseCount + session.Socket.CloseOutputCount);
        Assert.True(session.Target.Disposed);
        Assert.Equal(1, session.Socket.DisposeCount);
    }

    // Kills: a target that cannot be reached ending the WebSocket abnormally: the page is told by
    // a close, and nothing is pending to wait for.
    [Fact]
    public async Task WhenTheTargetCannotBeReached_TheWebSocketIsClosedCleanly()
    {
        var socket = new RecordingWebSocket();
        using var proxy = new WebSocketVncProxy(
            "127.0.0.1",
            1,
            (_, _, _) => throw new SocketException((int)SocketError.ConnectionRefused),
            Patience);
        using var cts = new CancellationTokenSource();

        await proxy.HandleConnectionAsync(socket, cts.Token).WaitAsync(Patience);

        Assert.Equal(1, socket.CloseOutputCount + socket.CloseCount);
        Assert.Equal(0, socket.AbortCount);
        Assert.Equal(1, socket.DisposeCount);
    }

    // ---- helpers ----

    // The bound is measured on a fake clock that only moves here. The timer of the bound is created
    // when the teardown reaches its wait, which can be after a first advance, and that advance then
    // fires nothing: the clock is advanced again until the task completes. The loop and the final
    // wait are bounded by Patience, so a bound that never fires fails the test instead of hanging.
    private static async Task CompleteByAdvancingClockAsync(Task task, FakeTimeProvider clock)
    {
        TimeSpan pastBound = TimeSpan.FromSeconds(WebSocketVncProxy.CloseHandshakeTimeoutSeconds) * 2;
        long start = Stopwatch.GetTimestamp();
        while (!task.IsCompleted && Stopwatch.GetElapsedTime(start) < Patience)
        {
            clock.Advance(pastBound);
            await Task.WhenAny(task, Task.Delay(AdvancePollInterval));
        }

        await task.WaitAsync(Patience);
    }

    private static WebSocketVncProxy StartProxy(int targetPort)
    {
        var proxy = new WebSocketVncProxy(
            "127.0.0.1",
            targetPort,
            async (host, port, ct) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(host, port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
            TimeSpan.FromSeconds(WebSocketVncProxy.TargetConnectTimeoutSeconds));
        proxy.Start();
        return proxy;
    }

    private static async Task<VncTargetFailure> FailureOfAsync(
        Func<string, int, CancellationToken, Task<Stream>> connect,
        TimeSpan timeout)
    {
        using var proxy = new WebSocketVncProxy("127.0.0.1", 1, connect, timeout);
        var raised = new TaskCompletionSource<VncTargetFailure>(TaskCreationOptions.RunContinuationsAsynchronously);
        proxy.TargetConnectFailed += failure => raised.TrySetResult(failure);
        proxy.Start();

        using var client = await ConnectAsync(proxy.WebSocketUrl, PageOrigin);
        return await raised.Task.WaitAsync(Patience);
    }

    // The default connector with a timeout that cannot win against a refusal: Windows can take
    // about two seconds to refuse a loopback connect, longer under load, and the proxy's own
    // ten second timer then reports TimedOut instead of Refused.
    private static async Task<VncTargetFailure> FailureOfDefaultConnectorAsync(int port)
    {
        using var proxy = new WebSocketVncProxy(
            "127.0.0.1", port, WebSocketVncProxy.ConnectTcpAsync, RefusalPatience);
        var raised = new TaskCompletionSource<VncTargetFailure>(TaskCreationOptions.RunContinuationsAsynchronously);
        proxy.TargetConnectFailed += failure => raised.TrySetResult(failure);
        proxy.Start();

        using var client = await ConnectAsync(proxy.WebSocketUrl, PageOrigin);
        return await raised.Task.WaitAsync(RefusalPatience);
    }

    private static async Task<ClientWebSocket> ConnectAsync(string url, string origin)
    {
        var client = new ClientWebSocket();
        client.Options.AddSubProtocol("binary");
        client.Options.CollectHttpResponseDetails = true;
        if (origin.Length > 0)
        {
            client.Options.SetRequestHeader("Origin", origin);
        }

        using var cts = new CancellationTokenSource(Patience);
        await client.ConnectAsync(new Uri(url), cts.Token);
        return client;
    }

    private static async Task<(HttpStatusCode Status, bool Connected)> TryConnectAsync(string url, string origin)
    {
        var client = new ClientWebSocket();
        try
        {
            client.Options.AddSubProtocol("binary");
            client.Options.CollectHttpResponseDetails = true;
            if (origin.Length > 0)
            {
                client.Options.SetRequestHeader("Origin", origin);
            }

            using var cts = new CancellationTokenSource(Patience);
            await client.ConnectAsync(new Uri(url), cts.Token);
            return (HttpStatusCode.SwitchingProtocols, true);
        }
        catch (WebSocketException)
        {
            return (client.HttpStatusCode, false);
        }
        finally
        {
            client.Dispose();
        }
    }

    private static async Task<byte[]> ReadAsync(ClientWebSocket client, int count)
    {
        var received = new List<byte>();
        var buffer = new byte[256];
        using var cts = new CancellationTokenSource(Patience);

        while (received.Count < count)
        {
            var result = await client.ReceiveAsync(buffer, cts.Token);
            received.AddRange(buffer.AsSpan(0, result.Count).ToArray());
        }

        return [.. received];
    }

    /// <summary>A session between a recording WebSocket and a controlled target, running until the test ends it.</summary>
    private sealed class LiveSession : IAsyncDisposable
    {
        private readonly WebSocketVncProxy _proxy;
        private readonly CancellationTokenSource _cts = new();

        private LiveSession(RecordingWebSocket socket, ControlledStream target, TimeProvider? clock)
        {
            Socket = socket;
            Target = target;
            _proxy = new WebSocketVncProxy(
                "127.0.0.1", 1, (_, _, _) => Task.FromResult<Stream>(target), Patience, clock);
            Task = _proxy.HandleConnectionAsync(socket, _cts.Token);
        }

        public RecordingWebSocket Socket { get; }

        public ControlledStream Target { get; }

        public Task Task { get; }

        public static async Task<LiveSession> StartAsync(TimeProvider? clock = null)
        {
            var session = new LiveSession(new RecordingWebSocket(), new ControlledStream(), clock);
            await session.Socket.ReceivePending.Task.WaitAsync(Patience);
            await session.Target.ReadPending.Task.WaitAsync(Patience);
            return session;
        }

        public void Cancel() => _cts.Cancel();

        public async ValueTask DisposeAsync()
        {
            Socket.ReleaseAbortGate();
            _cts.Cancel();
            try
            {
                await Task.WaitAsync(Patience);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or WebSocketException)
            {
                // A test that failed on this session reports its own assertion.
            }

            _proxy.Dispose();
            _cts.Dispose();
        }
    }

    /// <summary>
    /// A WebSocket that records every call and completes a receive only when the test says so. Given
    /// a cancellable token it behaves like the real one: the token's callback aborts, and the abort
    /// waits on a gate, as the real abort waits on a lock that a close holds.
    /// </summary>
    private sealed class RecordingWebSocket : WebSocket
    {
        private readonly object _gate = new();
        private readonly ManualResetEventSlim _abortGate = new(false);
        private TaskCompletionSource<WebSocketReceiveResult>? _receive;
        private WebSocketState _state = WebSocketState.Open;
        private int _abortCount;
        private int _closeCount;
        private int _closeOutputCount;
        private int _disposeCount;
        private int _tokenCallbackEntered;
        private TaskCompletionSource? _heldClose;

        public TaskCompletionSource ReceivePending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource SendSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public System.Collections.Concurrent.ConcurrentQueue<CancellationToken> ReceiveTokens { get; } = new();

        public System.Collections.Concurrent.ConcurrentQueue<CancellationToken> SendTokens { get; } = new();

        public TaskCompletionSource CloseSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CloseOutputSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool FailSends { get; set; }

        public bool HoldClose { get; set; }

        /// <summary>True once a callback registered on a cancellable token ran: the proxy token reached the WebSocket.</summary>
        public bool TokenCallbackEntered => Volatile.Read(ref _tokenCallbackEntered) == 1;

        public int AbortCount => Volatile.Read(ref _abortCount);

        public int CloseCount => Volatile.Read(ref _closeCount);

        public int CloseOutputCount => Volatile.Read(ref _closeOutputCount);

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public WebSocketCloseStatus? LastCloseStatus { get; private set; }

        public Task<WebSocketReceiveResult>? LastReceive { get; private set; }

        public override WebSocketCloseStatus? CloseStatus => LastCloseStatus;

        public override string? CloseStatusDescription => null;

        public override string? SubProtocol => null;

        public override WebSocketState State
        {
            get
            {
                lock (_gate)
                {
                    return _state;
                }
            }
        }

        public void ReleaseAbortGate() => _abortGate.Set();

        public void CompleteReceiveWithClose()
        {
            lock (_gate)
            {
                // Our close was already sent: the peer's answer completes the handshake.
                _state = _state == WebSocketState.CloseSent ? WebSocketState.Closed : WebSocketState.CloseReceived;
            }

            _receive!.TrySetResult(new WebSocketReceiveResult(
                0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, string.Empty));
        }

        public void FaultReceive()
        {
            lock (_gate)
            {
                _state = WebSocketState.Aborted;
            }

            _receive!.TrySetException(new WebSocketException(WebSocketError.ConnectionClosedPrematurely));
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            ReceiveTokens.Enqueue(cancellationToken);
            _receive = new TaskCompletionSource<WebSocketReceiveResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            LastReceive = _receive.Task;

            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(() =>
                {
                    Volatile.Write(ref _tokenCallbackEntered, 1);

                    // No bound: a bound equal to the test's own would make the outcome depend on
                    // which timer fires first. The test's finally and Dispose release the gate.
                    _abortGate.Wait();
                    Abort();
                });
            }

            ReceivePending.TrySetResult();
            return _receive.Task;
        }

        public override Task SendAsync(
            ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            SendTokens.Enqueue(cancellationToken);
            SendSeen.TrySetResult();
            return FailSends
                ? Task.FromException(new WebSocketException(WebSocketError.ConnectionClosedPrematurely))
                : Task.CompletedTask;
        }

        public override Task CloseAsync(
            WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _closeCount);
            CloseSeen.TrySetResult();
            if (HoldClose)
            {
                // A page that never answers: the close ends only when the WebSocket is aborted.
                _heldClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return _heldClose.Task;
            }

            return Closed(closeStatus);
        }

        public override Task CloseOutputAsync(
            WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _closeOutputCount);
            CloseOutputSeen.TrySetResult();
            return Closed(closeStatus);
        }

        public override void Abort()
        {
            Interlocked.Increment(ref _abortCount);
            lock (_gate)
            {
                _state = WebSocketState.Aborted;
            }

            _receive?.TrySetException(new WebSocketException(WebSocketError.ConnectionClosedPrematurely));
            _heldClose?.TrySetException(new WebSocketException(WebSocketError.ConnectionClosedPrematurely));
        }

        public override void Dispose()
        {
            _abortGate.Set();
            Interlocked.Increment(ref _disposeCount);
        }

        private Task Closed(WebSocketCloseStatus closeStatus)
        {
            LastCloseStatus = closeStatus;
            lock (_gate)
            {
                _state = _state == WebSocketState.CloseReceived ? WebSocketState.Closed : WebSocketState.CloseSent;
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>A target stream whose reads wait for the test, honour the token and end when disposed.</summary>
    private sealed class ControlledStream : Stream
    {
        private TaskCompletionSource<byte[]?>? _read;
        private int _disposed;
        private int _readsOutstanding;

        public TaskCompletionSource ReadPending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool ReadEnded => Volatile.Read(ref _readsOutstanding) == 0;

        public bool Disposed => Volatile.Read(ref _disposed) == 1;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Feed(byte[] data) => _read!.TrySetResult(data);

        public void EndOfStream() => _read!.TrySetResult(null);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var read = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Increment(ref _readsOutstanding);
            _read = read;
            if (Disposed)
            {
                read.TrySetException(new ObjectDisposedException(nameof(ControlledStream)));
            }

            using CancellationTokenRegistration registration = cancellationToken.Register(
                static state => ((TaskCompletionSource<byte[]?>)state!).TrySetCanceled(), read);
            ReadPending.TrySetResult();

            try
            {
                byte[]? data = await read.Task.ConfigureAwait(false);
                if (data is null)
                {
                    return 0;
                }

                data.CopyTo(buffer);
                return data.Length;
            }
            finally
            {
                Interlocked.Decrement(ref _readsOutstanding);
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
        }

        protected override void Dispose(bool disposing)
        {
            Volatile.Write(ref _disposed, 1);
            _read?.TrySetException(new ObjectDisposedException(nameof(ControlledStream)));
            base.Dispose(disposing);
        }
    }

    /// <summary>A VNC server stand-in: says its protocol banner to whoever connects, then waits.</summary>
    private sealed class FakeVncServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];
        private readonly CancellationTokenSource _cts = new();
        private int _accepted;

        public FakeVncServer()
        {
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public int Accepted => Volatile.Read(ref _accepted);

        private async Task AcceptAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    lock (_clients)
                    {
                        _clients.Add(client);
                    }

                    Interlocked.Increment(ref _accepted);
                    await client.GetStream().WriteAsync(Banner, _cts.Token);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or IOException)
            {
                // The test is over.
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            lock (_clients)
            {
                foreach (TcpClient client in _clients)
                {
                    client.Dispose();
                }
            }

            _cts.Dispose();
        }
    }
}
