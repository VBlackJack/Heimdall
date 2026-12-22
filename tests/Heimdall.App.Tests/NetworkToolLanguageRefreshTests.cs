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
using Heimdall.App.Converters;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Network;

namespace Heimdall.App.Tests;

/// <summary>
/// The texts the network tool view models hold are written again after a language change, and a
/// text that is not theirs is left alone.
/// </summary>
public sealed class NetworkToolLanguageRefreshTests
{
    private const string RouteNotice = "route notice";

    [Fact]
    public async Task Firewall_ProgressAndSummary_FollowTheLanguage()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = new FirewallTesterViewModel(new FakeFirewallService());
        vm.Initialize(localizer);
        await vm.TestAsync(["127.0.0.1"], [22]);
        string english = vm.SummaryText;

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.NotEqual(english, vm.SummaryText);
        Assert.Equal(
            FirewallTesterViewModel.DescribeSummary(localizer, new FwProbeSummary(1, 0, 0, 1)),
            vm.SummaryText);
        Assert.Equal(localizer.Format("ToolFwProgress", 1, 1), vm.ProgressCountText);
    }

    [Fact]
    public async Task Firewall_AnErrorFollows_AndALaterNoticeIsKept()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = new FirewallTesterViewModel(
            new FakeFirewallService { Failure = new InvalidOperationException("boom") });
        vm.Initialize(localizer);
        await vm.TestAsync(["127.0.0.1"], [22]);

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal(localizer.Format("ToolTunnelFailed", "boom"), vm.ErrorText);

        vm.ErrorText = RouteNotice;
        await localizer.SwitchLocaleAsync("en");
        vm.RefreshLocalizedTexts();

        Assert.Equal(RouteNotice, vm.ErrorText);
    }

    [Fact]
    public async Task Snmp_AnErrorAndTheStatusFollow_AndALaterNoticeIsKept()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = new SnmpWalkerViewModel(new SnmpWalkerService());
        vm.Initialize(localizer);
        await vm.WalkAsync(string.Empty, "public", "1.3.6.1");

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal(localizer["ToolValidationHostRequired"], vm.ErrorText);
        Assert.Equal(localizer["ToolValidationHostRequired"], vm.StatusText);

        vm.ErrorText = RouteNotice;
        await localizer.SwitchLocaleAsync("en");
        vm.RefreshLocalizedTexts();

        Assert.Equal(RouteNotice, vm.ErrorText);
        Assert.Equal(localizer["ToolValidationHostRequired"], vm.StatusText);
    }

    [Fact]
    public async Task Snmp_ACommunityResult_IsWordedInTheLanguageOfTheEndOfTheRun()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = new SnmpWalkerViewModel(new FakeCommunityService());
        vm.Initialize(localizer);

        await vm.TestCommunitiesAsync("127.0.0.1");

        Assert.Equal(localizer["ToolSnmpCommunityAccepted"], Assert.Single(vm.GetCommunityResults()).Status);
    }

    [Fact]
    public async Task Traceroute_AnErrorFollows_AndALaterNoticeIsKept()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = new TracerouteViewModel(
            new FakeTraceService { Failure = new InvalidOperationException("boom") });
        vm.Initialize(localizer);
        await vm.TraceAsync(new TraceInputs("127.0.0.1", 5));

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal(localizer.Format("ToolTraceErrorResolve", "boom"), vm.ErrorText);
        Assert.Equal(localizer["ToolTraceResolving"], vm.StatusText);

        vm.ErrorText = RouteNotice;
        await localizer.SwitchLocaleAsync("en");
        vm.RefreshLocalizedTexts();

        Assert.Equal(RouteNotice, vm.ErrorText);
    }

    [Fact]
    public async Task Traceroute_AFailureAfterARouteNotice_IsShownAsANewError()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        TracerouteViewModel? vm = null;
        List<string> shown = [];
        var service = new FakeTraceService
        {
            Failure = new InvalidOperationException("boom"),
            BeforeFailure = () =>
            {
                // The route notice, written as the view writes it, while the trace runs.
                vm!.ShowError = false;
                vm.ErrorText = RouteNotice;
                vm.ShowError = true;
                shown.Clear();
            },
        };
        vm = new TracerouteViewModel(service);
        vm.Initialize(localizer);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TracerouteViewModel.ShowError) && vm.ShowError)
            {
                shown.Add(vm.ErrorText);
            }
        };

        await vm.TraceAsync(new TraceInputs("127.0.0.1", 5));

        Assert.Equal(localizer.Format("ToolTraceErrorResolve", "boom"), Assert.Single(shown));
    }

    [Fact]
    public async Task Traceroute_TheCompletionLine_FollowsTheLanguage()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = new TracerouteViewModel(new FakeTraceService());
        vm.Initialize(localizer);
        await vm.TraceAsync(new TraceInputs("127.0.0.1", 5));

        await localizer.SwitchLocaleAsync("fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal(TracerouteViewModel.DescribeComplete(localizer, 0), vm.StatusText);
    }

    [Fact]
    public async Task Smb_AnErrorFollows_AndIsMarkedAsAReword()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = new SmbEnumeratorViewModel(new FakeSmbService());
        vm.UpdateLocalizer(localizer);
        vm.HostInput = "bad host name";
        vm.EnumerateCommand.Execute(null);
        List<bool> marks = [];
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SmbEnumeratorViewModel.ErrorMessage))
            {
                marks.Add(vm.IsRelocalizing);
            }
        };

        await localizer.SwitchLocaleAsync("fr");

        Assert.Equal(localizer["ErrorInvalidHost"], vm.ErrorMessage);
        Assert.True(Assert.Single(marks));
        Assert.False(vm.IsRelocalizing);
    }

    [Fact]
    public async Task Smb_ALaterNotice_IsNotReplacedByTheOlderError()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        var vm = new SmbEnumeratorViewModel(new FakeSmbService());
        vm.UpdateLocalizer(localizer);
        vm.HostInput = "bad host name";
        vm.EnumerateCommand.Execute(null);

        vm.HasError = false;
        vm.ErrorMessage = RouteNotice;
        vm.HasError = true;
        await localizer.SwitchLocaleAsync("fr");

        Assert.Equal(RouteNotice, vm.ErrorMessage);
    }

    [Fact]
    public void TracerouteRowName_WordsTheStatusFromTheRawValue()
    {
        object name = new HopAccessibleRowNameConverter().Convert(
            ["{0} {1} {2}", 1, "10.0.0.1", HopStatus.Timeout],
            typeof(string),
            null!,
            System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal($"1 10.0.0.1 {LocalizationSource.Instance["ToolTraceStatusTimeout"]}", name);
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync()
    {
        var manager = new LocalizationManager();
        await manager.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return manager;
    }

    private sealed class FakeFirewallService : IFirewallTesterService
    {
        public Exception? Failure { get; init; }

        public Task<IReadOnlyList<FwProbeResult>> TestMatrixAsync(
            IReadOnlyList<string> hosts,
            IReadOnlyList<int> ports,
            Action<FwProbeProgress>? onProgress,
            CancellationToken ct) => Failure is null
                ? Task.FromResult<IReadOnlyList<FwProbeResult>>([new FwProbeResult("127.0.0.1", 22, ProbeStatus.Open, 1)])
                : Task.FromException<IReadOnlyList<FwProbeResult>>(Failure);

        public void SetGateway(SshGatewayDto? gateway)
        {
        }
    }

    private sealed class FakeCommunityService : ISnmpWalkerService
    {
        public Task<IReadOnlyList<SnmpEntry>> WalkDirectAsync(
            string host,
            string community,
            string startOid,
            int timeoutMs,
            Action<SnmpWalkProgress>? onProgress,
            CancellationToken ct) => Task.FromResult<IReadOnlyList<SnmpEntry>>([]);

        public Task<IReadOnlyList<SnmpEntry>> WalkViaTunnelAsync(
            string host,
            string community,
            string oid,
            Action<SnmpWalkProgress>? onProgress,
            CancellationToken ct) => Task.FromResult<IReadOnlyList<SnmpEntry>>([]);

        public Task<IReadOnlyList<CommunityResult>> TestCommunitiesAsync(
            string host,
            Func<string, string>? localize,
            CancellationToken ct) => Task.FromResult<IReadOnlyList<CommunityResult>>(
                [new CommunityResult { Community = "public", Status = "worded before the change" }]);

        public void SetGateway(SshGatewayDto? gateway)
        {
        }
    }

    private sealed class FakeTraceService : ITracerouteService
    {
        public Exception? Failure { get; init; }

        public Action? BeforeFailure { get; init; }

        public Task<bool> TraceAsync(
            TraceInputs inputs,
            IProgress<TraceHopResult>? onHop,
            IProgress<(int Current, int Total)>? onProgress,
            IProgress<HopHostnameUpdate>? onHostname,
            CancellationToken ct)
        {
            BeforeFailure?.Invoke();
            return Failure is null ? Task.FromResult(true) : Task.FromException<bool>(Failure);
        }

        public void SetGateway(SshGatewayDto? gateway)
        {
        }
    }

    private sealed class FakeSmbService : ISmbEnumerationService
    {
        public Task<SmbEnumOutcome> EnumerateAsync(SmbEnumInputs inputs, CancellationToken ct)
            => Task.FromResult(new SmbEnumOutcome(null, "ToolSmbErrorConnection", null));

        public void SetGateway(SshGatewayDto? gateway)
        {
        }
    }
}
