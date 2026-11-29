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
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.Import;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Plink;
using Heimdall.TestSupport;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// What the SSH handler does with the questions of a connection the application made on its own
/// (an automatic reconnect): it opens no dialog, notes what it was asked, and the same questions
/// of a connection the user asked for still reach the dialogs.
/// </summary>
/// <remarks>
/// The dial is replaced by one that drives the production prompt answering with the parameters the
/// handler built, so the responder, the agent callback and the verifier that run are the ones
/// the handler installed. Only the network is absent.
/// </remarks>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class SshHandlerBackgroundPromptTests : IDisposable
{
    private const string VerificationCodePrompt = "Verification code: ";

    private readonly CredentialProtectorStateScope _protectorState = new();

    public void Dispose() => _protectorState.Dispose();

    // A verification-code question of an automatic attempt is refused without a dialog, and the
    // attempt ends as a cancelled one that is not retried through Plink. Mutants: the dialog
    // responder is kept (dialog calls 1); the handler ignores the mark (dialog calls 1); a
    // needed prompt leads to a Plink retry (plink starts 1, retry status shown).
    [Fact]
    public async Task AVerificationCodeQuestion_InTheBackground_OpensNoDialogAndIsNotRetriedThroughPlink()
    {
        BackgroundPromptRecorder recorder = new();
        using Harness harness = new(recorder, dialogAnswer: "123456");

        ConnectionResult result = await harness.ConnectAsync(new AppSettings());

        Assert.False(result.Success);
        Assert.Equal(0, harness.Dialog.Calls);
        Assert.True(recorder.SignInNeeded);
        Assert.Equal(0, harness.PlinkStarts);
        Assert.DoesNotContain(SshLocalizationKeys.StatusSshRetryingViaPlink, harness.Statuses);
    }

    // The same question of a connection the user asked for reaches the dialog, so the fix cannot
    // silence the manual path. Mutant: the handler treats every connection as a background one
    // (dialog calls 0).
    [Fact]
    public async Task TheSameQuestion_WithoutTheMark_StillOpensTheDialog()
    {
        using Harness harness = new(recorder: null, dialogAnswer: "123456");

        await harness.ConnectAsync(new AppSettings());

        Assert.Equal(1, harness.Dialog.Calls);
    }

    // The stored password is still answered to a plain password prompt in the background: it is
    // no question to the user. Mutant: the background connection drops the stored password
    // (the answer is empty and the responder records a sign-in need).
    [Fact]
    public async Task TheStoredPassword_IsStillAnsweredSilentlyInTheBackground()
    {
        BackgroundPromptRecorder recorder = new();
        using Harness harness = new(recorder, dialogAnswer: "unused", prompt: "Password: ", retryableFailure: false);
        harness.Server.SshPasswordEncrypted = CredentialProtector.Protect("stored-password");

        await harness.ConnectAsync(new AppSettings());

        Assert.Equal("stored-password", harness.AnsweredPassword);
        Assert.Equal(0, harness.Dialog.Calls);
        Assert.False(recorder.SignInNeeded);
    }

    // With the confirmation setting on, the background signature is refused and noted; with it
    // off there is nothing to confirm, as for any other dial. Mutant: the refuser is installed
    // with the setting off (the callback is not null).
    [Fact]
    public async Task AgentConfirmation_IsRefusedInTheBackgroundOnlyWhenTheSettingIsOn()
    {
        BackgroundPromptRecorder recorder = new();
        using Harness harness = new(recorder, dialogAnswer: "unused");

        await harness.ConnectAsync(new AppSettings { SshConfirmAgentSigning = true });

        Func<ISshAgentKey, bool> confirm = Assert.IsType<Func<ISshAgentKey, bool>>(
            harness.DialledParams?.ConfirmAgentSign);
        Assert.False(confirm(new FakeAgentKey()));
        Assert.True(recorder.AgentConfirmNeeded);

        BackgroundPromptRecorder settingOffRecorder = new();
        using Harness settingOff = new(settingOffRecorder, dialogAnswer: "unused");

        await settingOff.ConnectAsync(new AppSettings { SshConfirmAgentSigning = false });

        Assert.Null(settingOff.DialledParams?.ConfirmAgentSign);
        Assert.False(settingOffRecorder.AgentConfirmNeeded);
    }

    // The host key verifier of a background attempt refuses, and says whether the key was unknown
    // or changed; the verifier of a connection the user asked for is the handler's own. Mutant:
    // the handler hands the interactive verifier to a background attempt (not refused).
    [Fact]
    public async Task TheHostKeyVerifier_OfABackgroundAttempt_RefusesAndSaysWhy()
    {
        BackgroundPromptRecorder unknownRecorder = new();
        using Harness unknown = new(unknownRecorder, dialogAnswer: "unused");
        await unknown.ConnectAsync(new AppSettings());

        HostKeyDecision unknownDecision = await Assert.IsAssignableFrom<IHostKeyVerifier>(unknown.DialledVerifier)
            .VerifyAsync("host.example.test", 22, "ssh-ed25519", "SHA256:presented", null);

        Assert.Equal(HostKeyDecision.Reject, unknownDecision);
        Assert.True(unknownRecorder.HostKeyUnknown);
        Assert.False(unknownRecorder.HostKeyChanged);

        BackgroundPromptRecorder changedRecorder = new();
        using Harness changed = new(changedRecorder, dialogAnswer: "unused");
        await changed.ConnectAsync(new AppSettings());

        HostKeyDecision changedDecision = await Assert.IsAssignableFrom<IHostKeyVerifier>(changed.DialledVerifier)
            .VerifyAsync("host.example.test", 22, "ssh-ed25519", "SHA256:presented", "SHA256:stored");

        Assert.Equal(HostKeyDecision.Reject, changedDecision);
        Assert.True(changedRecorder.HostKeyChanged);
        Assert.False(changedRecorder.HostKeyUnknown);

        using Harness manual = new(recorder: null, dialogAnswer: "unused");
        await manual.ConnectAsync(new AppSettings());
        Assert.Same(Harness.InteractiveVerifier, manual.DialledVerifier);
    }

    // Heimdall's own Plink password dialog is a dialog: a background attempt records the sign-in
    // need and ends as a cancelled one, without showing it. Mutant: the dialog is shown in the
    // background (dialog calls 1).
    [Fact]
    public async Task ThePlinkPasswordDialog_IsNotShownInTheBackground()
    {
        string plinkPath = Path.GetTempFileName();
        try
        {
            BackgroundPromptRecorder recorder = new();
            RecordingDialogFor dialog = new();
            HostKeyStore store = new();
            store.Trust("server01.contoso.local", DefaultPorts.Ssh, "SHA256:stored-test-fingerprint");
            using SshHandler handler = CreateHandler(dialog.Service, new HostKeyTrustService(store));
            ServerProfileDto server = CreatePlinkServer();
            BackgroundConnectGate.Set(server, recorder);

            ConnectionResult result = await handler.ConnectSshViaPlinkAsync(
                server,
                new AppSettings { PlinkPath = plinkPath },
                "127.0.0.1",
                49170,
                usesTunnel: true,
                originalFailure: null,
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(0, dialog.Dialog.Calls);
            Assert.True(recorder.SignInNeeded);
            Assert.Equal((int)SshFailureCode.Cancelled, result.Failure?.Code);
        }
        finally
        {
            TemporaryFileCleanup.Delete(plinkPath);
        }
    }

    private static SshHandler CreateHandler(IDialogService dialog, IHostKeyTrustService trust)
    {
        LocalizationManager localizer = new();
        return new SshHandler(
            new PlainTunnelService(),
            new ConnectionStateMachine(),
            localizer,
            new HostKeyStore(),
            trust,
            RejectingHostKeyVerifier.Instance,
            new X11ServerManager(new InMemoryConfigManager(), localizer),
            dialog,
            plinkHostKeyProbe: new NullProbe(),
            plinkPasswordFileJanitor: new PlinkPasswordFileJanitor(enumerateFiles: _ => Array.Empty<string>()),
            agentRegistryFactory: _ => new SshAgentRegistry([]),
            startPipeModeSession: (_, _, _, _, _, _) =>
                throw new InvalidOperationException("The Plink launch must not be reached."),
            puttySessionRegistry: new InMemoryPuttySessionRegistry());
    }

    private static ServerProfileDto CreatePlinkServer() => new()
    {
        Id = "ssh-bg-plink",
        DisplayName = "Background Plink",
        ConnectionType = "SSH",
        RemoteServer = "server01.contoso.local",
        SshPort = DefaultPorts.Ssh,
        SshMode = "Embedded",
        SshUsername = "operator",
        SshPasswordEncrypted = null,
        SshKeyPath = null,
        UseDirectConnection = true,
    };

    private sealed class RecordingDialogFor
    {
        public RecordingDialogFor()
        {
            Dialog = SshHandlerInteractivePromptTests.RecordingDialog.Create("typed-password");
            Service = (IDialogService)Dialog;
        }

        public SshHandlerInteractivePromptTests.RecordingDialog Dialog { get; }

        public IDialogService Service { get; }
    }

    private sealed class Harness : IDisposable
    {
        internal static readonly IHostKeyVerifier InteractiveVerifier = new InteractiveStandIn();

        private readonly SshHandler _handler;
        private readonly BackgroundPromptRecorder? _recorder;
        private int _plinkStarts;

        public Harness(
            BackgroundPromptRecorder? recorder,
            string? dialogAnswer,
            string prompt = VerificationCodePrompt,
            bool retryableFailure = true)
        {
            _recorder = recorder;
            Dialog = SshHandlerInteractivePromptTests.RecordingDialog.Create(dialogAnswer);
            LocalizationManager localizer = new();
            _handler = new SshHandler(
                new PlainTunnelService(),
                new ConnectionStateMachine(),
                localizer,
                new HostKeyStore(),
                hostKeyTrustService: null!,
                InteractiveVerifier,
                x11ServerManager: null!,
                dialogService: (IDialogService)Dialog,
                plinkHostKeyProbe: null,
                agentRegistryFactory: _ => new SshAgentRegistry([]),
                connectShellSession: (_, connectionParams, _, verifier, _, _, _) =>
                {
                    DialledParams = connectionParams;
                    DialledVerifier = verifier;
                    AuthenticationPrompt authPrompt = new(0, false, prompt);
                    SshConnectionFactory.AnswerKeyboardInteractivePrompts(
                        [authPrompt],
                        connectionParams.Password ?? string.Empty,
                        connectionParams.KeyboardInteractive,
                        connectionParams.KeyboardInteractiveResponder);
                    AnsweredPassword = authPrompt.Response;
                    throw retryableFailure
                        ? new SshAuthenticationException("Permission denied (keyboard-interactive).")
                        : new SshConnectionException("Connection refused.");
                },
                startPipeModeSession: (_, _, _, _, _, _) =>
                {
                    Interlocked.Increment(ref _plinkStarts);
                    throw new InvalidOperationException("The Plink launch must not be reached.");
                },
                puttySessionRegistry: new InMemoryPuttySessionRegistry());
            _handler.SetStatusText = text => Statuses.Add(text);
            Server = new ServerProfileDto
            {
                Id = Guid.NewGuid().ToString(),
                DisplayName = "shell",
                RemoteServer = "host.example.test",
                SshPort = 22,
                ConnectionType = "SSH",
                SshMode = "Embedded",
                SshUsername = "ssh-user",
                UseDirectConnection = true,
            };
        }

        public SshHandlerInteractivePromptTests.RecordingDialog Dialog { get; }

        public ServerProfileDto Server { get; }

        public SshConnectionParams? DialledParams { get; private set; }

        public IHostKeyVerifier? DialledVerifier { get; private set; }

        public string? AnsweredPassword { get; private set; }

        public int PlinkStarts => Volatile.Read(ref _plinkStarts);

        public List<string> Statuses { get; } = [];

        public Task<ConnectionResult> ConnectAsync(AppSettings settings)
        {
            if (_recorder is not null)
            {
                BackgroundConnectGate.Set(Server, _recorder);
            }

            return _handler.ConnectAsync(Server, settings, CancellationToken.None);
        }

        public void Dispose() => _handler.Dispose();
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
