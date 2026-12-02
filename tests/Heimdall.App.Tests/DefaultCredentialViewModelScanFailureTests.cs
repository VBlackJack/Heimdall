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
using Heimdall.Core.Configuration;
using Heimdall.Core.Security;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// A scan that fails outside its checks shows a fixed localized sentence with the kind of error,
/// never the exception message, which can carry a command line and the password tested with it.
/// </summary>
public class DefaultCredentialViewModelScanFailureTests
{
    private const string Secret = "--password='s3cret'";

    [Theory]
    [MemberData(nameof(FailingExceptions))]
    public async Task AScanThatFails_ShowsAFixedSentence_NeverTheExceptionMessage(Exception failure, string expectedKey)
    {
        var vm = CreateViewModel(failure, gateway: null);

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.True(vm.ShowError);
        Assert.Equal(expectedKey, vm.ErrorMessage);
        Assert.DoesNotContain("s3cret", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("--password", vm.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AScanThatFailsThroughAGateway_ShowsTheGatewaySentence_NeverTheExceptionMessage()
    {
        var gateway = new SshGatewayDto { Host = "gateway.example", Port = 22 };
        var vm = CreateViewModel(new InvalidOperationException(Secret), gateway);

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.True(vm.ShowError);
        Assert.Equal(DefaultCredentialViewModel.ScanGatewayFailedKey, vm.ErrorMessage);
        Assert.DoesNotContain("s3cret", vm.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSentence_NamesTheKindOfError_AndTheTimeoutHasItsOwn()
    {
        string failed = DefaultCredentialViewModel.ScanFailureMessage(
            new InvalidOperationException(Secret), throughGateway: false, key => key + "|{0}");
        string gateway = DefaultCredentialViewModel.ScanFailureMessage(
            new InvalidOperationException(Secret), throughGateway: true, key => key + "|{0}");
        string late = DefaultCredentialViewModel.ScanFailureMessage(
            new SshOperationTimeoutException(Secret), throughGateway: false, key => key + "|{0}");

        Assert.Equal(DefaultCredentialViewModel.ScanFailedKey + "|" + nameof(InvalidOperationException), failed);
        Assert.Equal(DefaultCredentialViewModel.ScanGatewayFailedKey + "|" + nameof(InvalidOperationException), gateway);
        Assert.Equal(DefaultCredentialViewModel.ScanTimedOutKey + "|{0}", late);
    }

    [Theory]
    [MemberData(nameof(TimeoutExceptions))]
    public async Task ATimeoutThroughAGateway_ReadsAsAGatewayFailure_WithTheTypeName(Exception failure)
    {
        var gateway = new SshGatewayDto { Host = "gateway.example", Port = 22 };
        var vm = CreateViewModel(failure, gateway);

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.True(vm.ShowError);
        Assert.Equal(DefaultCredentialViewModel.ScanGatewayFailedKey, vm.ErrorMessage);
        Assert.DoesNotContain("s3cret", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(
            DefaultCredentialViewModel.ScanGatewayFailedKey + "|" + failure.GetType().Name,
            DefaultCredentialViewModel.ScanFailureMessage(failure, throughGateway: true, key => key + "|{0}"));
    }

    public static TheoryData<Exception> TimeoutExceptions() => new()
    {
        new SshOperationTimeoutException(Secret),
        new TimeoutException(Secret),
    };

    public static TheoryData<Exception, string> FailingExceptions() => new()
    {
        { new InvalidOperationException(Secret), DefaultCredentialViewModel.ScanFailedKey },
        { new SshOperationTimeoutException(Secret), DefaultCredentialViewModel.ScanTimedOutKey },
        { new TimeoutException(Secret), DefaultCredentialViewModel.ScanTimedOutKey },
    };

    private static DefaultCredentialViewModel CreateViewModel(Exception failure, SshGatewayDto? gateway)
    {
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetGateway(gateway);
        vm.SetScanner(new FailingScanner(failure));
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = "10.0.0.1";
        vm.AutoDetect = true;
        return vm;
    }

    private sealed class FailingScanner(Exception failure) : ICredentialScanner
    {
        public Task<bool> ProbePortAsync(string host, int port, CancellationToken ct) => Task.FromException<bool>(failure);

        public Task<CredTestResultDto> TestCredentialAsync(
            string host,
            int port,
            string service,
            string user,
            string pass,
            CancellationToken ct)
            => Task.FromException<CredTestResultDto>(failure);

        public void Cleanup()
        {
        }
    }
}
