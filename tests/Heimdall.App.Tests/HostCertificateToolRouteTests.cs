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
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.TestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// The tool gateway and the gateway diagnostic apply the certificate rules, also for a gateway
/// trusted through an authority alone. Driven through a real key exchange with a loopback server.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class HostCertificateToolRouteTests : IDisposable
{
    private const string Loopback = "127.0.0.1";
    private const string ServerKeyType = "ecdsa-sha2-nistp256";

    private readonly TestHostAuthority _authority = new();
    private readonly FakeSshCertificateServer _server;
    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _trust;
    private readonly string _keyPath = Path.Combine(Path.GetTempPath(), "heimdall-route-" + Guid.NewGuid().ToString("N"));

    public HostCertificateToolRouteTests()
    {
        _server = new FakeSshCertificateServer(key => _authority.Certify(key, Loopback));
        _trust = new HostKeyTrustService(_store);
        File.WriteAllText(_keyPath, SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, "route@test").PrivateKey);
    }

    public void Dispose()
    {
        _server.Dispose();
        File.Delete(_keyPath);
    }

    private void TrustAuthority(string? fingerprint = null)
        => _store.AddCertAuthority("*", fingerprint ?? _authority.Fingerprint);

    private void PinAnotherKey()
        => _trust.Trust(Loopback, _server.Port, "SHA256:another-key", ServerKeyType, HostKeySource.UserConfirmed);

    private SshConnectionParams Hop(string host, int port)
        => new() { Host = host, Port = port, Username = "audit", KeyPath = _keyPath };

    private async Task<Exception?> ToolGatewayConnectAsync(int? port = null, bool throughParent = false)
    {
        LocalizationManager localizer = await EnglishAsync();
        SshConnectionParams hop = Hop(Loopback, port ?? _server.Port);
        SshConnectionParams[] chain = throughParent ? [hop, Hop("target.invalid", 22)] : [hop];
        return await Record.ExceptionAsync(async () =>
        {
            using Renci.SshNet.SshClient client = await ToolGatewayConnector.ConnectCoreAsync(
                chain, _trust, localizer, keepAliveSeconds: 30, CancellationToken.None, hostKeyStore: _store);
        });
    }

    private async Task AssertPastTheHostKeyAsync(Exception? ended)
    {
        Assert.NotNull(ended);
        Assert.IsNotType<HostKeyRejectedException>(ended);
        Assert.True(await _server.ReceivedNewKeysAsync());
    }

    private static async Task AssertRefusedAsync(Exception? ended, string key, params object[] arguments)
    {
        LocalizationManager localizer = await EnglishAsync();
        InvalidOperationException refusal = Assert.IsType<InvalidOperationException>(ended);
        Assert.Equal(arguments.Length == 0 ? localizer[key] : localizer.Format(key, arguments), refusal.Message);
    }

    private Task AssertNotTrustedAsync(Exception? ended, int port)
        => AssertRefusedAsync(ended, "ErrorGatewayHostKeyNotTrusted", Loopback, port);

    [Fact]
    public async Task ToolGateway_AppliesTheCertificateRulesToAPinnedHop()
    {
        TrustAuthority();
        PinAnotherKey();

        await AssertPastTheHostKeyAsync(await ToolGatewayConnectAsync());
    }

    [Fact]
    public async Task ToolGateway_ReachesAGatewayTrustedThroughTheAuthorityAlone()
    {
        TrustAuthority();

        await AssertPastTheHostKeyAsync(await ToolGatewayConnectAsync());
        Assert.Null(_trust.GetEffectiveEntry(Loopback, _server.Port));
    }

    [Fact]
    public async Task ToolGateway_WithoutAPin_RefusesACertificateOfAnotherAuthority()
    {
        TrustAuthority(new TestHostAuthority().Fingerprint);

        await AssertNotTrustedAsync(await ToolGatewayConnectAsync(), _server.Port);
        Assert.False(await _server.ReceivedNewKeysAsync());
    }

    [Fact]
    public async Task ToolGateway_WithoutAPin_SaysThatACertificateForAnotherNameIsInvalid()
    {
        using FakeSshCertificateServer other = new(key => _authority.Certify(key, "elsewhere.invalid"));
        TrustAuthority();

        await AssertRefusedAsync(await ToolGatewayConnectAsync(other.Port), "ErrorSshHostCertificateInvalid");
        Assert.False(await other.ReceivedNewKeysAsync());
    }

    [Fact]
    public async Task ToolGateway_WithoutAPin_SaysThatTheKeyIsRevoked()
    {
        TrustAuthority();
        _store.AddRevokedKey("*", _server.Fingerprint);

        await AssertRefusedAsync(await ToolGatewayConnectAsync(), "ErrorSshHostKeyRevoked");
        Assert.False(await _server.ReceivedNewKeysAsync());
    }

    [Fact]
    public async Task ToolGateway_AcceptsACertifiedParentWithoutAPin()
    {
        TrustAuthority();

        Exception? ended = await ToolGatewayConnectAsync(throughParent: true);

        Assert.True(await _server.ReceivedNewKeysAsync());
        LocalizationManager localizer = await EnglishAsync();
        Assert.NotEqual(
            localizer.Format("ErrorGatewayHostKeyNotTrusted", Loopback, _server.Port),
            Assert.IsType<InvalidOperationException>(ended).Message);
    }

    [Fact]
    public async Task ToolGateway_NamesTheParentNoCertificateVouchesFor()
    {
        TrustAuthority(new TestHostAuthority().Fingerprint);

        await AssertNotTrustedAsync(await ToolGatewayConnectAsync(throughParent: true), _server.Port);
        Assert.False(await _server.ReceivedNewKeysAsync());
    }

    [Fact]
    public async Task ToolGateway_SaysThatAParentCertificateForAnotherNameIsInvalid()
    {
        using FakeSshCertificateServer other = new(key => _authority.Certify(key, "elsewhere.invalid"));
        TrustAuthority();

        await AssertRefusedAsync(
            await ToolGatewayConnectAsync(other.Port, throughParent: true), "ErrorSshHostCertificateInvalid");
        Assert.False(await other.ReceivedNewKeysAsync());
    }

    [Fact]
    public async Task ToolGateway_WithoutAPin_RefusesAServerThatPresentsNoCertificate()
    {
        using FakeSshHostKeyServer plain = new();
        TrustAuthority();

        await AssertNotTrustedAsync(await ToolGatewayConnectAsync(plain.Port), plain.Port);
    }

    [Fact]
    public async Task ToolGateway_WithoutAPinOrAnAuthority_StillAsksForTrust()
        => Assert.IsType<InvalidOperationException>(await ToolGatewayConnectAsync());

    private void Pin(int port, string fingerprint)
        => _trust.Trust(Loopback, port, fingerprint, ServerKeyType, HostKeySource.UserConfirmed);

    [Fact]
    public async Task ToolGateway_SaysThatTheCertificateOfAPinnedGatewayIsInvalid()
    {
        using FakeSshCertificateServer other = new(key => _authority.Certify(key, "elsewhere.invalid"));
        TrustAuthority();
        Pin(other.Port, other.Fingerprint);

        await AssertRefusedAsync(await ToolGatewayConnectAsync(other.Port), "ErrorSshHostCertificateInvalid");
        Assert.False(await other.ReceivedNewKeysAsync());
    }

    [Fact]
    public async Task ToolGateway_SaysThatTheKeyOfAPinnedGatewayIsRevoked()
    {
        TrustAuthority();
        PinAnotherKey();
        _store.AddRevokedKey("*", _server.Fingerprint);

        await AssertRefusedAsync(await ToolGatewayConnectAsync(), "ErrorSshHostKeyRevoked");
        Assert.False(await _server.ReceivedNewKeysAsync());
    }

    [Fact]
    public async Task ToolGateway_SaysThatAPinnedKeyChanged()
    {
        using FakeSshHostKeyServer plain = new();
        Pin(plain.Port, "SHA256:another-key");

        Exception? ended = await ToolGatewayConnectAsync(plain.Port);

        LocalizationManager localizer = await EnglishAsync();
        Assert.Equal(
            SshFailureMessageBuilder.HostKeyMismatch(localizer, "SHA256:another-key", plain.Fingerprint),
            Assert.IsType<InvalidOperationException>(ended).Message);
    }

    [Fact]
    public async Task ToolGateway_SaysThatTheAgentDidNotAnswer()
    {
        Pin(_server.Port, _server.Fingerprint);
        LocalizationManager localizer = await EnglishAsync();

        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ToolGatewayConnector.ConnectCoreAsync(
                [Hop(Loopback, _server.Port)], _trust, localizer, keepAliveSeconds: 30, CancellationToken.None,
                connectClient: (_, _) => throw new SshAgentTimeoutException(new TimeoutException()),
                hostKeyStore: _store));

        Assert.Equal(localizer[TunnelMessageKeys.MessageKeyAgentNotAnswering], refusal.Message);
        Assert.IsType<SshAgentTimeoutException>(refusal.InnerException);
    }

    [Fact]
    public async Task ToolGateway_SaysThatTheAgentSigningWasDeclined()
    {
        Pin(_server.Port, _server.Fingerprint);
        LocalizationManager localizer = await EnglishAsync();
        SshAgentSigningDeclinedException declined = new(Loopback, _server.Port, "SHA256:declined");

        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ToolGatewayConnector.ConnectCoreAsync(
                [Hop(Loopback, _server.Port)], _trust, localizer, keepAliveSeconds: 30, CancellationToken.None,
                connectClient: (_, _) => throw declined,
                hostKeyStore: _store));

        Assert.Equal(localizer["ErrorSshAgentSigningDeclined"], refusal.Message);
        Assert.Same(declined, refusal.InnerException);
    }

    private async Task<string> DiagnoseAsync(int? port = null)
    {
        SshGatewayDto gateway = new()
        {
            Id = "certified",
            Name = "certified",
            Host = Loopback,
            Port = port ?? _server.Port,
            User = "audit",
            KeyPath = _keyPath,
        };
        GatewayDialogViewModel viewModel = GatewayDialogViewModel.FromDto(gateway);
        // Without the catalogue the report holds the line template only, never the outcome.
        viewModel.Localizer = await EnglishAsync();
        GatewayDiagnosticService.Configure(viewModel, new AppSettings { SshGateways = [gateway] }, _trust);
        await viewModel.TestGatewayRouteCommand.ExecuteAsync(null);
        return viewModel.DiagnosticReport;
    }

    private static async Task<LocalizationManager> EnglishAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

    private static async Task AssertNoHostKeyRefusalAsync(string report)
    {
        LocalizationManager localizer = await EnglishAsync();
        Assert.NotEmpty(report);
        foreach (string key in new[]
        {
            "ErrorSshHostCertificateInvalid",
            "GatewayDiagnosticTrustRequired",
            "GatewayDiagnosticTrustChanged",
            "GatewayDiagnosticTrustRevoked",
        })
        {
            Assert.DoesNotContain(localizer[key], report, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Diagnostic_AppliesTheCertificateRulesToAPinnedHop()
    {
        TrustAuthority();
        PinAnotherKey();

        await AssertNoHostKeyRefusalAsync(await DiagnoseAsync());
        Assert.True(await _server.ReceivedNewKeysAsync());
    }

    [Fact]
    public async Task Diagnostic_ReachesAGatewayTrustedThroughTheAuthorityAlone()
    {
        TrustAuthority();

        await AssertNoHostKeyRefusalAsync(await DiagnoseAsync());
        Assert.True(await _server.ReceivedNewKeysAsync());
    }

    [Fact]
    public async Task Diagnostic_WithoutAPin_StillReportsMissingTrustForAPlainKey()
    {
        using FakeSshHostKeyServer plain = new();
        TrustAuthority();

        LocalizationManager localizer = await EnglishAsync();
        Assert.Contains(
            localizer["GatewayDiagnosticTrustRequired"],
            await DiagnoseAsync(plain.Port),
            StringComparison.Ordinal);
    }
}
