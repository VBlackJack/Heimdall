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

using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.SessionHealth;

namespace Heimdall.App.Tests;

public sealed partial class ServerListSelectionTests
{
    [Fact]
    public async Task HealthRouting_DropsStaleGenerationForIndexedServer()
    {
        await using var fixture = await ServerListSelectionFixture.CreateAsync(
            withHealthMonitor: true);
        fixture.LoadServers(
            new AppSettings(),
            CreateServer("health-1", "Health 1", string.Empty));
        var server = fixture.ServerById("health-1");
        SessionHealthMonitor monitor = Assert.IsType<SessionHealthMonitor>(
            fixture.HealthMonitor);

        bool newerApplied = monitor.PublishState(
            server.Id,
            new HealthState(HealthStatus.Up, DateTime.UtcNow, 3, null),
            generation: 8);
        bool olderApplied = monitor.PublishState(
            server.Id,
            new HealthState(HealthStatus.Down, DateTime.UtcNow, null, "late"),
            generation: 7);
        bool staleUiEventApplied = fixture.ViewModel.ApplyServerHealthChange(
            new HealthStateChange(
                server.Id,
                new HealthState(HealthStatus.Down, DateTime.UtcNow, null, "queued-late"),
                Generation: 7));

        Assert.True(newerApplied);
        Assert.False(olderApplied);
        Assert.False(staleUiEventApplied);
        Assert.Equal(HealthStatus.Up, server.HealthState.Status);
    }

    [Fact]
    public async Task HealthIndex_RebuildsWhenInventoryIsReplaced()
    {
        await using var fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(
            new AppSettings(),
            CreateServer("remove-me", "Remove", string.Empty),
            CreateServer("keep-me", "Keep", string.Empty));

        Assert.Equal(2, fixture.ViewModel.HealthServerIndexCount);

        fixture.LoadServers(
            new AppSettings(),
            CreateServer("keep-me", "Keep", string.Empty),
            CreateServer("add-me", "Add", string.Empty));

        Assert.Equal(2, fixture.ViewModel.HealthServerIndexCount);
        Assert.False(fixture.ViewModel.ApplyServerHealthChange(
            new HealthStateChange(
                "remove-me",
                new HealthState(HealthStatus.Up, DateTime.UtcNow, 1, null),
                Generation: 10)));
        Assert.True(fixture.ViewModel.ApplyServerHealthChange(
            new HealthStateChange(
                "add-me",
                new HealthState(HealthStatus.Down, DateTime.UtcNow, null, "refused"),
                Generation: 10)));
        Assert.Equal(
            HealthStatus.Down,
            fixture.ServerById("add-me").HealthState.Status);
    }

    [Fact]
    public async Task HealthIndex_RoutesLargeInventoryById()
    {
        await using var fixture = await ServerListSelectionFixture.CreateAsync();
        ServerProfileDto[] servers = Enumerable.Range(0, 500)
            .Select(index => CreateServer(
                $"scale-{index:D3}",
                $"Scale {index:D3}",
                string.Empty))
            .ToArray();
        fixture.LoadServers(new AppSettings(), servers);

        Assert.Equal(servers.Length, fixture.ViewModel.HealthServerIndexCount);
        Assert.True(fixture.ViewModel.ApplyServerHealthChange(
            new HealthStateChange(
                "scale-499",
                new HealthState(HealthStatus.Up, DateTime.UtcNow, 2, null),
                Generation: 42)));
        Assert.Equal(
            HealthStatus.Up,
            fixture.ServerById("scale-499").HealthState.Status);
    }

    [Fact]
    public async Task HealthRouting_WhileTheUiThreadIsStuck_QueuesOneOperationForAnyNumberOfCycles()
    {
        await using var fixture = await ServerListSelectionFixture.CreateAsync(
            withHealthMonitor: true);
        SessionHealthMonitor monitor = Assert.IsType<SessionHealthMonitor>(
            fixture.HealthMonitor);
        // Probes on and driven by hand: with no timer armed, only the cycles below publish.
        AppSettings settings = new() { SessionHealthProbesEnabled = true };
        monitor.Start(settings, armTimer: false);
        await fixture.LoadServersAsync(
            settings,
            CreateServer("health-1", "health-1", string.Empty),
            CreateServer("health-2", "health-2", string.Empty),
            CreateServer("health-3", "health-3", string.Empty));
        List<Action> queued = [];
        fixture.Dispatcher.InvokeAsyncActionHandler = queued.Add;

        for (int cycle = 0; cycle < 5; cycle++)
        {
            await monitor.RunCycleAsync(CancellationToken.None);
        }

        Action batch = Assert.Single(queued);
        Assert.Equal(HealthStatus.Unknown, fixture.ServerById("health-1").HealthState.Status);

        batch();

        Assert.All(
            fixture.ViewModel.Servers,
            server => Assert.Equal(HealthStatus.Up, server.HealthState.Status));

        await monitor.RunCycleAsync(CancellationToken.None);

        Assert.Equal(2, queued.Count);
    }

    [Fact]
    public async Task HealthRouting_WhenABatchWaits_TheLatestStateOfEachServerWins()
    {
        await using var fixture = await ServerListSelectionFixture.CreateAsync(
            withHealthMonitor: true);
        fixture.LoadServers(
            new AppSettings(),
            CreateServer("health-1", "health-1", string.Empty),
            CreateServer("health-2", "health-2", string.Empty));
        SessionHealthMonitor monitor = Assert.IsType<SessionHealthMonitor>(
            fixture.HealthMonitor);
        List<Action> queued = [];
        fixture.Dispatcher.InvokeAsyncActionHandler = queued.Add;

        monitor.PublishState("health-1", CreateState(HealthStatus.Down), generation: 3);
        monitor.PublishState("health-2", CreateState(HealthStatus.Down), generation: 3);
        monitor.PublishState("health-1", CreateState(HealthStatus.Probing), generation: 4);
        monitor.PublishState("health-1", CreateState(HealthStatus.Up), generation: 4);
        Assert.Single(queued)();

        Assert.Equal(HealthStatus.Up, fixture.ServerById("health-1").HealthState.Status);
        Assert.Equal(HealthStatus.Down, fixture.ServerById("health-2").HealthState.Status);
        Assert.False(fixture.ViewModel.ApplyServerHealthChange(
            new HealthStateChange("health-1", CreateState(HealthStatus.Down), Generation: 3)));
    }

    [Fact]
    public async Task HealthRouting_AnOlderGenerationReachingTheWaitingBatchLast_IsDropped()
    {
        await using var fixture = await ServerListSelectionFixture.CreateAsync(
            withHealthMonitor: true,
            beforeViewModelSubscribes: monitor => monitor.StatusChanged += change =>
            {
                // The monitor raises outside its gate, so two publishers can reach the view model
                // in the other order. Publishing from here produces that order every time.
                if (change.Generation == 7)
                {
                    monitor.PublishState("health-1", CreateState(HealthStatus.Up), generation: 8);
                }
            });
        fixture.LoadServers(new AppSettings(), CreateServer("health-1", "health-1", string.Empty));
        List<Action> queued = [];
        fixture.Dispatcher.InvokeAsyncActionHandler = queued.Add;

        fixture.HealthMonitor!.PublishState("health-1", CreateState(HealthStatus.Down), generation: 7);
        Assert.Single(queued)();

        Assert.Equal(HealthStatus.Up, fixture.ServerById("health-1").HealthState.Status);
    }

    [Fact]
    public async Task HealthRouting_WhenTheDispatcherRefusesABatch_TheNextChangeQueuesAnother()
    {
        await using var fixture = await ServerListSelectionFixture.CreateAsync(
            withHealthMonitor: true);
        fixture.LoadServers(
            new AppSettings(),
            CreateServer("health-1", "health-1", string.Empty),
            CreateServer("health-2", "health-2", string.Empty));
        fixture.Dispatcher.InvokeAsyncActionHandler =
            _ => throw new InvalidOperationException("dispatcher refused");
        Assert.Throws<InvalidOperationException>(() =>
            fixture.HealthMonitor!.PublishState("health-1", CreateState(HealthStatus.Up), generation: 1));
        List<Action> queued = [];
        fixture.Dispatcher.InvokeAsyncActionHandler = queued.Add;

        fixture.HealthMonitor!.PublishState("health-2", CreateState(HealthStatus.Up), generation: 1);
        Assert.Single(queued)();

        Assert.All(
            fixture.ViewModel.Servers,
            server => Assert.Equal(HealthStatus.Up, server.HealthState.Status));
    }

    private static HealthState CreateState(HealthStatus status) =>
        new(status, DateTime.UtcNow, null, null);

    private sealed class FixtureHealthProbe : IHealthProbe
    {
        public Task<HealthState> ProbeAsync(
            string host,
            int port,
            int timeoutMs,
            CancellationToken ct)
        {
            return Task.FromResult(
                new HealthState(HealthStatus.Up, DateTime.UtcNow, 1, null));
        }
    }
}
