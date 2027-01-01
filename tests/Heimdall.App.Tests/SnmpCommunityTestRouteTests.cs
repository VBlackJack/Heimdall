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
using Heimdall.Core.Localization;
using Heimdall.Core.Network;

namespace Heimdall.App.Tests;

/// <summary>The community test follows the selected route and says how it ended.</summary>
/// <remarks>Without a localizer the view model returns the keys, so the assertions name them.</remarks>
public sealed class SnmpCommunityTestRouteTests
{
    [Fact]
    public async Task Service_WithAGateway_NeverResolvesTheHostFromThisComputer()
    {
        var service = new SnmpWalkerService(new SshGatewayDto());

        Exception? failure = await Record.ExceptionAsync(
            () => service.TestCommunitiesAsync("device.invalid", null, CancellationToken.None));

        // The unit test host has no application services, so the gateway cannot be reached.
        Assert.IsType<SnmpCommunityNotTestedException>(failure);
    }

    [Theory]
    [InlineData(0, "ToolSnmpCommunityNoAnswer")]
    [InlineData(1, "ToolSnmpCommunityFound")]
    public async Task ViewModel_ACompletedTest_SaysHowItEnded(int accepted, string expected)
    {
        var results = Enumerable.Range(0, accepted)
            .Select(_ => new CommunityResult { Community = "public", Status = "Accepted", SysName = string.Empty })
            .ToList();
        using var vm = new SnmpWalkerViewModel(new FailingService(failure: null, results));

        await vm.TestCommunitiesAsync("10.0.0.1");

        Assert.Equal(expected, vm.CommunityOutcomeText);
    }

    [Fact]
    public async Task ViewModel_ATestThatDidNotRun_SaysNotTested()
    {
        using var vm = new SnmpWalkerViewModel(new FailingService(new SnmpCommunityNotTestedException()));

        await vm.TestCommunitiesAsync("10.0.0.1");

        Assert.Equal("ToolSnmpCommunityNotTested", vm.CommunityOutcomeText);
        Assert.False(vm.IsWalking);
    }

    [Fact]
    public async Task ViewModel_ATestThatFailed_SaysWhy()
    {
        const string Cause = "SSH gateway host key is not trusted for gw:22.";
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        using var vm = new SnmpWalkerViewModel(new FailingService(
            new SnmpCommunityNotTestedException(new InvalidOperationException(Cause))));
        vm.Initialize(localizer);

        await vm.TestCommunitiesAsync("10.0.0.1");

        Assert.Equal("Not tested: " + Cause, vm.CommunityOutcomeText);
        Assert.False(vm.IsWalking);
    }

    [Theory]
    [InlineData("RC=0\n1\n", true)]
    [InlineData("RC=1\n\n", false)]
    public void Gateway_ReadsTheExitStatusOfEachQuery(string output, bool accepted)
    {
        var scripts = new List<string>();

        IReadOnlyList<CommunityResult> results = SnmpWalkerService.ReadGatewayCommunities(
            "switch.example.com",
            script =>
            {
                scripts.Add(script);
                return output;
            },
            localize: null,
            CancellationToken.None);

        Assert.Equal(NetworkToolPresets.SnmpCommonCommunities.Count(), scripts.Count);
        Assert.Equal(accepted ? scripts.Count : 0, results.Count);
        Assert.All(scripts, script => Assert.Contains("snmpget -v2c -c ", script, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("RC=127\n\n")]
    [InlineData("")]
    public void Gateway_AQueryThatDidNotRun_IsNotTested(string output)
    {
        Assert.Throws<SnmpCommunityNotTestedException>(() => SnmpWalkerService.ReadGatewayCommunities(
            "switch.example.com", _ => output, localize: null, CancellationToken.None));
    }

    [Fact]
    public async Task ViewModel_AnUnexpectedFailure_IsShownAndTheBusyStateCleared()
    {
        using var vm = new SnmpWalkerViewModel(new FailingService(new InvalidOperationException("broken")));

        await vm.TestCommunitiesAsync("10.0.0.1");

        Assert.False(vm.IsWalking);
        Assert.True(vm.ShowError);
        Assert.Equal("ToolSnmpErrorConnection", vm.ErrorText);
    }

    private sealed class FailingService(
        Exception? failure, IReadOnlyList<CommunityResult>? results = null) : ISnmpWalkerService
    {
        public Task<IReadOnlyList<SnmpEntry>> WalkDirectAsync(
            string host, string community, string startOid, int timeoutMs,
            Action<SnmpWalkProgress>? onProgress, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<SnmpEntry>> WalkViaTunnelAsync(
            string host, string community, string oid,
            Action<SnmpWalkProgress>? onProgress, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<CommunityResult>> TestCommunitiesAsync(
            string host, Func<string, string>? localize, CancellationToken ct) =>
            failure is null
                ? Task.FromResult(results ?? [])
                : Task.FromException<IReadOnlyList<CommunityResult>>(failure);

        public void SetGateway(SshGatewayDto? gateway)
        {
        }
    }
}
