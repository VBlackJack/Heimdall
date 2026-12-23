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

using System.ComponentModel;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Network;

namespace Heimdall.App.Tests;

/// <summary>
/// An error of an earlier attempt does not stay above a later run of the firewall tester, and a
/// route notice that is still true does. The view is read as source: it cannot be built without
/// the application resources.
/// </summary>
public sealed class FirewallTesterStaleErrorTests
{
    [Fact]
    public async Task ANewRun_ClearsTheEarlierErrorBeforeItReportsItIsRunning()
    {
        var service = new FlakyFirewallService { Failure = new InvalidOperationException("boom") };
        var vm = new FirewallTesterViewModel(service);
        await vm.TestAsync(["127.0.0.1"], [22]);
        Assert.True(vm.ShowError);
        service.Failure = null;
        List<bool> errorShownWhenTheRunStarted = [];
        vm.PropertyChanged += (object? _, PropertyChangedEventArgs e) =>
        {
            if (e.PropertyName == nameof(FirewallTesterViewModel.IsTesting) && vm.IsTesting)
            {
                errorShownWhenTheRunStarted.Add(vm.ShowError);
            }
        };

        await vm.TestAsync(["127.0.0.1"], [22]);

        Assert.False(Assert.Single(errorShownWhenTheRunStarted));
        Assert.False(vm.ShowError);
        Assert.Empty(vm.ErrorText);
    }

    [Fact]
    public void StartingATest_HidesTheEarlierErrorBeforeValidation()
    {
        string method = Method("private async Task StartTestAsync()");

        string fromClear = SourceStatements.AssertStatementChain(method, "_viewError = null;");
        string fromReset = SourceStatements.AssertStatementChain(
            "{" + fromClear,
            "ResetKeepingRouteNotice(showEmptyState: false);");

        SourceStatements.AssertStatementChain(
            "{" + fromReset,
            "var (hosts, ports, errorKey) = _vm.ParseAndValidateInputs(");
    }

    [Fact]
    public void TheRouteNotice_IsKeptUntilAGatewayIsChosenAgain()
    {
        SourceStatements.AssertStatementChain(
            Method("private void ResetKeepingRouteNotice("),
            "if (_routeNotice is not null)",
            "TxtError.Visibility = Visibility.Visible;");
        SourceStatements.AssertStatementChain(
            Method("private void ReportRouteStatus("),
            "_routeNotice = message;");
        SourceStatements.AssertStatementChain(
            Method("private void OnGatewaySelected("),
            "if (gateway is not null)",
            "_routeNotice = null;");
    }

    private static string Method(string signature) => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "Views", "Tools", "FirewallTesterView.xaml.cs"),
        signature);

    private sealed class FlakyFirewallService : IFirewallTesterService
    {
        public Exception? Failure { get; set; }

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
}
