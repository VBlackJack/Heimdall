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
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Discovery;

namespace Heimdall.App.Tests;

/// <summary>Cartography tabs share one knowledge base file, each through its own store.</summary>
public sealed class CartographySharedKnowledgeBaseTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly string _directory = Directory.CreateTempSubdirectory("heimdall-kb-").FullName;

    private string KnowledgeBasePath => Path.Combine(_directory, "kb.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task TwoScansThatOverlap_BothStayInTheKnowledgeBase()
    {
        var first = new HeldScanner("10.0.1.1");
        var second = new HeldScanner("10.0.2.1");
        Task firstScan = StartScan(first, "10.0.1.0/30");
        Task secondScan = StartScan(second, "10.0.2.0/30");
        await Task.WhenAll(first.Started, second.Started).WaitAsync(Wait);

        first.Release();
        await firstScan.WaitAsync(Wait);
        second.Release();
        await secondScan.WaitAsync(Wait);

        NetworkKnowledgeBase stored = await KnowledgeBaseManager.LoadAsync(KnowledgeBasePath);
        Assert.NotNull(KnowledgeBaseManager.Lookup(stored, "10.0.1.1"));
        Assert.NotNull(KnowledgeBaseManager.Lookup(stored, "10.0.2.1"));
    }

    [Fact]
    public async Task AClearDuringAScan_IsNotUndoneByTheScan()
    {
        var earlier = new HeldScanner("10.0.1.1");
        earlier.Release();
        await StartScan(earlier, "10.0.1.0/30").WaitAsync(Wait);
        var running = new HeldScanner("10.0.2.1");
        Task scan = StartScan(running, "10.0.2.0/30");
        await running.Started.WaitAsync(Wait);

        await CreateViewModel().ClearKbCommand.ExecuteAsync(null);
        running.Release();
        await scan.WaitAsync(Wait);

        NetworkKnowledgeBase stored = await KnowledgeBaseManager.LoadAsync(KnowledgeBasePath);
        Assert.Null(KnowledgeBaseManager.Lookup(stored, "10.0.1.1"));
        Assert.NotNull(KnowledgeBaseManager.Lookup(stored, "10.0.2.1"));
    }

    private NetworkCartographyViewModel CreateViewModel()
    {
        var vm = new NetworkCartographyViewModel(
            new FileNetworkKnowledgeBaseStore(KnowledgeBasePath), Path.Combine(_directory, "history"));
        vm.Initialize(null);
        return vm;
    }

    private Task StartScan(ICartographyScanner scanner, string subnet)
    {
        NetworkCartographyViewModel vm = CreateViewModel();
        vm.SetScanner(scanner);
        vm.Subnet = subnet;
        return vm.ScanCommand.ExecuteAsync(null);
    }

    private sealed class HeldScanner(string address) : ICartographyScanner
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public void Release() => _release.TrySetResult();

        public async Task<NetworkScanSnapshot> ScanAsync(
            ScanProfile profile,
            NetworkKnowledgeBase? knowledgeBase,
            Action<CartographyScanProgress>? onProgress,
            CancellationToken ct)
        {
            _started.TrySetResult();
            await _release.Task;
            var host = new HostScanResult(address, null, true, 1, [], null, []);
            return new NetworkScanSnapshot(address, DateTime.UtcNow, profile, null, TimeSpan.Zero, [host]);
        }

        public Task<List<string>> DetectRemoteSubnetsAsync(CancellationToken ct) => Task.FromResult<List<string>>([]);

        public void SetGateway(SshGatewayDto? gateway)
        {
        }

        public void Cleanup()
        {
        }
    }
}
