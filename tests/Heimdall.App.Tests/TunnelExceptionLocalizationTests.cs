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
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

public sealed class TunnelExceptionLocalizationTests
{
    private const string EnglishDetail = "raw english detail naming gw-secret-host";

    [Fact]
    public async Task DescribeException_CircularChain_IsTheLocalizedChainSentence()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();
        GatewayChainException exception = new GatewayChainException(
            SshFailureCode.CircularChainDependency,
            EnglishDetail);

        string message = TunnelFailureMessageResolver.DescribeException(exception, localizer);

        Assert.Equal(localizer["ErrorSshCircularChainDependency"], message);
        Assert.DoesNotContain(EnglishDetail, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DescribeException_UnclassifiedException_IsTheGenericConnectionSentence()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();

        string message = TunnelFailureMessageResolver.DescribeException(
            new InvalidOperationException(EnglishDetail),
            localizer);

        Assert.Equal(localizer[SshLocalizationKeys.ErrorConnectionFailed], message);
        Assert.DoesNotContain(EnglishDetail, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetupTunnelIfNeededAsync_UnknownGateway_ShowsNoExceptionText()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();
        using TunnelManager tunnelManager = new TunnelManager();
        TunnelService service = new TunnelService(
            tunnelManager,
            new HostKeyStore(),
            new HostKeyTrustService(new HostKeyStore()),
            new ConnectionStateMachine(),
            localizer,
            RejectingHostKeyVerifier.Instance);
        ServerProfileDto server = new ServerProfileDto
        {
            Id = "server-unknown-gateway",
            RemoteServer = "target.example.test",
            RemotePort = 22,
            SshGatewayId = "gw-missing-id",
            UseDirectConnection = false
        };
        AppSettings settings = new AppSettings { SshGateways = [] };

        TunnelSetupOutcome outcome = await service.SetupTunnelIfNeededAsync(
            server,
            22,
            settings,
            CancellationToken.None);

        Assert.False(outcome.Success);
        Assert.Equal(localizer[SshLocalizationKeys.ErrorConnectionFailed], outcome.ErrorMessage);
    }

    [Fact]
    public async Task SetupTunnelIfNeededAsync_CircularChain_ShowsTheLocalizedSentence()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();
        SshGatewayDto gatewayOne = new SshGatewayDto
        {
            Id = "gw1",
            Host = "gw1.example.test",
            User = "ssh-user",
            ParentGatewayId = "gw2"
        };
        SshGatewayDto gatewayTwo = new SshGatewayDto
        {
            Id = "gw2",
            Host = "gw2.example.test",
            User = "ssh-user",
            ParentGatewayId = "gw1"
        };
        using TunnelManager tunnelManager = new TunnelManager();
        TunnelService service = new TunnelService(
            tunnelManager,
            new HostKeyStore(),
            new HostKeyTrustService(new HostKeyStore()),
            new ConnectionStateMachine(),
            localizer,
            RejectingHostKeyVerifier.Instance);
        ServerProfileDto server = new ServerProfileDto
        {
            Id = "server-circular-text",
            RemoteServer = "target.example.test",
            RemotePort = 22,
            SshGatewayId = "gw1",
            UseDirectConnection = false
        };
        AppSettings settings = new AppSettings { SshGateways = [gatewayOne, gatewayTwo] };

        TunnelSetupOutcome outcome = await service.SetupTunnelIfNeededAsync(
            server,
            22,
            settings,
            CancellationToken.None);

        Assert.False(outcome.Success);
        Assert.Equal(localizer["ErrorSshCircularChainDependency"], outcome.ErrorMessage);
    }

    private static async Task<LocalizationManager> CreateEnglishLocalizerAsync()
    {
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }
}
