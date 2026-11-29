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
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Plink;
using Heimdall.TestSupport;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// What the gateway tunnel of a session does with its questions when the session is an automatic
/// reconnect: no dialog at any hop, and the host key verifier refuses and notes why.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class TunnelServiceBackgroundPromptTests : IDisposable
{
    private const string GatewayId = "gateway-bg";

    private readonly CredentialProtectorStateScope _protectorState = new();

    public void Dispose()
    {
        _protectorState.Dispose();
    }

    // A tunnel dialled for an automatic reconnect answers no sign-in question, opens no dialog and
    // refuses the agent signature; the host key verifier it hands the dial refuses and says
    // whether the key was unknown or changed. Mutant: the tunnel service ignores the mark (the
    // hop keeps the dialog responder, the interactive verifier).
    [Fact]
    public async Task ABackgroundDial_AsksNothingAtTheGatewayHop()
    {
        BackgroundPromptRecorder recorder = new();
        Rig rig = new();

        await rig.DialAsync(recorder, new AppSettings { SshConfirmAgentSigning = true });

        SshConnectionParams hop = Assert.IsType<SshConnectionParams>(rig.Hop);
        Func<string, string?> responder = Assert.IsType<Func<string, string?>>(hop.KeyboardInteractiveResponder);
        Assert.Null(responder("Verification code: "));
        Assert.True(recorder.SignInNeeded);
        Assert.Equal(0, rig.Dialog.Calls);

        Func<ISshAgentKey, bool> confirm = Assert.IsType<Func<ISshAgentKey, bool>>(hop.ConfirmAgentSign);
        Assert.False(confirm(new FakeAgentKey()));
        Assert.True(recorder.AgentConfirmNeeded);

        IHostKeyVerifier verifier = Assert.IsAssignableFrom<IHostKeyVerifier>(rig.DialledVerifier);
        Assert.NotSame(Rig.InteractiveVerifier, verifier);
        Assert.Equal(
            HostKeyDecision.Reject,
            await verifier.VerifyAsync("gw.example.test", 22, "ssh-ed25519", "SHA256:presented", "SHA256:stored"));
        Assert.True(recorder.HostKeyChanged);
        Assert.False(recorder.HostKeyUnknown);
    }

    // The agent confirmation is refused only with the setting on. Mutant: the refuser is
    // installed with the setting off (the callback is not null).
    [Fact]
    public async Task ABackgroundDial_WithTheConfirmationSettingOff_HasNoAgentCallback()
    {
        BackgroundPromptRecorder recorder = new();
        Rig rig = new();

        await rig.DialAsync(recorder, new AppSettings { SshConfirmAgentSigning = false });

        Assert.Null(rig.Hop?.ConfirmAgentSign);
        Assert.False(recorder.AgentConfirmNeeded);
    }

    // The same hop of a connection the user asked for keeps the dialog and the interactive
    // verifier. Mutant: every dial is treated as a background one (the dialog is never shown).
    [Fact]
    public async Task ADialTheUserAskedFor_KeepsTheDialogAndTheInteractiveVerifier()
    {
        Rig rig = new();

        await rig.DialAsync(recorder: null, new AppSettings());

        SshConnectionParams hop = Assert.IsType<SshConnectionParams>(rig.Hop);
        Func<string, string?> responder = Assert.IsType<Func<string, string?>>(hop.KeyboardInteractiveResponder);
        Assert.Equal("typed", responder("Verification code: "));
        Assert.Equal(1, rig.Dialog.Calls);
        Assert.Same(Rig.InteractiveVerifier, rig.DialledVerifier);
    }

    private sealed class Rig
    {
        internal static readonly IHostKeyVerifier InteractiveVerifier = new InteractiveStandIn();

        private readonly string _gatewayKeyPath;

        public Rig()
        {
            _gatewayKeyPath = Path.GetTempFileName();
            File.WriteAllText(_gatewayKeyPath, "not parsed: the SSH client factory is replaced in these tests");
            Dialog = SshHandlerInteractivePromptTests.RecordingDialog.Create("typed");
        }

        public SshHandlerInteractivePromptTests.RecordingDialog Dialog { get; }

        public SshConnectionParams? Hop { get; private set; }

        public IHostKeyVerifier? DialledVerifier { get; private set; }

        public async Task DialAsync(BackgroundPromptRecorder? recorder, AppSettings baseSettings)
        {
            TunnelManager manager = new(
                (connectionParams, _, _, _, verifier, _) =>
                {
                    DialledVerifier = verifier;
                    return Task.FromResult(new PinnedFingerprintVerifier("gw.example.test", 22, "SHA256:pinned"));
                },
                connectionParams =>
                {
                    Hop = connectionParams;
                    return new SshClient(new ConnectionInfo(
                        connectionParams.Host,
                        connectionParams.Port,
                        connectionParams.Username,
                        new NoneAuthenticationMethod(connectionParams.Username)));
                },
                (_, _, _, _, _, _) => throw new SshConnectionException("refused"));

            LocalizationManager localizer = new();
            TunnelService service = new(
                manager,
                new HostKeyStore(),
                new HostKeyTrustService(new HostKeyStore()),
                new ConnectionStateMachine(),
                localizer,
                InteractiveVerifier,
                new NullProbe(),
                dialogService: (IDialogService)Dialog);

            ServerProfileDto server = new()
            {
                Id = Guid.NewGuid().ToString(),
                RemoteServer = "target.example.test",
                RemotePort = 3389,
                ConnectionType = "RDP",
                SshGatewayId = GatewayId,
                UseDirectConnection = false,
            };
            if (recorder is not null)
            {
                BackgroundConnectGate.Set(server, recorder);
            }

            baseSettings.SshGateways =
            [
                new SshGatewayDto
                {
                    Id = GatewayId,
                    Name = "bastion",
                    Host = "gw.example.test",
                    Port = 22,
                    User = "ssh-user",
                    KeyPath = _gatewayKeyPath,
                },
            ];

            await service.SetupTunnelIfNeededAsync(server, 3389, baseSettings, CancellationToken.None);
            TemporaryFileCleanup.Delete(_gatewayKeyPath);
        }
    }

    private sealed class InteractiveStandIn : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default) => Task.FromResult(HostKeyDecision.Reject);
    }

    private sealed class NullProbe : IPlinkHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string plinkPath,
            string host,
            int port,
            string? username,
            int timeoutMs,
            CancellationToken ct) => Task.FromResult<PlinkHostKeyPresentation?>(null);
    }

    private sealed class FakeAgentKey : ISshAgentKey
    {
        public string Comment => "test-key";

        public string KeyType => "ssh-ed25519";

        public byte[] PublicKeyBlob { get; } = [1, 2, 3, 4];

        public byte[] Sign(byte[] data, SshAgentSignFlags flags) => [];
    }
}
