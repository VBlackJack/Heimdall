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
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The final results of a default credential scan must not depend on when the progress reports
/// reach the view model: <c>Progress&lt;T&gt;</c> posts them to a context that can run them late
/// or out of order.
/// </summary>
public class DefaultCredentialResultOrderTests
{
    private const int SshPort = 22;
    private const int TelnetPort = 23;

    [Fact]
    public async Task TheFinalResultsAndProgress_AreInPlaceBeforeAnyProgressReportRuns()
    {
        var context = new QueuedSynchronizationContext();
        var vm = CreateViewModel(openPorts: [SshPort]);

        await StartScanUnder(context, vm);

        Assert.NotEmpty(vm.ScanResults);
        Assert.Equal(CredentialCount("SSH"), vm.ScanResults.Count);
        Assert.Equal(100, vm.ProgressValue);

        int rowsBeforeDrain = vm.ScanResults.Count;
        context.RunPostedCallbacks();

        Assert.Equal(rowsBeforeDrain, vm.ScanResults.Count);
        Assert.Equal(100, vm.ProgressValue);
    }

    [Fact]
    public async Task ProgressReportsRunNewestFirst_TheFinalResultsHoldEveryRow()
    {
        var context = new QueuedSynchronizationContext();
        var vm = CreateViewModel(openPorts: [SshPort, TelnetPort]);
        int expectedRows = CredentialCount("SSH") + CredentialCount("Telnet");

        await StartScanUnder(context, vm);
        context.DrainReversed();

        Assert.Equal(expectedRows, vm.ScanResults.Count);
        Assert.Equal(CredentialCount("SSH"), vm.ScanResults.Count(row => row.Service == "SSH"));
        Assert.Equal(CredentialCount("Telnet"), vm.ScanResults.Count(row => row.Service == "Telnet"));
        Assert.Equal(100, vm.ProgressValue);
    }

    [Fact]
    public async Task ProgressReportsRunNewestFirst_TheSummaryCountsEveryRow()
    {
        var context = new QueuedSynchronizationContext();
        var vm = CreateViewModel(openPorts: [SshPort, TelnetPort]);
        List<CredTestResultDto> everyRow =
        [
            .. Enumerable.Range(0, CredentialCount("SSH")).Select(index => DefaultRow("SSH", SshPort, index)),
            .. Enumerable.Range(0, CredentialCount("Telnet")).Select(index => DefaultRow("Telnet", TelnetPort, index)),
        ];
        string expected = DefaultCredentialEngine.BuildSummaryText(everyRow, key => key);

        await StartScanUnder(context, vm);
        Assert.Equal(expected, vm.SummaryText);

        context.DrainReversed();

        Assert.Equal(expected, vm.SummaryText);
    }

    /// <summary>
    /// Starts the scan with the queued context installed, so the view model's progress object
    /// captures it, and puts the previous context back before returning. The fake scanner completes
    /// synchronously, so the command is already done when it returns.
    /// </summary>
    private static Task StartScanUnder(QueuedSynchronizationContext context, DefaultCredentialViewModel vm)
    {
        SynchronizationContext? original = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            Task scan = vm.ScanCommand.ExecuteAsync(null);
            Assert.True(scan.IsCompleted, "The fake scanner must complete the scan synchronously.");
            return scan;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
    }

    private static DefaultCredentialViewModel CreateViewModel(int[] openPorts)
    {
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetScanner(new AllDefaultScanner(openPorts));
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = "10.0.0.1";
        vm.AutoDetect = true;
        return vm;
    }

    private static int CredentialCount(string service)
        => DefaultCredentialPresets.CredentialsByService[service].Count;

    private static CredTestResultDto DefaultRow(string service, int port, int index) => new()
    {
        Service = service,
        Port = port,
        Username = "user" + index,
        Password = "pass",
        Status = CredTestStatus.Default,
    };

    private sealed class AllDefaultScanner(int[] openPorts) : ICredentialScanner
    {
        public Task<bool> ProbePortAsync(string host, int port, CancellationToken ct)
            => Task.FromResult(openPorts.Contains(port));

        public Task<CredTestResultDto> TestCredentialAsync(
            string host,
            int port,
            string service,
            string user,
            string pass,
            CancellationToken ct)
            => Task.FromResult(new CredTestResultDto
            {
                Service = service,
                Port = port,
                Username = user,
                Password = pass,
                Status = CredTestStatus.Default,
            });

        public void Cleanup()
        {
        }
    }
}
