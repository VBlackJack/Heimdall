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
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.Import;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Plink;
using Heimdall.TestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// The host key decisions that go through the Plink probe (Plink fallback, external PuTTY and the
/// Plink gateway tunnel): an automatic attempt hands them a verifier that refuses and says whether
/// the key was unknown or changed; a connection the user asked for hands them the interactive one.
/// </summary>
/// <remarks>
/// The native OpenSSH resolver is not covered here: it is reached only after the static
/// <c>OpenSshClientLocator.ResolveAttested</c> has found and attested a real ssh.exe, which has no
/// seam, so a deterministic test would need new production code.
/// The swap that picks the verifier inside the gateway tunnel's Plink fallback
/// (<c>EstablishTunnelAsync</c>) is reached only after a real gateway authentication refusal with a
/// Pageant-compatible agent present; the half tested here is that the fallback uses the verifier
/// it is handed.
/// </remarks>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class HostKeyVerifierSwapBackgroundTests : IDisposable
{
    private const string Presented = "SHA256:presented-key";
    private const string Stored = "SHA256:stored-key";

    private readonly CredentialProtectorStateScope _protectorState = new();
    private readonly List<string> _tempFiles = [];

    public void Dispose()
    {
        _protectorState.Dispose();
        foreach (string file in _tempFiles)
        {
            TemporaryFileCleanup.Delete(file);
        }
    }

    // Mutant (SshHandler Plink fallback): the verifier is the handler's interactive one whatever
    // the mark says.
    [Theory]
    [InlineData(false, "unknown")]
    [InlineData(true, "changed")]
    public async Task PlinkFallback_ABackgroundAttempt_RefusesAndSaysWhy(bool stored, string expected)
    {
        BackgroundPromptRecorder recorder = new();
        CountingVerifier interactive = new();
        using SshHandler handler = CreateHandler(interactive, stored);
        ServerProfileDto server = CreateServer();
        BackgroundConnectGate.Set(server, recorder);

        ConnectionResult result = await handler.ConnectSshViaPlinkAsync(
            server,
            new AppSettings { PlinkPath = TempFile() },
            "127.0.0.1",
            49171,
            usesTunnel: true,
            originalFailure: null,
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(0, interactive.Calls);
        Assert.Equal(expected == "unknown", recorder.HostKeyUnknown);
        Assert.Equal(expected == "changed", recorder.HostKeyChanged);
    }

    [Fact]
    public async Task PlinkFallback_AConnectionTheUserAskedFor_UsesTheInteractiveVerifier()
    {
        CountingVerifier interactive = new();
        using SshHandler handler = CreateHandler(interactive, storedKey: false);

        await handler.ConnectSshViaPlinkAsync(
            CreateServer(),
            new AppSettings { PlinkPath = TempFile() },
            "127.0.0.1",
            49172,
            usesTunnel: true,
            originalFailure: null,
            CancellationToken.None);

        Assert.Equal(1, interactive.Calls);
    }

    // Mutant (SshHandler external PuTTY): the verifier is the handler's interactive one whatever
    // the mark says.
    [Fact]
    public async Task ExternalPutty_ABackgroundAttempt_RefusesAndSaysWhy()
    {
        BackgroundPromptRecorder recorder = new();
        CountingVerifier interactive = new();
        using SshHandler handler = CreateHandler(interactive, storedKey: true);
        ServerProfileDto server = CreateServer();
        server.SshMode = "External";
        BackgroundConnectGate.Set(server, recorder);

        ConnectionResult result = await handler.ConnectAsync(
            server,
            new AppSettings { PuttyPath = TempFile(), PlinkPath = TempFile() },
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(0, interactive.Calls);
        Assert.True(recorder.HostKeyChanged);
    }

    [Fact]
    public async Task ExternalPutty_AConnectionTheUserAskedFor_UsesTheInteractiveVerifier()
    {
        CountingVerifier interactive = new();
        using SshHandler handler = CreateHandler(interactive, storedKey: true);
        ServerProfileDto server = CreateServer();
        server.SshMode = "External";

        await handler.ConnectAsync(
            server,
            new AppSettings { PuttyPath = TempFile(), PlinkPath = TempFile() },
            CancellationToken.None);

        Assert.Equal(1, interactive.Calls);
    }

    // Mutant (TunnelService Plink fallback): the fallback ignores the verifier it is handed.
    [Fact]
    public async Task TunnelPlinkFallback_UsesTheVerifierItIsHanded()
    {
        BackgroundPromptRecorder recorder = new();
        CountingVerifier interactive = new();
        TunnelService service = CreateTunnelService(interactive);

        TunnelResult background = await service.EstablishPlinkTunnelAsync(
            "server-1",
            new SshConnectionParams { Host = "gateway.local", Port = 22, Username = "user" },
            "10.0.0.5",
            3389,
            50124,
            new AppSettings { PlinkPath = TempFile(), HostKeyProbeTimeoutMs = 1000 },
            "gw-key",
            CancellationToken.None,
            gatewayRoute: "Paris datacentre",
            hostKeyVerifier: BackgroundPrompts.HostKeyVerifier(recorder));

        Assert.False(background.Success);
        Assert.Equal(0, interactive.Calls);
        Assert.True(recorder.HostKeyUnknown);

        await service.EstablishPlinkTunnelAsync(
            "server-2",
            new SshConnectionParams { Host = "gateway.local", Port = 22, Username = "user" },
            "10.0.0.5",
            3389,
            50125,
            new AppSettings { PlinkPath = TempFile(), HostKeyProbeTimeoutMs = 1000 },
            "gw-key",
            CancellationToken.None,
            gatewayRoute: "Paris datacentre");

        Assert.Equal(1, interactive.Calls);
    }

    private string TempFile()
    {
        string path = Path.GetTempFileName();
        _tempFiles.Add(path);
        return path;
    }

    private static ServerProfileDto CreateServer() => new()
    {
        Id = Guid.NewGuid().ToString(),
        DisplayName = "Host key swap",
        ConnectionType = "SSH",
        RemoteServer = "server01.contoso.local",
        SshPort = DefaultPorts.Ssh,
        SshMode = "Embedded",
        SshUsername = "operator",
        SshPasswordEncrypted = null,
        SshKeyPath = null,
        UseDirectConnection = true,
    };

    private static SshHandler CreateHandler(CountingVerifier interactive, bool storedKey)
    {
        LocalizationManager localizer = new();
        HostKeyStore store = new();
        if (storedKey)
        {
            store.Trust("server01.contoso.local", DefaultPorts.Ssh, Stored);
        }

        return new SshHandler(
            new PlainTunnelService(),
            new ConnectionStateMachine(),
            localizer,
            store,
            new HostKeyTrustService(store),
            interactive,
            new X11ServerManager(new InMemoryConfigManager(), localizer),
            (IDialogService)SshHandlerInteractivePromptTests.RecordingDialog.Create(null),
            plinkHostKeyProbe: new PresentingProbe(),
            plinkPasswordFileJanitor: new PlinkPasswordFileJanitor(enumerateFiles: _ => Array.Empty<string>()),
            agentRegistryFactory: _ => new Heimdall.Ssh.Agents.SshAgentRegistry([]),
            startPipeModeSession: (_, _, _, _, _, _) =>
                throw new InvalidOperationException("The Plink launch must not be reached."),
            puttySessionRegistry: new InMemoryPuttySessionRegistry());
    }

    private static TunnelService CreateTunnelService(CountingVerifier interactive)
    {
        HostKeyStore store = new();
        return new TunnelService(
            new TunnelManager(),
            store,
            new HostKeyTrustService(store),
            new ConnectionStateMachine(),
            new LocalizationManager(),
            interactive,
            new PresentingProbe());
    }

    private sealed class CountingVerifier : IHostKeyVerifier
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(HostKeyDecision.Reject);
        }
    }

    private sealed class PresentingProbe : IPlinkHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string plinkPath,
            string host,
            int port,
            string? username,
            int timeoutMs,
            CancellationToken ct) =>
            Task.FromResult<PlinkHostKeyPresentation?>(new PlinkHostKeyPresentation("ssh-ed25519", Presented));
    }

    private sealed class PlainTunnelService : ITunnelService
    {
        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false) =>
            Task.FromResult(
                new TunnelSetupOutcome(true, false, server.RemoteServer, remotePort, null, null));

        public void UpdateSettings(AppSettings settings)
        {
        }

        public TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }
}
