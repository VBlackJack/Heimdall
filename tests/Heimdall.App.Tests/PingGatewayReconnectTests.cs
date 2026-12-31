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
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>A reconnect from a ping tick never asks, backs off, and says why it failed.</summary>
public sealed class PingGatewayReconnectTests
{
    private static readonly SshConnectionParams Hop = new() { Host = "gw.example.com", Port = 22, Username = "me" };

    [Fact]
    public void BackgroundAgentSignature_IsRefusedAndRecorded()
    {
        var recorder = new BackgroundPromptRecorder();
        var settings = new AppSettings { SshConfirmAgentSigning = true };

        Func<ISshAgentKey, bool>? confirm = ToolGatewayConnector.BuildAgentConfirm(
            settings, Hop, localizer: null, recorder, CancellationToken.None);

        Assert.NotNull(confirm);
        Assert.False(confirm(null!));
        Assert.True(recorder.AgentConfirmNeeded);
    }

    [Fact]
    public void Backoff_AfterAFailure_WaitsLongerEachTime()
    {
        var backoff = new GatewayReconnectBackoff();
        TimeSpan now = TimeSpan.FromHours(1);
        Assert.True(backoff.CanAttempt(now));

        backoff.Failed(now, needsUser: false);
        Assert.False(backoff.CanAttempt(now + TimeSpan.FromMilliseconds(500)));
        now += GatewayReconnectBackoff.InitialDelay;
        Assert.True(backoff.CanAttempt(now));

        backoff.Failed(now, needsUser: false);
        Assert.False(backoff.CanAttempt(now + GatewayReconnectBackoff.InitialDelay));
        Assert.True(backoff.CanAttempt(now + (GatewayReconnectBackoff.InitialDelay * 2)));

        for (int i = 0; i < 20; i++)
        {
            backoff.Failed(now, needsUser: false);
        }

        Assert.True(backoff.CanAttempt(now + GatewayReconnectBackoff.MaximumDelay));
    }

    [Fact]
    public void Backoff_WhenTheUserIsNeeded_StopsUntilReset()
    {
        var backoff = new GatewayReconnectBackoff();

        backoff.Failed(TimeSpan.Zero, needsUser: true);

        Assert.False(backoff.CanAttempt(TimeSpan.FromDays(1)));
        backoff.Reset();
        Assert.True(backoff.CanAttempt(TimeSpan.Zero));
    }

    [Fact]
    public void ReconnectFailure_TimeLimit_IsNamedByALocaleKey()
    {
        string message = PingService.DescribeReconnectFailure(
            new OperationCanceledException(), new BackgroundPromptRecorder());

        Assert.Equal("ToolPingGatewayNoAnswer", message);
    }

    [Fact]
    public void ReconnectFailure_RefusedPrompt_IsNamedByALocaleKey()
    {
        var recorder = new BackgroundPromptRecorder { AgentConfirmNeeded = true };

        string message = PingService.DescribeReconnectFailure(new InvalidOperationException("declined"), recorder);

        Assert.Equal("ToolPingGatewayNeedsApproval", message);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task ViewModel_ShowsTheReconnectFailureInTheUsersLanguage(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);

        foreach (string key in new[] { "ToolPingGatewayNoAnswer", "ToolPingGatewayNeedsApproval" })
        {
            var vm = new PingToolViewModel(new FailingPingService(key));
            vm.Initialize(localizer);

            await vm.StartAsync(new PingInputs("example.com", 1000, 1), 10);

            Assert.NotNull(vm.LatestResult);
            Assert.NotEqual(key, localizer[key]);
            Assert.Equal(localizer[key], vm.LatestResult!.StatusDetail);
        }
    }

    private sealed class FailingPingService(string message) : IPingService
    {
        public void SetGateway(SshGatewayDto? gateway)
        {
        }

        public Task StartSessionAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<PingProbeResult> PingAsync(string host, int seq, int timeoutMs, CancellationToken ct)
            => Task.FromResult(new PingProbeResult(seq, "10:00:00", -1, PingStatus.Error, 0, message, host));

        public void EndSession()
        {
        }

        public void Dispose()
        {
        }
    }
}
