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
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;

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
            Written.Enqueue(System.Text.Encoding.UTF8.GetString(data, offset, count));
        }

        public void Flush()
        {
        }

        public void ChangeWindowSize(uint columns, uint rows, uint width, uint height)
        {
        }

        public void Close() => Closed.Set();

        public void Dispose()
        {
        }
    }
}
