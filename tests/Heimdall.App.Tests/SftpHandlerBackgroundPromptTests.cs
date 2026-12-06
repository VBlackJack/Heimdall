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
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// The SFTP handler of a connection the application made on its own (an automatic reconnect, or
/// the companion pane of one) asks nothing: no dialog, the host key verifier refuses and notes why.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class SftpHandlerBackgroundPromptTests : IDisposable
{
    private readonly CredentialProtectorStateScope _protectorState = new();

    public void Dispose() => _protectorState.Dispose();

    // Mutants: the handler ignores the mark (the responder opens the dialog, the verifier is the
    // interactive one); the refuser is installed with the setting off (callback not null).
    [Fact]
    public async Task ABackgroundConnect_AsksNothing()
    {
        BackgroundPromptRecorder recorder = new();
        Capture capture = new();
        SftpHandler handler = CreateHandler(capture);
        ServerProfileDto server = CreateServer();
        BackgroundConnectGate.Set(server, recorder);

        ConnectionResult result = await handler.ConnectAsync(
            server,
            new AppSettings { SshConfirmAgentSigning = true },
            CancellationToken.None);

        Assert.False(result.Success);
        SshConnectionParams dialled = Assert.IsType<SshConnectionParams>(capture.Params);
        Assert.Null(capture.Answer);
        Assert.True(capture.Answered);
        Assert.True(recorder.SignInNeeded);
        Assert.Equal(0, capture.Dialog.Calls);

        Func<ISshAgentKey, bool> confirm = Assert.IsType<Func<ISshAgentKey, bool>>(dialled.ConfirmAgentSign);
        Assert.False(confirm(new FakeAgentKey()));
        Assert.True(recorder.AgentConfirmNeeded);

        IHostKeyVerifier verifier = Assert.IsAssignableFrom<IHostKeyVerifier>(capture.Verifier);
        Assert.NotSame(Capture.InteractiveVerifier, verifier);
        Assert.Equal(
            HostKeyDecision.Reject,
            await verifier.VerifyAsync("host.example.test", 22, "ssh-ed25519", "SHA256:presented", null));
        Assert.True(recorder.HostKeyUnknown);

        BackgroundPromptRecorder settingOffRecorder = new();
        Capture settingOff = new();
        ServerProfileDto other = CreateServer();
        BackgroundConnectGate.Set(other, settingOffRecorder);
        await CreateHandler(settingOff).ConnectAsync(
            other,
            new AppSettings { SshConfirmAgentSigning = false },
            CancellationToken.None);
        Assert.Null(settingOff.Params?.ConfirmAgentSign);
    }

    // The same handler for a connection the user asked for keeps the dialog and the interactive
    // verifier. Mutant: every connection is treated as a background one (calls 0).
    [Fact]
    public async Task AConnectTheUserAskedFor_KeepsTheDialogAndTheInteractiveVerifier()
    {
        Capture capture = new();
        SftpHandler handler = CreateHandler(capture);

        await handler.ConnectAsync(CreateServer(), new AppSettings(), CancellationToken.None);

        SshConnectionParams dialled = Assert.IsType<SshConnectionParams>(capture.Params);
        Assert.NotNull(dialled.KeyboardInteractiveResponder);
        Assert.Equal("typed", capture.Answer);
        Assert.Equal(1, capture.Dialog.Calls);
        Assert.Same(Capture.InteractiveVerifier, capture.Verifier);
    }

    private static SftpHandler CreateHandler(Capture capture) =>
        new(
            new PlainTunnelService(),
            new ConnectionStateMachine(),
            new LocalizationManager(),
            new HostKeyStore(),
            Capture.InteractiveVerifier,
            (IDialogService)capture.Dialog,
            (browser, sshParams, store, verifier, token) =>
            {
                capture.Params = sshParams;
                capture.Verifier = verifier;

                // Asked while the connect is live: the dialog's own token dies with it.
                capture.Answer = sshParams.KeyboardInteractiveResponder?.Invoke("Verification code: ");
                capture.Answered = sshParams.KeyboardInteractiveResponder is not null;
                throw new SshConnectionException("refused");
            });

    private static ServerProfileDto CreateServer() => new()
    {
        Id = Guid.NewGuid().ToString(),
        DisplayName = "sftp",
        ConnectionType = "SFTP",
        RemoteServer = "127.0.0.1",
        SshPort = 22,
        SshUsername = "operator",
        UseDirectConnection = true,
    };

    private sealed class Capture
    {
        internal static readonly IHostKeyVerifier InteractiveVerifier = new InteractiveStandIn();

        public SshHandlerInteractivePromptTests.RecordingDialog Dialog { get; } =
            SshHandlerInteractivePromptTests.RecordingDialog.Create("typed");

        public SshConnectionParams? Params { get; set; }

        public IHostKeyVerifier? Verifier { get; set; }

        public string? Answer { get; set; }

        public bool Answered { get; set; }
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

    private sealed class FakeAgentKey : ISshAgentKey
    {
        public string Comment => "test-key";

        public string KeyType => "ssh-ed25519";

        public byte[] PublicKeyBlob { get; } = [1, 2, 3, 4];

        public byte[] Sign(byte[] data, SshAgentSignFlags flags) => [];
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
