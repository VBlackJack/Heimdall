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

using System.IO;
using System.Text;
using Heimdall.App.Services;
using Heimdall.Core.Network;

namespace Heimdall.App.Tests;

/// <summary>A gateway traceroute ends as soon as it is stopped and keeps the hops already printed.</summary>
public sealed class TracerouteTunnelStopTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ReadHops_Cancelled_EndsAtOnceAndKeepsTheHopsReceived()
    {
        using var output = new StalledStream(" 1  192.0.2.1  0.512 ms\n");
        using var cts = new CancellationTokenSource();
        var hops = new HopSink();

        Task<bool> reading = TracerouteService.ReadHopsAsync(output, 30, hops, null, null, cts.Token);
        await hops.First.Task.WaitAsync(Patience);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Patience));
        Assert.Equal("192.0.2.1", Assert.Single(hops.Items).Address);
    }

    [Fact]
    public async Task ReadHops_NothingPrinted_ReturnsFalse()
    {
        using var output = new MemoryStream();

        Assert.False(await TracerouteService.ReadHopsAsync(output, 30, null, null, null, CancellationToken.None));
    }

    [Fact]
    public void TheGatewayTrace_RunsItsCommandCancellably_AndReadsItAsItPrints()
    {
        string method = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Services", "TracerouteService.cs"),
            "private async Task<bool> TraceViaTunnelAsync(");

        SourceStatements.AssertStatementChain(
            method, "try", "var execution = sshCommand.ExecuteAsync(limit.Token);");
        SourceStatements.AssertStatementChain(
            method, "try", "try", "var printed = await ReadHopsAsync(");
        Assert.DoesNotContain(".Execute()", method, StringComparison.Ordinal);
    }

    private sealed class HopSink : IProgress<TraceHopResult>
    {
        public List<TraceHopResult> Items { get; } = [];

        public TaskCompletionSource First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Report(TraceHopResult value)
        {
            Items.Add(value);
            First.TrySetResult();
        }
    }

    /// <summary>Gives its text, then blocks like the output of a command that is still running.</summary>
    private sealed class StalledStream(string text) : Stream
    {
        private readonly MemoryStream _head = new(Encoding.UTF8.GetBytes(text));
        private readonly ManualResetEventSlim _closed = new();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = _head.Read(buffer, offset, count);
            if (read > 0)
            {
                return read;
            }

            _closed.Wait(TimeSpan.FromSeconds(30));
            return 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _closed.Set();
            base.Dispose(disposing);
        }
    }
}
