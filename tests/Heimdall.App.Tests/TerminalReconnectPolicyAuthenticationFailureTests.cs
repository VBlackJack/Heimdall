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

using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A process exit that named a sign-in failure is carried as that failure and is never retried.
/// </summary>
public sealed class TerminalReconnectPolicyAuthenticationFailureTests
{
    private const int FatalExitCode = 1;

    [Theory]
    [InlineData(SshFailureCode.AuthRejected)]
    [InlineData(SshFailureCode.KeyRejected)]
    [InlineData(SshFailureCode.NoSupportedAuth)]
    [InlineData(SshFailureCode.TooManyAuthFailures)]
    [InlineData(SshFailureCode.KeyboardInteractiveNoPassword)]
    public void AnAuthenticationFailure_IsCarriedAsAFailureThatIsNeverRetried(SshFailureCode code)
    {
        SshSessionDisconnectInfo disconnect = TerminalReconnectPolicy.ClassifyProcessExit(
            FatalExitCode,
            autoReconnectOnProcessExit: true,
            suppressAutoReconnect: false,
            authenticationFailure: code);

        Assert.False(disconnect.IsClean);
        Assert.NotNull(disconnect.Failure);
        Assert.Equal(code, disconnect.Failure.Code);
        Assert.True(disconnect.SuppressAutoReconnect);
        Assert.False(SshReconnectPolicy.AllowsAutoReconnect(disconnect));
        Assert.True(TerminalReconnectPolicy.IsAuthenticationFailure(disconnect));
    }

    [Fact]
    public void AnAuthenticationFailure_KeepsTheExitCodeDetail_AndCarriesNoProcessText()
    {
        SshSessionDisconnectInfo disconnect = TerminalReconnectPolicy.ClassifyProcessExit(
            FatalExitCode,
            autoReconnectOnProcessExit: true,
            suppressAutoReconnect: false,
            authenticationFailure: SshFailureCode.AuthRejected);

        Assert.Equal(SshLocalizationKeys.SshDisconnectProcessExited, disconnect.MessageKey);
        Assert.Equal([(object?)FatalExitCode], disconnect.MessageArguments);
        Assert.Null(disconnect.Message);
        Assert.True(disconnect.Failure!.IsFatal);
        Assert.Null(disconnect.Failure.OriginalException);
    }

    [Fact]
    public void ACleanExit_IsStillClean_EvenWhenAFailureIsPassed()
    {
        SshSessionDisconnectInfo disconnect = TerminalReconnectPolicy.ClassifyProcessExit(
            exitCode: 0,
            autoReconnectOnProcessExit: true,
            suppressAutoReconnect: false,
            authenticationFailure: SshFailureCode.AuthRejected);

        Assert.True(disconnect.IsClean);
        Assert.Null(disconnect.Failure);
        Assert.False(TerminalReconnectPolicy.IsAuthenticationFailure(disconnect));
    }

    [Fact]
    public void WithoutAFailure_ANonZeroExit_IsStillRetriedLikeBefore()
    {
        SshSessionDisconnectInfo disconnect = TerminalReconnectPolicy.ClassifyProcessExit(
            FatalExitCode,
            autoReconnectOnProcessExit: true);

        Assert.Null(disconnect.Failure);
        Assert.True(SshReconnectPolicy.AllowsAutoReconnect(disconnect));
        Assert.False(TerminalReconnectPolicy.IsAuthenticationFailure(disconnect));
    }

    [Fact]
    public void ANetworkFailure_IsNotAnAuthenticationFailure()
    {
        SshSessionDisconnectInfo disconnect = SshSessionDisconnectInfo.FromFailure(
            new SshFailureInfo(SshFailureCode.NetworkRefused, "refused", IsFatal: false));

        Assert.False(TerminalReconnectPolicy.IsAuthenticationFailure(disconnect));
    }
}
