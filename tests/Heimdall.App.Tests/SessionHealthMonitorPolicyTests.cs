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
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;
using Heimdall.Core.Security;
using Heimdall.Core.SessionHealth;

namespace Heimdall.App.Tests;

/// <summary>
/// The organisation veto on the background probes as the monitor applies it, and the one log line
/// that says whether they run. Re-points the global logger, so it runs alone.
/// </summary>
[Collection(ConnectionNamesInLogCollection.Name)]
public sealed class SessionHealthMonitorPolicyTests : IDisposable
{
    private const string LineStart = "Background reachability probes: ";
    private const string DirectHost = "payroll-db01.contoso.example";
    private const string GatewayHost = "hidden-host.contoso.example";
    private const string CitrixHost = "storefront.contoso.example";
    private const string Customer = "ContosoPayroll";
    private const string UserName = "contoso-operator";

    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-probe-line-{Guid.NewGuid():N}");

    public SessionHealthMonitorPolicyTests()
    {
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    private static SessionHealthMonitorPolicy NoPolicy() => new(() => null);

    private static SessionHealthMonitorPolicy Forbidding() => new(() => SessionHealthMonitorPolicy.ForbiddenValue);

    private static AppSettings On(int intervalSeconds = 60) => new()
    {
        SessionHealthMonitorEnabled = true,
        SessionHealthCheckIntervalSeconds = intervalSeconds,
    };

    private static AppSettings Off() => new()
    {
        SessionHealthMonitorEnabled = false,
        SessionHealthCheckIntervalSeconds = 60,
    };

    private static ServerProfileDto Direct(string id, string host = DirectHost) => new()
    {
        Id = id,
        DisplayName = Customer,
        SshUsername = UserName,
        ConnectionType = "SSH",
        RemoteServer = host,
        SshPort = 22,
    };

    [Fact]
    public void UnderAVetoStartArmsNothingAndProbesNothing()
    {
        CountingProbe probe = new();
        InventoryConfig config = new(Direct("srv-veto"));
        using SessionHealthMonitor monitor = new(config, probe, policy: Forbidding());

        monitor.Start(On());

        Assert.False(monitor.IsArmed);
        Assert.Equal(0, probe.CallCount);
        Assert.Equal(0, config.LoadCount);
    }

    [Fact]
    public async Task UnderAVetoANewIntervalArmsNothingWhileTheSameChangeArmsAMonitorWithoutAPolicy()
    {
        CountingProbe vetoedProbe = new();
        InventoryConfig vetoedConfig = new(Direct("srv-veto"));
        using SessionHealthMonitor vetoed = new(vetoedConfig, vetoedProbe, policy: Forbidding());
        CountingProbe controlProbe = new();
        InventoryConfig controlConfig = new(Direct("srv-control"));
        using SessionHealthMonitor control = new(controlConfig, controlProbe, policy: NoPolicy());

        vetoedConfig.Raise(On(intervalSeconds: 90));
        controlConfig.Raise(On(intervalSeconds: 90));

        Assert.True(control.IsArmed);
        await controlProbe.FirstCall.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vetoed.IsArmed);
        Assert.Equal(0, vetoedProbe.CallCount);
        Assert.Equal(0, vetoedConfig.LoadCount);
    }

    [Fact]
    public void UnderAVetoTurningTheSwitchOffThenOnDoesNotArm()
    {
        InventoryConfig config = new(Direct("srv-veto"));
        using SessionHealthMonitor monitor = new(config, new CountingProbe(), policy: Forbidding());
        monitor.Start(On());

        config.Raise(Off());
        config.Raise(On());

        Assert.False(monitor.IsArmed);
        Assert.Equal(0, config.LoadCount);
    }

    [Fact]
    public async Task TheOnLineCountsOnlyTheDirectlyProbedSessionsAndNamesNone()
    {
        ServerProfileDto gatewayFronted = Direct("srv-behind", GatewayHost);
        gatewayFronted.SshGatewayId = "gw-contoso";
        ServerProfileDto withoutHost = Direct("srv-nohost", "  ");
        ServerProfileDto citrix = Direct("srv-citrix", CitrixHost);
        citrix.ConnectionType = "CITRIX";
        InventoryConfig config = new(
            Direct("srv-one"),
            Direct("srv-two"),
            gatewayFronted,
            withoutHost,
            citrix,
            Direct(string.Empty));
        using SessionHealthMonitor monitor = new(config, new CountingProbe(), policy: NoPolicy());
        monitor.Start(On(), armTimer: false);

        await monitor.RunCycleAsync(CancellationToken.None);

        string log = ReadLog();
        Assert.Equal(
            [LineStart + "on; set by: user; interval: 60 s; targets: 2"],
            ReportLines(log));
        foreach (string secret in new[] { "contoso", Customer, UserName, "srv-", "gw-" })
        {
            Assert.DoesNotContain(secret, log, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(false, false, "off; set by: user; interval: 60 s; targets: 0")]
    [InlineData(true, true, "off; set by: organisation; interval: 60 s; targets: 0")]
    [InlineData(true, false, "off; set by: organisation; interval: 60 s; targets: 0")]
    public void TheOffLineSaysWhoDecided(bool forbidden, bool userWantsThem, string expected)
    {
        InventoryConfig config = new(Direct("srv-off"));
        using SessionHealthMonitor monitor = new(config, new CountingProbe(), policy: forbidden ? Forbidding() : NoPolicy());

        monitor.Start(userWantsThem ? On() : Off());

        Assert.Equal([LineStart + expected], ReportLines(ReadLog()));
    }

    [Fact]
    public async Task ALineIsWrittenAgainOnlyWhenOneOfItsValuesChanges()
    {
        InventoryConfig config = new(Direct("srv-one"));
        using SessionHealthMonitor monitor = new(config, new CountingProbe(), policy: NoPolicy());
        monitor.Start(On(), armTimer: false);
        await monitor.RunCycleAsync(CancellationToken.None);

        AppSettings unrelated = On();
        unrelated.DefaultTheme = "Light";
        config.Raise(unrelated);
        await monitor.RunCycleAsync(CancellationToken.None);

        Assert.Single(ReportLines(ReadLog()));

        monitor.Start(On(intervalSeconds: 90), armTimer: false);
        await monitor.RunCycleAsync(CancellationToken.None);

        Assert.Equal(
            LineStart + "on; set by: user; interval: 90 s; targets: 1",
            ReportLines(ReadLog())[^1]);
        Assert.Equal(2, ReportLines(ReadLog()).Count);

        config.Add(Direct("srv-added"));
        await monitor.RunCycleAsync(CancellationToken.None);

        Assert.Equal(
            LineStart + "on; set by: user; interval: 90 s; targets: 2",
            ReportLines(ReadLog())[^1]);
        Assert.Equal(3, ReportLines(ReadLog()).Count);
    }

    [Fact]
    public async Task ACycleStillReadingTheInventoryWritesNoOnLineAfterTheOffLine()
    {
        TaskCompletionSource<List<ServerProfileDto>> inventory = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InventoryConfig config = new() { PendingInventory = inventory.Task };
        using SessionHealthMonitor monitor = new(config, new CountingProbe(), policy: NoPolicy());
        monitor.Start(On(), armTimer: false);
        Task cycle = monitor.RunCycleAsync(CancellationToken.None);

        monitor.Start(Off(), armTimer: false);
        inventory.SetResult([Direct("srv-late")]);
        await cycle.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([LineStart + "off; set by: user; interval: 60 s; targets: 0"], ReportLines(ReadLog()));
    }

    [Fact]
    public async Task AnOffLineDroppedWhileLoggingWasOffIsWrittenOnceLoggingIsBack()
    {
        InventoryConfig config = new(Direct("srv-one"));
        using SessionHealthMonitor monitor = new(config, new CountingProbe(), policy: NoPolicy());
        monitor.Start(On(), armTimer: false);
        await monitor.RunCycleAsync(CancellationToken.None);

        FileLogger.SetEnabled(false);
        config.Raise(Off());
        FileLogger.SetEnabled(true);
        config.Raise(Off());

        Assert.Equal(
            [
                LineStart + "on; set by: user; interval: 60 s; targets: 1",
                LineStart + "off; set by: user; interval: 60 s; targets: 0",
            ],
            ReportLines(ReadLog()));
    }

    [Fact]
    public void LoggingOffAtStartThenOnStillWritesTheOffLine()
    {
        InventoryConfig config = new(Direct("srv-one"));
        using SessionHealthMonitor monitor = new(config, new CountingProbe(), policy: NoPolicy());
        FileLogger.SetEnabled(false);
        monitor.Start(Off());

        FileLogger.SetEnabled(true);
        config.Raise(Off());
        config.Raise(Off());

        Assert.Equal([LineStart + "off; set by: user; interval: 60 s; targets: 0"], ReportLines(ReadLog()));
    }

    [Fact]
    public async Task ACycleStillReadingTheInventoryWhenTheMonitorIsStoppedWritesNoLine()
    {
        TaskCompletionSource<List<ServerProfileDto>> inventory = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InventoryConfig config = new() { PendingInventory = inventory.Task };
        using SessionHealthMonitor monitor = new(config, new CountingProbe(), policy: NoPolicy());
        monitor.Start(On(), armTimer: false);
        Task cycle = monitor.RunCycleAsync(CancellationToken.None);

        monitor.Stop();
        inventory.SetResult([Direct("srv-late")]);
        await cycle.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(ReportLines(ReadLog()));
    }

    [Fact]
    public async Task AProfileWhoseRuleThrowsDoesNotStopAHealthyOneFromBeingProbed()
    {
        // A null entry in the group defaults makes the gateway lookup of that group throw.
        AppSettings settings = On();
        settings.GroupDefaults = new() { ["Broken"] = null! };
        ServerProfileDto broken = Direct("srv-broken");
        broken.Group = "Broken";
        CountingProbe probe = new();
        InventoryConfig config = new(broken, Direct("srv-healthy"));
        using SessionHealthMonitor monitor = new(config, probe, policy: NoPolicy());
        monitor.Start(settings, armTimer: false);

        await Assert.ThrowsAsync<NullReferenceException>(() => monitor.RunCycleAsync(CancellationToken.None));

        Assert.Equal(1, probe.CallCount);
        Assert.Equal(HealthStatus.Up, monitor.GetState("srv-healthy").Status);
        Assert.Equal([LineStart + "on; set by: user; interval: 60 s; targets: 1"], ReportLines(ReadLog()));
    }

    /// <summary>The report lines of the log, without their timestamp and level.</summary>
    private static List<string> ReportLines(string log) => log
        .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
        .Where(line => line.Contains(LineStart, StringComparison.Ordinal))
        .Select(line => line[line.IndexOf(LineStart, StringComparison.Ordinal)..])
        .ToList();

    private string ReadLog()
    {
        FileLogger.Flush();
        return string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Select(File.ReadAllText));
    }

    private sealed class CountingProbe : IHealthProbe
    {
        private readonly TaskCompletionSource _firstCall = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public Task FirstCall => _firstCall.Task;

        public Task<HealthState> ProbeAsync(string host, int port, int timeoutMs, CancellationToken ct)
        {
            Interlocked.Increment(ref _callCount);
            _firstCall.TrySetResult();
            return Task.FromResult(new HealthState(HealthStatus.Up, DateTime.UtcNow, 1, null));
        }
    }

    private sealed class InventoryConfig : IConfigManager
    {
        private readonly List<ServerProfileDto> _profiles;
        private int _loadCount;

        public InventoryConfig(params ServerProfileDto[] profiles)
        {
            _profiles = profiles.ToList();
        }

        public event Action<AppSettings>? SettingsChanged;

        public Task<List<ServerProfileDto>>? PendingInventory { get; init; }

        public int LoadCount => Volatile.Read(ref _loadCount);

        public void Raise(AppSettings settings) => SettingsChanged?.Invoke(settings);

        public void Add(ServerProfileDto profile) => _profiles.Add(profile);

        public Task<List<ServerProfileDto>> LoadServersAsync()
        {
            Interlocked.Increment(ref _loadCount);
            return PendingInventory ?? Task.FromResult(_profiles.ToList());
        }

        public Task<AppSettings> LoadSettingsAsync() => Task.FromResult(new AppSettings());
        public string ConfigPath => string.Empty;
        public string SettingsPath => string.Empty;
        public string ServersPath => string.Empty;
        public Task InitializeAsync() => Task.CompletedTask;
        public Task SaveSettingsAsync(AppSettings settings) => Task.CompletedTask;
        public Task<TResult> MutateServersAsync<TResult>(Func<List<ServerProfileDto>, TResult> mutate) =>
            Task.FromResult(mutate(_profiles.ToList()));
        public Task SaveServersAsync(List<ServerProfileDto> servers) => Task.CompletedTask;
        public Task<bool> MergeHostKeyAsync(string hostPortKey, string fingerprint) => Task.FromResult(false);
        public Task<int> MergeTrustedHostKeysAsync(IEnumerable<KeyValuePair<string, string>> entries) => Task.FromResult(0);
        public Task MergeSettingAsync(Action<AppSettings> mutate) => Task.CompletedTask;
    }
}
