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
using System.Net.Sockets;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Renci.SshNet.Common;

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

    // Kills: the placeholder filter in DescribeException removed (a refused socket classifies
    // to a sentence that takes the host as an argument, which must never be shown unformatted).
    [Fact]
    public async Task DescribeException_SocketRefused_IsTheGenericSentenceWithNoPlaceholder()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();

        string message = TunnelFailureMessageResolver.DescribeException(
            new SocketException((int)SocketError.ConnectionRefused),
            localizer);

        Assert.Equal(localizer[SshLocalizationKeys.ErrorConnectionFailed], message);
        Assert.DoesNotContain('{', message);
    }

    // Kills: the classifier branch removed (everything answered with the generic sentence).
    [Fact]
    public async Task DescribeException_PassphraseRequired_IsItsFixedSentence()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();

        string message = TunnelFailureMessageResolver.DescribeException(
            new SshPassPhraseNullOrEmptyException(),
            localizer);

        Assert.Equal(localizer["ErrorSshPassphraseRequired"], message);
    }

    // Kills: the HasKey guard removed (a code with no catalogue entry would show the key name).
    [Fact]
    public async Task DescribeException_CodeWithoutACatalogueEntry_IsTheGenericSentence()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();

        string message = TunnelFailureMessageResolver.DescribeException(
            new GatewayChainException((SshFailureCode)9999, EnglishDetail),
            localizer);

        Assert.Equal(localizer[SshLocalizationKeys.ErrorConnectionFailed], message);
    }

    // Kills: the GatewayChainException branch switched to FailureClassifier.Classify (which
    // sees a plain InvalidOperationException and answers Unknown).
    [Fact]
    public async Task DescribeException_ChainDepthExceeded_IsTheLocalizedDepthSentence()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();

        string message = TunnelFailureMessageResolver.DescribeException(
            new GatewayChainException(SshFailureCode.ChainDepthExceeded, EnglishDetail),
            localizer);

        Assert.Equal(localizer["ErrorSshChainDepthExceeded"], message);
    }

    // Kills: the SSH-layer type gate removed (a cancellation classifies to the authentication
    // timeout sentence, which says nothing true about an exception from outside the SSH layer).
    [Fact]
    public async Task DescribeException_NonSshException_NeverReachesTheClassifier()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();
        string generic = localizer[SshLocalizationKeys.ErrorConnectionFailed];

        Assert.Equal(
            generic,
            TunnelFailureMessageResolver.DescribeException(new OperationCanceledException("protocol"), localizer));
        Assert.Equal(
            generic,
            TunnelFailureMessageResolver.DescribeException(new ArgumentException("protocol refused"), localizer));
    }

    // Kills: the failure code of the chain-setup catch in OpenManualTunnelAsync back to Unknown
    // (a circular chain would then be retried as if it were transient).
    [Fact]
    public async Task OpenManualTunnelAsync_CircularChain_ReportsTheChainFailureCode()
    {
        LocalizationManager localizer = await CreateEnglishLocalizerAsync();
        SshGatewayDto gatewayOne = new SshGatewayDto
        {
            Id = "gw1",
            Name = "one",
            Host = "gw1.example.test",
            User = "ssh-user",
            ParentGatewayId = "gw2"
        };
        SshGatewayDto gatewayTwo = new SshGatewayDto
        {
            Id = "gw2",
            Name = "two",
            Host = "gw2.example.test",
            User = "ssh-user",
            ParentGatewayId = "gw1"
        };
        AppSettings settings = new AppSettings { SshGateways = [gatewayOne, gatewayTwo] };
        using TunnelManager tunnelManager = new TunnelManager();
        using TunnelsViewModel viewModel = new TunnelsViewModel(
            new ChainTestHost(settings),
            localizer,
            tunnelManager,
            new ConnectionStateMachine(),
            new HostKeyStore(),
            RejectingHostKeyVerifier.Instance,
            new InMemoryConfigManager(),
            _ => new Heimdall.Ssh.Agents.SshAgentRegistry([]));
        NewTunnelDialogViewModel dialog = new NewTunnelDialogViewModel(
            settings.SshGateways,
            localizer,
            new HashSet<int>())
        {
            SelectedGateway = gatewayOne,
            RemoteHost = "target.example.test",
            RemotePort = 3389,
            LocalPort = 0
        };

        TunnelResult result = await viewModel.OpenManualTunnelAsync(dialog, settings, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.CircularChainDependency, result.FailureCode);
        Assert.Equal(localizer["ErrorSshCircularChainDependency"], result.ErrorMessage);
    }

    private sealed class ChainTestHost(AppSettings settings) : ITunnelsHost
    {
        public ConnectionViewModel Connection { get; } = new(
            new LocalizationManager(),
            null!,
            null!,
            new PaneCloseArbiter(),
            new SessionWindowService(static (_, _) => { }));

        public AppSettings? CurrentSettings { get; } = settings;

        public string StatusText { get; set; } = string.Empty;
    }

    private static async Task<LocalizationManager> CreateEnglishLocalizerAsync()
    {
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }
}
