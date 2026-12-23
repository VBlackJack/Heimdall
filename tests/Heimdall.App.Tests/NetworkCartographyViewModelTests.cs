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
using Heimdall.App.Tests.Fakes;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Discovery;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

public sealed class NetworkCartographyViewModelTests : IDisposable
{
    // Every scan saves a snapshot and then enforces the retention limit on the directory it
    // saved into. Before the directory was injected, each run of this class added two
    // snapshots to the developer's own history and deleted the oldest real ones.
    private readonly string _scanHistoryDirectory =
        Path.Combine(Path.GetTempPath(), "heimdall-cartography-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_scanHistoryDirectory))
        {
            Directory.Delete(_scanHistoryDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Scan_EmptySubnet_SetsError()
    {
        var vm = CreateViewModel();
        vm.Initialize(null);
        vm.Subnet = "   ";

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.True(vm.ShowError);
        Assert.False(vm.IsScanning);
        Assert.Contains("ToolNetMapErrorEmptySubnet", vm.StatusText);
    }

    [Fact]
    public async Task Scan_ValidSubnet_DelegatesToScanner()
    {
        var scanner = new FakeScanner
        {
            ScanResult = CreateSnapshot("10.0.0.0/30", "10.0.0.1")
        };
        var vm = CreateViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.Subnet = "10.0.0.0/30";

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(1, scanner.ScanCallCount);
        Assert.Equal("10.0.0.0/30", scanner.LastProfile?.Subnet);
    }

    [Fact]
    public async Task Scan_SavesItsSnapshotIntoTheInjectedHistoryDirectory()
    {
        var scanner = new FakeScanner
        {
            ScanResult = CreateSnapshot("10.0.0.0/30", "10.0.0.1")
        };
        var vm = CreateViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.Subnet = "10.0.0.0/30";

        await vm.ScanCommand.ExecuteAsync(null);

        string saved = Assert.Single(Directory.GetFiles(_scanHistoryDirectory, "scan_*.json"));
        Assert.EndsWith("_10.0.0.0-30.json", saved, StringComparison.Ordinal);
        Assert.Equal(Path.GetFileName(saved), Assert.Single(vm.GetHistoryList()).FileName);
    }

    [Fact]
    public async Task Scan_AutoAppendsSlash24()
    {
        var scanner = new FakeScanner
        {
            ScanResult = CreateSnapshot("10.0.0.1/24")
        };
        var vm = CreateViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.Subnet = "10.0.0.1";

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal("10.0.0.1/24", scanner.LastProfile?.Subnet);
    }

    [Fact]
    public async Task Scan_InvalidCidr_SetsError()
    {
        var scanner = new FakeScanner();
        var vm = CreateViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.Subnet = "not-a-subnet";

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.True(vm.ShowError);
        Assert.Equal(0, scanner.ScanCallCount);
    }

    [Fact]
    public async Task Scan_CompletesSuccessfully_UpdatesState()
    {
        var snapshot = CreateSnapshot("10.0.0.0/30", "10.0.0.1", "10.0.0.2");
        var scanner = new FakeScanner { ScanResult = snapshot };
        var vm = CreateViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.Subnet = "10.0.0.0/30";

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.False(vm.IsScanning);
        Assert.True(vm.ShowResults);
        Assert.Equal(2, vm.HostResults.Count);
        Assert.NotNull(vm.LastSnapshot);
        Assert.Contains("ToolNetMapStatusComplete", vm.StatusText);
    }

    [Fact]
    public async Task Cancel_StopsScanning()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new FakeScanner
        {
            OnScan = async (_, _, _, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return CreateSnapshot("10.0.0.0/30");
            }
        };

        var vm = CreateViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.Subnet = "10.0.0.0/30";

        var task = vm.ScanCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.CancelCommand.Execute(null);
        await task;

        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task BuildCsvExport_DelegatesToEngine()
    {
        var scanner = new FakeScanner
        {
            ScanResult = CreateSnapshot("10.0.0.0/30", "10.0.0.1")
        };
        var vm = CreateViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.Subnet = "10.0.0.0/30";

        await vm.ScanCommand.ExecuteAsync(null);
        var csv = vm.BuildCsvExport();

        Assert.Contains("10.0.0.1", csv);
    }

    [Fact]
    public void GetDrawIoXml_NoSnapshot_ReturnsNull()
    {
        var vm = CreateViewModel();
        vm.Initialize(null);

        Assert.Null(vm.GetDrawIoXml());
    }

    [Fact]
    public async Task ClearKb_ResetsStats()
    {
        var store = new InMemoryNetworkKnowledgeBaseStore();
        await store.SaveAsync(CreateNonEmptyKnowledgeBase());

        var vm = CreateViewModel(store);
        vm.Initialize(null);
        await vm.WaitForInitialLoadAsync();
        Assert.True(vm.CanClearKb);

        await vm.ClearKbCommand.ExecuteAsync(null);

        Assert.False(vm.CanClearKb);
        Assert.Contains("ToolNetMapKbStatsNever", vm.KbStatsText);
        Assert.Equal(0, KnowledgeBaseManager.HostCount(store.Current));
    }

    [Fact]
    public async Task Initialize_FollowedByClear_DoesNotOverwriteCleared()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new InMemoryNetworkKnowledgeBaseStore
        {
            LoadGate = gate
        };
        await store.SaveAsync(CreateNonEmptyKnowledgeBase());

        var vm = CreateViewModel(store);
        vm.Initialize(null);

        var clearTask = vm.ClearKbCommand.ExecuteAsync(null);
        var completedBeforeInitialLoad = await Task.WhenAny(clearTask, Task.Delay(100)) == clearTask;

        Assert.False(completedBeforeInitialLoad);

        gate.SetResult(true);
        await clearTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.CanClearKb);
        Assert.Contains("ToolNetMapKbStatsNever", vm.KbStatsText);
        Assert.Equal(0, KnowledgeBaseManager.HostCount(store.Current));
    }

    [Fact]
    public async Task InMemoryKnowledgeBaseStore_RoundTripsSavedState()
    {
        var store = new InMemoryNetworkKnowledgeBaseStore();
        var expected = CreateNonEmptyKnowledgeBase();

        await store.SaveAsync(expected);
        var actual = await store.LoadAsync();

        Assert.Same(expected, actual);
    }

    [Fact]
    public async Task RefreshLocalizedTexts_WritesTheStandingTextsInTheNewLanguage()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = await CreateComparedViewModelAsync(localizer);
        string englishKb = vm.KbStatsText;
        string englishStats = vm.StatsText;
        string englishDiff = vm.DiffText;
        Assert.NotEmpty(englishDiff);
        // The comparison is kept in memory: a language change must not read the history again.
        Directory.Delete(_scanHistoryDirectory, recursive: true);

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.NotEqual(englishKb, vm.KbStatsText);
        Assert.Equal(
            NetworkCartographyViewModel.DescribeKbStats(localizer, 1, localizer["ToolNetMapKbTimeAgoJustNow"]),
            vm.KbStatsText);
        Assert.NotEqual(englishStats, vm.StatsText);
        Assert.Equal(NetworkCartographyViewModel.DescribeStats(localizer, 1, 1, 1), vm.StatsText);
        Assert.NotEqual(englishDiff, vm.DiffText);
        Assert.Equal(
            NetworkCartographyViewModel.DescribeDiffNew(localizer, 1)
                + " | " + NetworkCartographyViewModel.DescribeDiffRemoved(localizer, 1),
            vm.DiffText);
        Assert.True(vm.ShowDiff);
    }

    [Fact]
    public async Task ClearComparison_IsNotUndoneByALanguageChange()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = await CreateComparedViewModelAsync(localizer);

        vm.ClearComparison();
        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.False(vm.ShowDiff);
        Assert.Empty(vm.DiffText);
    }

    [Fact]
    public async Task RefreshLocalizedTexts_DuringAScan_LeavesClearKbAsItWas()
    {
        var store = new InMemoryNetworkKnowledgeBaseStore();
        await store.SaveAsync(CreateNonEmptyKnowledgeBase());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new FakeScanner
        {
            OnScan = async (_, _, _, _) =>
            {
                started.TrySetResult();
                await release.Task;
                return CreateSnapshot("10.0.0.0/30");
            }
        };
        var vm = CreateViewModel(store);
        vm.Initialize(await CreateLocalizerAsync());
        await vm.WaitForInitialLoadAsync();
        vm.SetScanner(scanner);
        vm.Subnet = "10.0.0.0/30";
        var scan = vm.ScanCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.CanClearKb);

        vm.RefreshLocalizedTexts();

        Assert.True(vm.CanClearKb);
        release.SetResult();
        await scan;
    }

    [Fact]
    public async Task RefreshLocalizedTexts_BeforeTheInitialLoadEnds_WritesNothing()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new InMemoryNetworkKnowledgeBaseStore { LoadGate = gate };
        var vm = CreateViewModel(store);
        vm.Initialize(await CreateLocalizerAsync());

        vm.RefreshLocalizedTexts();

        Assert.Empty(vm.KbStatsText);
        Assert.Empty(vm.StatsText);
        Assert.Empty(vm.DiffText);
        gate.SetResult(true);
        await vm.WaitForInitialLoadAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefreshLocalizedTexts_WritesTheStatusOfAFinishedScanAgain(bool foundHosts)
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = CreateViewModel();
        vm.Initialize(localizer);
        await vm.WaitForInitialLoadAsync();
        vm.SetScanner(new FakeScanner
        {
            OnScan = (_, _, _, _) => Task.FromResult(
                foundHosts ? CreateSnapshot("10.0.0.0/30", "10.0.0.1") : CreateSnapshot("10.0.0.0/30")),
        });
        vm.Subnet = "10.0.0.0/30";
        await vm.ScanCommand.ExecuteAsync(null);
        string english = vm.StatusText;

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.NotEqual(english, vm.StatusText);
        Assert.Equal(
            foundHosts
                ? NetworkCartographyViewModel.DescribeComplete(
                    localizer, 1, 1, 1, TimeSpan.Zero, System.Globalization.CultureInfo.CurrentCulture)
                : localizer["ToolNetMapNoHostsFound"],
            vm.StatusText);
    }

    [Fact]
    public async Task RefreshLocalizedTexts_KeepsTheReasonOfAFailedScan()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = CreateViewModel();
        vm.Initialize(localizer);
        await vm.WaitForInitialLoadAsync();
        vm.SetScanner(new FakeScanner
        {
            OnScan = (_, _, _, _) => throw new InvalidOperationException("reason from the scanner"),
        });
        vm.Subnet = "10.0.0.0/30";
        await vm.ScanCommand.ExecuteAsync(null);

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal(
            string.Format(localizer["ToolNetMapErrorScanFailed"], "reason from the scanner"),
            vm.StatusText);
        Assert.True(vm.ShowError);
    }

    [Fact]
    public async Task RefreshLocalizedTexts_DuringAScan_WritesTheStatusAndProgressAgain()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new FakeScanner
        {
            OnScan = async (_, _, _, _) =>
            {
                await release.Task;
                return CreateSnapshot("10.0.0.0/30");
            }
        };
        var vm = CreateViewModel();
        vm.Initialize(localizer);
        await vm.WaitForInitialLoadAsync();
        vm.SetScanner(scanner);
        vm.Subnet = "10.0.0.0/30";
        var scan = vm.ScanCommand.ExecuteAsync(null);
        string englishStatus = vm.StatusText;
        Assert.NotEmpty(vm.ProgressText);

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.NotEqual(englishStatus, vm.StatusText);
        Assert.Equal(string.Format(localizer["ToolNetMapStatusDiscovery"], 0, 2), vm.StatusText);
        Assert.Equal(string.Format(localizer["ToolNetMapScanProgress"], 0, 2), vm.ProgressText);
        Assert.True(vm.IsScanning);
        release.SetResult();
        await scan.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, scanner.ScanCallCount);
        // The line the scan cleared stays cleared.
        vm.RefreshLocalizedTexts();
        Assert.Empty(vm.ProgressText);
    }

    [Fact]
    public async Task RefreshLocalizedTexts_DoesNotBringBackTheLineBeforeOneWrittenAsIs()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = CreateViewModel();
        vm.Initialize(localizer);
        await vm.WaitForInitialLoadAsync();
        vm.ShowStatus(() => localizer["ToolNetMapKbCleared"]);
        vm.StatusText = "gateway removed";

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal("gateway removed", vm.StatusText);
    }

    [Fact]
    public void ARow_TakesTheTranslatedTextsAndKeepsTheRest()
    {
        var row = new Heimdall.App.Views.Tools.NetworkCartographyView.CartographyRowViewModel
        {
            IpAddress = "10.0.0.1",
            TlsStatus = "old tls",
            DetailTooltip = "old tooltip",
        };
        var raised = new List<string?>();
        row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        row.TakeTranslatedTexts(new Heimdall.App.Views.Tools.NetworkCartographyView.CartographyRowViewModel
        {
            TlsStatus = "new tls",
            CertStatus = "new certificate",
            DetailTooltip = "new tooltip",
        });

        Assert.Equal("10.0.0.1", row.IpAddress);
        Assert.Equal("new tls", row.TlsStatus);
        Assert.Equal("new certificate", row.CertStatus);
        Assert.Equal("new tooltip", row.DetailTooltip);
        Assert.Contains(nameof(row.TlsStatus), raised);
    }

    /// <summary>
    /// A finished scan compared with an older one that had another host: one new, one removed.
    /// </summary>
    private async Task<NetworkCartographyViewModel> CreateComparedViewModelAsync(LocalizationManager localizer)
    {
        await ScanHistoryManager.SaveSnapshotAsync(
            _scanHistoryDirectory,
            CreateSnapshot("10.0.1.0/30", "10.0.0.9") with { Timestamp = DateTime.UtcNow.AddDays(-1) });
        var vm = CreateViewModel();
        vm.Initialize(localizer);
        await vm.WaitForInitialLoadAsync();
        vm.SetScanner(new FakeScanner { ScanResult = CreateSnapshot("10.0.0.0/30", "10.0.0.1") });
        vm.Subnet = "10.0.0.0/30";
        await vm.ScanCommand.ExecuteAsync(null);
        vm.CompareWithHistory(Assert.Single(vm.GetHistoryList(), entry => entry.Subnet == "10.0.1.0/30").FileName);
        return vm;
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync()
    {
        var manager = new LocalizationManager();
        await manager.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return manager;
    }

    private NetworkCartographyViewModel CreateViewModel(InMemoryNetworkKnowledgeBaseStore? store = null)
        => new(store ?? new InMemoryNetworkKnowledgeBaseStore(), _scanHistoryDirectory);

    private static NetworkKnowledgeBase CreateNonEmptyKnowledgeBase() => new(
        1,
        DateTime.UtcNow,
        new KnowledgeBaseTtlConfig(),
        new Dictionary<string, KnownHost>(StringComparer.OrdinalIgnoreCase)
        {
            ["10.0.0.1"] = KnowledgeBaseManager.MergeHost(
                null,
                CreateHost("10.0.0.1"),
                DateTime.UtcNow,
                "test")
        });

    private static NetworkScanSnapshot CreateSnapshot(string subnet, params string[] hostIps)
    {
        return new NetworkScanSnapshot(
            "test",
            DateTime.UtcNow,
            new ScanProfile(subnet, ScanDepth.Quick, null, 50, 2000, false, true),
            null,
            TimeSpan.Zero,
            hostIps.Select(CreateHost).ToList(),
            null);
    }

    private static HostScanResult CreateHost(string ipAddress)
    {
        return new HostScanResult(
            ipAddress,
            $"host-{ipAddress.Replace('.', '-')}.lab",
            true,
            5,
            [new ServiceResult(80, true, "HTTP", null, null, 1)],
            new RoleMatch("Web Server", 80, ["HTTP"]),
            [new RoleMatch("Web Server", 80, ["HTTP"])]);
    }

    private sealed class FakeScanner : ICartographyScanner
    {
        public NetworkScanSnapshot? ScanResult { get; set; }

        public List<string>? RemoteSubnets { get; set; }

        public int ScanCallCount { get; private set; }

        public ScanProfile? LastProfile { get; private set; }

        public Func<ScanProfile, NetworkKnowledgeBase?, Action<CartographyScanProgress>?, CancellationToken, Task<NetworkScanSnapshot>>? OnScan { get; set; }

        public async Task<NetworkScanSnapshot> ScanAsync(
            ScanProfile profile,
            NetworkKnowledgeBase? knowledgeBase,
            Action<CartographyScanProgress>? onProgress,
            CancellationToken ct)
        {
            ScanCallCount++;
            LastProfile = profile;

            if (OnScan is not null)
            {
                return await OnScan(profile, knowledgeBase, onProgress, ct);
            }

            onProgress?.Invoke(new CartographyScanProgress
            {
                Phase = "Discovery",
                StatusKey = "ToolNetMapStatusDiscovery",
                StatusArgs = ["0", "1"],
                IsIndeterminate = true,
                Completed = 0,
                Total = 1,
            });

            var snapshot = ScanResult ?? CreateSnapshot(profile.Subnet);
            var completed = 0;
            foreach (var host in snapshot.Hosts)
            {
                completed++;
                onProgress?.Invoke(new CartographyScanProgress
                {
                    Phase = "TunnelScan",
                    StatusKey = "ToolNetMapTunnelScanningHost",
                    StatusArgs = [host.IpAddress, completed.ToString(), snapshot.Hosts.Count.ToString()],
                    IsIndeterminate = false,
                    Completed = completed,
                    Total = snapshot.Hosts.Count,
                    CompletedHost = host,
                });
            }

            return snapshot;
        }

        public Task<List<string>> DetectRemoteSubnetsAsync(CancellationToken ct)
            => Task.FromResult(RemoteSubnets ?? []);

        public void SetGateway(Heimdall.Core.Configuration.SshGatewayDto? gateway)
        {
        }

        public void Cleanup()
        {
        }
    }
}
