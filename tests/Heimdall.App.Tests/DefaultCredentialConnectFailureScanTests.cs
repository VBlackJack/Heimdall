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
/// A port whose service could not be reached is tried once: the other credentials would fail the
/// same way. An Error row that does not say so does not stop the port.
/// </summary>
public class DefaultCredentialConnectFailureScanTests
{
    [Fact]
    public async Task APortThatCouldNotBeReached_IsTestedOnce_AndTheOthersAreStillScanned()
    {
        var calls = new ConcurrentBag<(string Service, int Port)>();
        var vm = NewViewModel(new ErrorScanner(calls, connectionFailed: true));

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(1, calls.Count(call => call is { Service: "SSH", Port: 22 }));
        Assert.True(
            calls.Count(call => call is { Service: "VNC", Port: 5901 }) > 1,
            "the other port was not scanned after the first one could not be reached");
        Assert.Equal(100, vm.ProgressValue);
    }

    [Fact]
    public async Task AnErrorRowThatDoesNotSayTheServiceWasUnreachable_DoesNotStopThePort()
    {
        var calls = new ConcurrentBag<(string Service, int Port)>();
        var vm = NewViewModel(new ErrorScanner(calls, connectionFailed: false));

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.True(
            calls.Count(call => call is { Service: "SSH", Port: 22 }) > 1,
            "every credential of the port should have been tried");
    }

    private static DefaultCredentialViewModel NewViewModel(ICredentialScanner scanner)
    {
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = "10.0.0.1";
        vm.AutoDetect = true;
        return vm;
    }

    private sealed class ErrorScanner : ICredentialScanner
    {
        private readonly ConcurrentBag<(string Service, int Port)> _calls;
        private readonly bool _connectionFailed;

        public ErrorScanner(ConcurrentBag<(string Service, int Port)> calls, bool connectionFailed)
        {
            _calls = calls;
            _connectionFailed = connectionFailed;
        }

        public Task<bool> ProbePortAsync(string host, int port, CancellationToken ct)
            => Task.FromResult(port is 22 or 5900 or 5901);

        public Task<CredTestResultDto> TestCredentialAsync(
            string host,
            int port,
            string service,
            string user,
            string pass,
            CancellationToken ct)
        {
            _calls.Add((service, port));
            bool fails = service == "SSH" || (service == "VNC" && port == 5900);
            return Task.FromResult(new CredTestResultDto
            {
                Service = service,
                Port = port,
                Username = user,
                Password = pass,
                Status = fails ? CredTestStatus.Error : CredTestStatus.Changed,
                ConnectionFailed = fails && _connectionFailed,
            });
        }

        public void Cleanup()
        {
        }
    }
}
