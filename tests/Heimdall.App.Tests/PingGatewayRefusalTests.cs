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
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A gateway refusal that a new attempt cannot change stops the ping reconnect, through parent
/// gateways too, and keeps the sentence in the user's language.
/// </summary>
public sealed class PingGatewayRefusalTests
{
    private const string Loopback = "127.0.0.1";
    private const string OtherKey = "SHA256:another-key";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedGatewayKey_StopsTheReconnect_AndSaysWhy(bool throughParent)
    {
        using FakeSshHostKeyServer server = new();
        HostKeyStore store = new();
        Pin(store, server.Port, OtherKey);
        LocalizationManager localizer = await LocalizerAsync("fr");

        Exception refusal = await ConnectAsync(store, localizer, server.Port, throughParent);

        Assert.True(PingService.NeedsUser(refusal, new BackgroundPromptRecorder()));
        string shown = PingService.DescribeReconnectFailure(refusal, new BackgroundPromptRecorder());
        Assert.Equal(SshFailureMessageBuilder.HostKeyMismatch(localizer, OtherKey, server.Fingerprint), shown);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RevokedGatewayKey_StopsTheReconnect(bool throughParent, bool pinnedKeyRevoked)
    {
        using FakeSshHostKeyServer server = new();
        HostKeyStore store = new();
        Pin(store, server.Port, pinnedKeyRevoked ? server.Fingerprint : OtherKey);
        store.AddRevokedKey("*", server.Fingerprint);
        LocalizationManager localizer = await LocalizerAsync("fr");

        Exception refusal = await ConnectAsync(store, localizer, server.Port, throughParent);

        Assert.True(PingService.NeedsUser(refusal, new BackgroundPromptRecorder()));
        Assert.Equal(
            localizer["ErrorSshHostKeyRevoked"],
            PingService.DescribeReconnectFailure(refusal, new BackgroundPromptRecorder()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GatewayNoLongerTrusted_StopsTheReconnect(bool throughParent)
    {
        using FakeSshHostKeyServer server = new();
        LocalizationManager localizer = await LocalizerAsync("en");

        Exception refusal = await ConnectAsync(new HostKeyStore(), localizer, server.Port, throughParent);

        Assert.True(PingService.NeedsUser(refusal, new BackgroundPromptRecorder()));
    }

    [Theory]
    [InlineData(SshFailureCode.AuthRejected, true)]
    [InlineData(SshFailureCode.PasswordRejected, true)]
    [InlineData(SshFailureCode.TooManyAuthFailures, true)]
    [InlineData(SshFailureCode.HostKeyMismatch, true)]
    [InlineData(SshFailureCode.NetworkRefused, false)]
    [InlineData(SshFailureCode.NetworkTimedOut, false)]
    public async Task ParentFailure_IsRetriedOnlyWhenTheNetworkFailed(SshFailureCode code, bool needsUser)
    {
        LocalizationManager localizer = await LocalizerAsync("en");

        Exception failure = ToolGatewayConnector.ParentFailure(
            new TunnelResult(false, null, "worded", code), localizer);

        Assert.Equal("worded", failure.Message);
        Assert.Equal(needsUser, PingService.NeedsUser(failure, new BackgroundPromptRecorder()));
    }

    [Fact]
    public void ReconnectTimeLimit_IsRetried()
        => Assert.False(PingService.NeedsUser(new OperationCanceledException(), new BackgroundPromptRecorder()));

    [Fact]
    public void WordedFailure_IsNotReplacedByTheEnglishCause()
    {
        var failure = new InvalidOperationException("Cle modifiee", new IOException("SSH host key mismatch"));

        Assert.Equal(
            "Cle modifiee",
            PingService.DescribeReconnectFailure(failure, new BackgroundPromptRecorder()));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task LockedVault_IsSaidInTheUsersLanguage_OnReconnectAndOnStart(string locale)
    {
        LocalizationManager localizer = await LocalizerAsync(locale);
        string key = PingService.DescribeReconnectFailure(new VaultLockedException(), new BackgroundPromptRecorder());

        var reconnect = new PingToolViewModel(new ScriptedPingService(key, null));
        reconnect.Initialize(localizer);
        await reconnect.StartAsync(new PingInputs("example.com", 1000, 1), 10);

        var start = new PingToolViewModel(new ScriptedPingService(key, new VaultLockedException()));
        start.Initialize(localizer);
        await start.StartAsync(new PingInputs("example.com", 1000, 1), 10);

        Assert.Equal("ToolPingGatewayVaultLocked", key);
        Assert.NotEqual(key, localizer[key]);
        Assert.Equal(localizer[key], reconnect.LatestResult!.StatusDetail);
        Assert.Contains(localizer[key], start.ErrorText, StringComparison.Ordinal);
        Assert.DoesNotContain(VaultLockedException.GenericMessage, start.ErrorText, StringComparison.Ordinal);
    }

    private static void Pin(HostKeyStore store, int port, string fingerprint)
        => new HostKeyTrustService(store).Trust(
            Loopback, port, fingerprint, "ecdsa-sha2-nistp256", HostKeySource.UserConfirmed);

    private static async Task<Exception> ConnectAsync(
        HostKeyStore store, LocalizationManager localizer, int port, bool throughParent)
    {
        HostKeyTrustService trust = new(store);
        SshConnectionParams gateway = new() { Host = Loopback, Port = port, Username = "audit", Password = "synthetic" };
        SshConnectionParams[] chain = [gateway];
        if (throughParent)
        {
            const string target = "target.invalid";
            trust.TrustForSession(target, 22, "synthetic", "ssh-ed25519");
            chain = [gateway, new() { Host = target, Port = 22, Username = "audit", Password = "synthetic" }];
        }

        Exception? refusal = await Record.ExceptionAsync(async () =>
        {
            using Renci.SshNet.SshClient client = await ToolGatewayConnector.ConnectCoreAsync(
                chain, trust, localizer, keepAliveSeconds: 30, CancellationToken.None, hostKeyStore: store);
        });
        return Assert.IsType<InvalidOperationException>(refusal);
    }

    private static async Task<LocalizationManager> LocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }

    private sealed class ScriptedPingService(string detail, Exception? startFailure) : IPingService
    {
        public void SetGateway(SshGatewayDto? gateway)
        {
        }

        public Task StartSessionAsync(CancellationToken ct)
            => startFailure is null ? Task.CompletedTask : Task.FromException(startFailure);

        public Task<PingProbeResult> PingAsync(string host, int seq, int timeoutMs, CancellationToken ct)
            => Task.FromResult(new PingProbeResult(seq, "10:00:00", -1, PingStatus.Error, 0, detail, host));

        public void EndSession()
        {
        }

        public void Dispose()
        {
        }
    }
}
