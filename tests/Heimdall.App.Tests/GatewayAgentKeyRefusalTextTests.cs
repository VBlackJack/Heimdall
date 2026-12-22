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
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Plink;
using Renci.SshNet;

namespace Heimdall.App.Tests;

/// <summary>
/// What a gateway that names an agent key says when no agent holds it.
/// </summary>
/// <remarks>
/// The fingerprint used here is malformed on purpose: it is refused before any agent is asked, so
/// nothing depends on the agents of the machine running the tests.
/// </remarks>
[Collection("ExternalToolLaunchFileLogger")]
public sealed class GatewayAgentKeyRefusalTextTests : IDisposable
{
    private const string GatewaySentenceKey = "ErrorSshGatewayAgentKeyNotLoaded";
    private const string Fingerprint = "SHA256:not-a-key";
    private const string Loopback = "127.0.0.1";
    private const int GatewayPort = 2222;

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), $"heimdall-gateway-agent-key-{Guid.NewGuid():N}");
    private readonly string _keyFilePath;
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public GatewayAgentKeyRefusalTextTests()
    {
        Directory.CreateDirectory(_logDirectory);
        _keyFilePath = Path.Combine(_logDirectory, "gateway.pem");
        File.WriteAllText(_keyFilePath, "never read: the agent key is refused first");
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task ATunnelResult_NamesTheFingerprintTheGatewayAsksFor(string language)
    {
        LocalizationManager localizer = await ShippedAsync(language);

        TunnelResult built = TunnelManager.ClassifyAndBuildFailureResult(
            new SshAgentKeyNotLoadedException(Fingerprint), () => { }, isChained: false);
        string? message = TunnelFailureMessageResolver.Localize(built, localizer).ErrorMessage;

        Assert.Equal(SshFailureCode.AgentKeyNotLoaded, built.FailureCode);
        AssertGatewaySentence(localizer, Fingerprint, message);
    }

    [Theory]
    [InlineData("SHA256:{0}{broken", "SHA256:{0}{broken")]
    [InlineData("SHA256:first\r\nsecond", "SHA256:first second")]
    public async Task AHandEditedFingerprint_IsShownOnOneLineAndNeverAsAFormat(string stored, string shown)
    {
        LocalizationManager localizer = await ShippedAsync("en");
        var refused = new SshAgentKeyNotLoadedException(stored);

        TunnelResult built = TunnelManager.ClassifyAndBuildFailureResult(refused, () => { }, isChained: true);

        AssertGatewaySentence(localizer, shown, TunnelFailureMessageResolver.Localize(built, localizer).ErrorMessage);
        AssertGatewaySentence(localizer, shown, TunnelFailureMessageResolver.DescribeException(refused, localizer));
    }

    [Fact]
    public async Task AProfileThroughTheGateway_ReportsTheSameSentenceAndCode_AndLogsNoFingerprint()
    {
        LocalizationManager localizer = await ShippedAsync("en");
        ConnectionStateMachine stateMachine = new();
        using TunnelManager manager = NewManager();
        TunnelService service = new(
            manager,
            new HostKeyStore(),
            new HostKeyTrustService(new HostKeyStore()),
            stateMachine,
            localizer,
            RejectingHostKeyVerifier.Instance,
            new NeverProbedPlinkHostKeyProbe(),
            agentRegistryFactory: static _ => new SshAgentRegistry([]),
            puttySessionRegistry: new InMemoryPuttySessionRegistry());
        SshGatewayDto gateway = Gateway();
        ServerProfileDto server = new()
        {
            Id = "server",
            RemoteServer = "target.example.test",
            RemotePort = 4455,
            ConnectionType = "RDP",
            SshGatewayId = gateway.Id,
            UseDirectConnection = false
        };

        TunnelSetupOutcome outcome = await service.SetupTunnelIfNeededAsync(
            server, 4455, new AppSettings { SshGateways = [gateway] }, CancellationToken.None);

        Assert.False(outcome.Success);
        Assert.Equal(SshFailureCode.AgentKeyNotLoaded, outcome.FailureCode);
        AssertGatewaySentence(localizer, Fingerprint, outcome.ErrorMessage);
        Assert.Equal(ConnectionState.Error, stateMachine.GetState(server.Id));
        Assert.Equal(outcome.ErrorMessage, stateMachine.GetStateData(server.Id)?.ErrorMessage);
        AssertLogNamesNoFingerprint();
    }

    [Fact]
    public async Task AProfileThroughAGatewayWithNoKeyFile_ReportsTheSameSentenceAndCode_BeforeAnyDial()
    {
        LocalizationManager localizer = await ShippedAsync("en");
        ConnectionStateMachine stateMachine = new();
        using TunnelManager manager = NewManager();
        TunnelService service = new(
            manager,
            new HostKeyStore(),
            new HostKeyTrustService(new HostKeyStore()),
            stateMachine,
            localizer,
            RejectingHostKeyVerifier.Instance,
            new NeverProbedPlinkHostKeyProbe(),
            agentRegistryFactory: static _ => new SshAgentRegistry([]),
            puttySessionRegistry: new InMemoryPuttySessionRegistry());
        SshGatewayDto gateway = Gateway();
        gateway.KeyPath = null;
        ServerProfileDto server = new()
        {
            Id = "server",
            RemoteServer = "target.example.test",
            RemotePort = 4455,
            ConnectionType = "RDP",
            SshGatewayId = gateway.Id,
            UseDirectConnection = false
        };

        TunnelSetupOutcome outcome = await service.SetupTunnelIfNeededAsync(
            server, 4455, new AppSettings { SshGateways = [gateway] }, CancellationToken.None);

        Assert.False(outcome.Success);
        Assert.Equal(SshFailureCode.AgentKeyNotLoaded, outcome.FailureCode);
        AssertGatewaySentence(localizer, Fingerprint, outcome.ErrorMessage);
        Assert.Equal(ConnectionState.Error, stateMachine.GetState(server.Id));
        Assert.Equal(outcome.ErrorMessage, stateMachine.GetStateData(server.Id)?.ErrorMessage);
        string log = ReadLog();
        Assert.Contains("Tunnel preflight refused", log, StringComparison.Ordinal);
        Assert.DoesNotContain("not-a-key", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFreeTunnelThroughTheGateway_SaysTheSameSentence_AndLogsNoFingerprint()
    {
        LocalizationManager localizer = await ShippedAsync("en");
        SshGatewayDto gateway = Gateway();
        AppSettings settings = new() { SshGateways = [gateway] };
        using TunnelManager manager = NewManager();
        using TunnelsViewModel viewModel = new(
            new TestTunnelsHost(settings),
            localizer,
            manager,
            new ConnectionStateMachine(),
            new HostKeyStore(),
            RejectingHostKeyVerifier.Instance,
            new InMemoryConfigManager(),
            _ => new SshAgentRegistry([]));
        NewTunnelDialogViewModel dialog = new(settings.SshGateways, localizer, new HashSet<int>())
        {
            SelectedGateway = gateway,
            RemoteHost = "target.example.test",
            RemotePort = 3389,
            LocalPort = 0
        };

        TunnelResult result = await viewModel.OpenManualTunnelAsync(dialog, settings, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.AgentKeyNotLoaded, result.FailureCode);
        AssertGatewaySentence(localizer, Fingerprint, result.ErrorMessage);
        AssertLogNamesNoFingerprint();
    }

    [Fact]
    public async Task AToolRoute_ThrowsTheGatewaySentence_AndKeepsTheRefusalAsItsCause()
    {
        LocalizationManager localizer = await ShippedAsync("en");
        SshConnectionParams hop = ToolHop();

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ToolGatewayConnector.ConnectCoreAsync(
                [hop], Trust(hop), localizer, keepAliveSeconds: 30, CancellationToken.None));

        AssertGatewaySentence(localizer, Fingerprint, error.Message);
        Assert.IsType<SshAgentKeyNotLoadedException>(error.InnerException);
        AssertLogNamesNoFingerprint();
    }

    [Fact]
    public async Task AToolRoute_LeavesAnotherFailureUnchanged()
    {
        LocalizationManager localizer = await ShippedAsync("en");
        SshConnectionParams hop = ToolHop();
        NotSupportedException failure = new("unrelated");

        NotSupportedException error = await Assert.ThrowsAsync<NotSupportedException>(() =>
            ToolGatewayConnector.ConnectCoreAsync(
                [hop], Trust(hop), localizer, keepAliveSeconds: 30, CancellationToken.None,
                createClient: (_, _) => throw failure));

        Assert.Same(failure, error);
    }

    [Fact]
    public async Task TheGatewayTest_SaysTheSignInFailed_AndCopiesNoFingerprint()
    {
        LocalizationManager localizer = await ShippedAsync("en");
        SshGatewayDto gateway = Gateway();
        GatewayDialogViewModel viewModel = GatewayDialogViewModel.FromDto(gateway);
        viewModel.Localizer = localizer;
        viewModel.ConfigureDiagnostics([], (_, _, _, _, _) => Task.FromResult<IReadOnlyList<GatewayDiagnosticStep>>(
            [new(1, false, false, SshFailureCode.AgentKeyNotLoaded, 3)]));

        await viewModel.TestGatewayRouteCommand.ExecuteAsync(null);

        Assert.Contains(localizer["GatewayDiagnosticAuth"], viewModel.DiagnosticReport, StringComparison.Ordinal);
        Assert.DoesNotContain(Fingerprint, viewModel.DiagnosticReport, StringComparison.Ordinal);
    }

    private static void AssertGatewaySentence(LocalizationManager localizer, string shown, string? message)
    {
        Assert.Equal(localizer.Format(GatewaySentenceKey, shown), message);
        Assert.Contains(shown, message, StringComparison.Ordinal);
        Assert.DoesNotContain(
            localizer[SshLocalizationKeys.ErrorConnectionFailed], message, StringComparison.Ordinal);
    }

    private void AssertLogNamesNoFingerprint()
    {
        string log = ReadLog();

        // The refusal itself is logged, so an empty capture cannot pass for a clean one.
        Assert.Contains("The chosen SSH agent key is not loaded", log, StringComparison.Ordinal);
        Assert.DoesNotContain("not-a-key", log, StringComparison.Ordinal);
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string path = Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log"));
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private static async Task<LocalizationManager> ShippedAsync(string language)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), language);
        return localizer;
    }

    private SshGatewayDto Gateway() => new()
    {
        Id = "gateway",
        Name = "bastion",
        Host = "gw.example.test",
        Port = GatewayPort,
        User = "audit",
        KeyPath = _keyFilePath,
        SshAgentKeyFingerprint = Fingerprint
    };

    private static SshConnectionParams ToolHop() => new()
    {
        Host = Loopback,
        Port = GatewayPort,
        Username = "audit",
        Password = "not-used",
        AgentKeyFingerprint = Fingerprint
    };

    private static HostKeyTrustService Trust(SshConnectionParams hop)
    {
        HostKeyTrustService trust = new(new HostKeyStore());
        trust.TrustForSession(hop.Host, hop.Port, "synthetic", "ssh-ed25519");
        return trust;
    }

    // The real client factory refuses the key; nothing is ever dialled.
    private static TunnelManager NewManager() => new(
        static (_, host, port, _, _, _) => Task.FromResult(new PinnedFingerprintVerifier(host, port, "SHA256:pinned")),
        SshConnectionFactory.CreateSshClient,
        static (_, _, _, _, _, _) => throw new InvalidOperationException("These tests never dial."));

    private sealed class TestTunnelsHost(AppSettings settings) : ITunnelsHost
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

    private sealed class NeverProbedPlinkHostKeyProbe : IPlinkHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string plinkPath,
            string host,
            int port,
            string? username,
            int timeoutMs,
            CancellationToken ct) =>
            throw new InvalidOperationException("These tests never reach the Plink fallback.");
    }
}
