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

using System.Collections.Concurrent;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// A gateway without nc cannot run any pair of a port: once the first pair reports it, the other
/// pairs of that port are not tried, so the gateway is asked for one command only.
/// </summary>
public class DefaultCredentialViewModelToolMissingTests
{
    [Fact]
    public async Task APortWhoseFirstPairReportsNcMissing_IsCommandedOnce()
    {
        var calls = new ConcurrentBag<(string Service, int Port)>();
        var scanner = new ToolMissingScanner(calls);
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = "10.0.0.1";
        vm.AutoDetect = true;

        await QueuedSynchronizationContext.RunAndDrainAsync(() => vm.ScanCommand.ExecuteAsync(null));

        Assert.Single(calls);
        Assert.Single(vm.ScanResults);
        Assert.Equal(CredTestStatus.NotSupported, vm.ScanResults[0].Status);
        Assert.Equal(100, vm.ProgressValue);
    }

    private sealed class ToolMissingScanner(ConcurrentBag<(string Service, int Port)> calls) : ICredentialScanner
    {
        public Task<bool> ProbePortAsync(string host, int port, CancellationToken ct)
            => Task.FromResult(port == 80);

        public Task<CredTestResultDto> TestCredentialAsync(
            string host,
            int port,
            string service,
            string user,
            string pass,
            CancellationToken ct)
        {
            calls.Add((service, port));
            return Task.FromResult(new CredTestResultDto
            {
                Service = service,
                Port = port,
                Username = user,
                Password = pass,
                Status = CredTestStatus.NotSupported,
                ConnectionFailed = true,
            });
        }

        public void Cleanup()
        {
        }
    }
}
