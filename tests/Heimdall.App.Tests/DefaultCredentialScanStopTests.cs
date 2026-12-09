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
/// Stop during a check that is waiting on a server ends the scan as stopped, never as failed, and
/// the scanner's own timeout still reads as a timeout.
/// </summary>
public class DefaultCredentialScanStopTests
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A server that accepts, says nothing, and closes the connection only when released. A stop does
    /// not interrupt a connect already blocked in the SSH library: the tests cancel first, then
    /// release, so the blocked check fails promptly after the cancellation and no timer is involved.
    /// </summary>
    private static ScriptedTcpServer SilentServer(TaskCompletionSource accepted, TaskCompletionSource release)
        => new(async (_, ct) =>
        {
            accepted.TrySetResult();
            await release.Task.WaitAsync(ct);
        });

    private static TaskCompletionSource NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData("SSH")]
    [InlineData("Redis")]
    [InlineData("FTP")]
    public async Task AStopWhileACheckWaitsOnTheServer_EndsInACancellation(string service)
    {
        TaskCompletionSource accepted = NewSignal();
        TaskCompletionSource release = NewSignal();
        using ScriptedTcpServer server = SilentServer(accepted, release);
        using var cts = new CancellationTokenSource();

        Task<CredTestResultDto> check = CredentialScanTestScanner.Create().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, service, "root", "root", cts.Token);
        await accepted.Task.WaitAsync(HangGuard);
        await cts.CancelAsync();
        release.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.WaitAsync(HangGuard));
    }

    [Fact]
    public async Task TheScannersOwnSshTimeout_StaysATimeout_NotACancellation()
    {
        const int ShortTimeoutMs = 500;
        using var server = new ScriptedTcpServer((_, ct) => Task.Delay(Timeout.Infinite, ct));

        CredTestResultDto result = await CredentialScanTestScanner.Create(sshConnectTimeoutMs: ShortTimeoutMs)
            .TestCredentialAsync(
                CredentialScanTestScanner.Loopback, server.Port, "SSH", "root", "root", CancellationToken.None)
            .WaitAsync(HangGuard);

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.StartsWith(DefaultCredentialScanner.TimedOutDetailKey + "|SSH|", result.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AScanStoppedDuringACheck_EndsWithTheStoppedSummary_NotTheFailedOne()
    {
        TaskCompletionSource accepted = NewSignal();
        TaskCompletionSource release = NewSignal();
        using ScriptedTcpServer server = SilentServer(accepted, release);
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetScanner(new SshOnlyScanner(CredentialScanTestScanner.Create(), server.Port));
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = CredentialScanTestScanner.Loopback;
        vm.AutoDetect = true;

        Task scan = vm.ScanCommand.ExecuteAsync(null);
        await accepted.Task.WaitAsync(HangGuard);
        vm.CancelCommand.Execute(null);
        release.TrySetResult();
        await scan.WaitAsync(HangGuard);

        Assert.False(vm.ShowError);
        Assert.Equal(
            DefaultCredentialEngine.BuildSummaryText(vm.ScanResults, key => key, scanFinished: false),
            vm.SummaryText);
    }

    /// <summary>Reports only the SSH port open and sends every SSH check to the fake server's port.</summary>
    private sealed class SshOnlyScanner(DefaultCredentialScanner inner, int serverPort) : ICredentialScanner
    {
        private const int SshPort = 22;

        public Task<bool> ProbePortAsync(string host, int port, CancellationToken ct)
            => Task.FromResult(port == SshPort);

        public Task<CredTestResultDto> TestCredentialAsync(
            string host,
            int port,
            string service,
            string user,
            string pass,
            CancellationToken ct)
            => inner.TestCredentialAsync(host, serverPort, service, user, pass, ct);

        public void Cleanup() => inner.Cleanup();
    }
}
