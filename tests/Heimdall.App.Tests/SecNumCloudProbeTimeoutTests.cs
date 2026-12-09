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

using System.Net;
using System.Net.Sockets;
using Heimdall.App.Services;
using Heimdall.Core.Discovery;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// A probe that runs out of its own time is an unreadable endpoint, never the user cancelling the audit.
/// </summary>
public sealed class SecNumCloudProbeTimeoutTests
{
    private const string EndpointNotReadKey = "AuditEvidenceEndpointNotRead";
    private const string NoneReadOneKey = "AuditSummaryNoneReadOne";
    private const int HttpsPort = 443;
    private const int ListenerBacklog = 1;
    private const string ReachedIp = "10.0.0.1";
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Net03_WhenTheProbeTimesOutOnItsOwn_IsSkippedAsNotRead()
    {
        var engine = new SecNumCloudAuditEngine
        {
            HttpHeadersProbe = (_, _, _, _) => throw new TaskCanceledException(),
        };
        AuditCheck check = NewCheck();

        await engine.CheckHttpSecurityHeadersAsync(check, [ReachedHost()], CancellationToken.None)
            .WaitAsync(HangGuard);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal(NoneReadOneKey, check.Summary);
        Assert.Equal(EndpointNotReadKey, Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Net03_WhenTheCallerCancels_TheCancellationEscapes()
    {
        var engine = new SecNumCloudAuditEngine
        {
            HttpHeadersProbe = (_, _, _, token) => throw new OperationCanceledException(token),
        };
        AuditCheck check = NewCheck();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.CheckHttpSecurityHeadersAsync(check, [ReachedHost()], cts.Token).WaitAsync(HangGuard));
    }

    [Fact]
    public async Task Net03_WhenTheProbeCancelsAfterTheCallerDid_TheCancellationEscapes()
    {
        using var cts = new CancellationTokenSource();
        var engine = new SecNumCloudAuditEngine
        {
            HttpHeadersProbe = async (_, _, _, token) =>
            {
                await cts.CancelAsync();
                throw new TaskCanceledException(null, null, token);
            },
        };
        AuditCheck check = NewCheck();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.CheckHttpSecurityHeadersAsync(check, [ReachedHost()], cts.Token).WaitAsync(HangGuard));
    }

    [Fact]
    public async Task FetchHttpHeaders_WhenItsOwnTimeoutFires_ThrowsATimeoutNotACancellation()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(ListenerBacklog);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        TimeoutException ex = await Assert.ThrowsAsync<TimeoutException>(() =>
            SecNumCloudAuditEngine.FetchHttpHeadersAsync(
                IPAddress.Loopback.ToString(), port, useTls: false, CancellationToken.None, new FiredTimerTimeProvider())
                .WaitAsync(HangGuard));

        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
    }

    [Fact]
    public async Task FetchHttpHeaders_WhenTheCallerCancels_ThrowsACancellation()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(ListenerBacklog);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SecNumCloudAuditEngine.FetchHttpHeadersAsync(
                IPAddress.Loopback.ToString(), port, useTls: false, cts.Token, new NeverFiringTimeProvider())
                .WaitAsync(HangGuard));
    }

    private static AuditCheck NewCheck() => new() { Id = "NET-03", Name = "NET-03", SecNumCloudClause = "0" };

    private static HostScanResult ReachedHost() =>
        new(ReachedIp, null, true, 1, [new ServiceResult(HttpsPort, true, "https", null, null, 1)], null, []);
}

/// <summary>A time provider whose timers never fire: the wall clock plays no part in the test.</summary>
internal sealed class NeverFiringTimeProvider : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        new InertTimer();

    private sealed class InertTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>A time provider whose timers fire as soon as they are created.</summary>
internal sealed class FiredTimerTimeProvider : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ThreadPool.QueueUserWorkItem(_ => callback(state));
        return new FiredTimer();
    }

    private sealed class FiredTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
