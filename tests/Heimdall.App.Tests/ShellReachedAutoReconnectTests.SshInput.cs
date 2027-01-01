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
using System.Reflection;
using System.Text;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// Input for the built-in SSH client is written off the calling thread: SSH.NET waits for the
/// server to open its window, up to the connection timeout, and the caller is the UI thread.
/// </summary>
/// <remarks>Shares the built-in client harness of the auto-reconnect tests.</remarks>
public sealed partial class ShellReachedAutoReconnectTests
{
    private static readonly TimeSpan StallBound = TimeSpan.FromSeconds(5);

    [Fact]
    public void AWriteTheServerDoesNotTake_ReturnsToTheCaller_AndKeepsTheOrder()
    {
        RunWithApplication(() =>
        {
            using StallingShellStream stream = new();
            using EmbeddedSshView view = MountStalling("input-order", stream);

            view.WriteBytes([(byte)'a']);
            int takenWhenTheCallerGotBack = stream.Written.Count;
            view.WriteText("b");
            view.WriteBytes([(byte)'c']);

            stream.Release();
            Assert.True(SpinWait.SpinUntil(() => stream.Written.Count == 3, StallBound));

            Assert.Equal(0, takenWhenTheCallerGotBack);
            Assert.Equal(["a", "b", "c"], stream.Written.ToArray());
        });
    }

    [Fact]
    public void AResizeAndAClose_DoNotWaitForAStalledWrite()
    {
        RunWithApplication(() =>
        {
            using StallingShellStream stream = new();
            EmbeddedSshView view = MountStalling("input-close", stream);

            view.WriteBytes([(byte)'a']);
            Assert.True(stream.Entered.Wait(StallBound));
            typeof(EmbeddedSshView)
                .GetMethod("ResizeSession", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(view, [100, 40]);
            view.Dispose();
            int takenWhenTheCallerGotBack = stream.Written.Count;

            stream.Release();

            Assert.Equal(0, takenWhenTheCallerGotBack);
            Assert.True(stream.Closed.Wait(StallBound));
        });
    }

    // A write the server never took is gone, and so is what waited behind it: say it once.
    [Fact]
    public void AWriteThatTimesOut_IsSaidOnScreen_Once()
    {
        RunWithApplication(() =>
        {
            using StallingShellStream stream = new() { FailWrites = true };
            using EmbeddedSshView view = MountStalling("input-lost", stream);

            view.WriteBytes([(byte)'a']);
            Assert.True(stream.Entered.Wait(StallBound));
            view.WriteText("b");
            view.WriteBytes([(byte)'c']);

            stream.Release();
            WaitForInputQueue(view);

            string marker = (string)typeof(EmbeddedSshView)
                .GetMethod("L", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(view, ["SshTerminalInputNotSent"])!;
            Assert.Equal(1, ScreenText(view).Split(marker).Length - 1);
            Assert.Empty(stream.Written);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AResizeBehindAStalledWrite_ReachesTheServer(bool writeFails)
    {
        RunWithApplication(() =>
        {
            using StallingShellStream stream = new() { FailWrites = writeFails };
            using EmbeddedSshView view = MountStalling("input-resize", stream);

            view.WriteBytes([(byte)'a']);
            Assert.True(stream.Entered.Wait(StallBound));
            typeof(EmbeddedSshView)
                .GetMethod("ResizeSession", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(view, [100, 40]);

            stream.Release();
            WaitForInputQueue(view);

            Assert.Contains((100u, 40u), stream.Sizes);
        });
    }

    // A lost send drops what waits behind it, and a send that does not fit is refused whole.
    [Fact]
    public void TheQueue_IsBounded_AndDropsWhatFollowedALostSend()
    {
        SshInputQueue queue = new();
        using ManualResetEventSlim open = new();
        int followers = 0;

        Assert.True(queue.TryPost(() => { open.Wait(StallBound); return false; }, 1));
        Assert.True(queue.TryPost(() => { followers++; return true; }, SshInputQueue.MaxPendingBytes - 1));
        Assert.False(queue.TryPost(() => true, 1));

        open.Set();
        Assert.True(SpinWait.SpinUntil(() => !queue.IsBusy, StallBound));

        Assert.Equal(0, followers);
        Assert.True(queue.TryPost(() => true, SshInputQueue.MaxPendingBytes));
    }

    private static void WaitForInputQueue(EmbeddedSshView view)
    {
        SshInputQueue queue = (SshInputQueue)typeof(EmbeddedSshView)
            .GetField("_sshInput", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(view)!;
        Assert.True(SpinWait.SpinUntil(() => !queue.IsBusy, StallBound));
    }

    /// <summary>What the view holds for a page that is not ready yet, as text.</summary>
    private static string ScreenText(EmbeddedSshView view)
    {
        // Twice: the first pass runs what the input queue posted, the second the output it wrote.
        for (int round = 0; round < 2; round++)
        {
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
        }

        PendingTerminalMessageBuffer pending = (PendingTerminalMessageBuffer)typeof(EmbeddedSshView)
            .GetField("_pendingTerminalMessages", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(view)!;
        StringBuilder text = new();
        while (pending.TryDequeue(out string? message))
        {
            if (message.StartsWith("data:", StringComparison.Ordinal))
            {
                text.Append(Encoding.UTF8.GetString(Convert.FromBase64String(message["data:".Length..])));
            }
        }

        return text.ToString();
    }

    private static EmbeddedSshView MountStalling(string sessionId, ISshShellStream stream)
    {
        ConnectionStateMachine machine = new();
        SeedConnected(machine, sessionId);
        SshShellSession session = new(
            null,
            SshShellSession.Transport.Default with
            {
                ResolveHostKeyAsync = static (parameters, _, _, _) => Task.FromResult(
                    new PinnedFingerprintVerifier(parameters.Host, parameters.Port, "SHA256:pinned")),
                CreateClient = static _ => new ConnectedFakeSshClient(),
                ConnectAsync = static (_, _) => Task.CompletedTask,
                CreateShellStream = (_, _, _) => stream
            });
        Task.Run(() => session.ConnectAsync(
                new SshConnectionParams { Host = "example.test", Port = 22, Username = "user", Password = "secret" },
                new Heimdall.Ssh.HostKeyStore(),
                NeverAskedVerifier.Instance))
            .GetAwaiter()
            .GetResult();

        return Assert.IsType<EmbeddedSshView>(CreateManager(machine).CreateHostControl(
            NewTab(sessionId, "SSH"),
            sessionId,
            "SSH",
            new SshSessionResult(session),
            AutoReconnectSettings()));
    }

    /// <summary>A shell whose writes wait, as on a closed channel window, until released.</summary>
    private sealed class StallingShellStream : ISshShellStream
    {
        private readonly ManualResetEventSlim _open = new();

        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Closed { get; } = new();

        public ConcurrentQueue<string> Written { get; } = new();

        public ConcurrentQueue<(uint Columns, uint Rows)> Sizes { get; } = new();

        /// <summary>Makes a write end, once released, as SSH.NET ends one the server never took.</summary>
        public bool FailWrites { get; init; }

        public void Release() => _open.Set();

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public void Write(byte[] data, int offset, int count)
        {
            Entered.Set();
            _open.Wait(StallBound);
            if (FailWrites)
            {
                throw new SshOperationTimeoutException("The server did not take the data.");
            }

            Written.Enqueue(System.Text.Encoding.UTF8.GetString(data, offset, count));
        }

        public void Flush()
        {
        }

        public void ChangeWindowSize(uint columns, uint rows, uint width, uint height) =>
            Sizes.Enqueue((columns, rows));

        public void Close() => Closed.Set();

        public void Dispose()
        {
        }
    }
}
