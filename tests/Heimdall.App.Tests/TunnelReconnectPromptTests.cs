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
using System.Runtime.Versioning;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// A tunnel that reconnects in the background never opens a sign-in or agent-confirmation prompt
/// nobody asked for: it stops as Degraded with the reason, and only the user's own Reconnect click
/// lets those prompts open.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
[SupportedOSPlatform("windows")]
public sealed class TunnelReconnectPromptTests : IDisposable
{
    private const string GatewayId = "5c1f7e0a-91b4-4b0e-8d3c-2a6f1d9e7b11";
    private const string StoredSecret = "stored-secret-for-tests";

    private readonly string _keyFilePath;
    private readonly List<Rig> _rigs = [];
    private readonly CredentialProtectorStateScope _scope = new();

    public TunnelReconnectPromptTests()
    {
        _keyFilePath = Path.Combine(Path.GetTempPath(), $"heimdall-reconnect-prompt-{Guid.NewGuid():N}.pem");
        File.WriteAllText(_keyFilePath, "not parsed: the SSH client factory is replaced in these tests");
    }

    public void Dispose()
    {
        foreach (Rig rig in _rigs)
        {
            rig.Dispose();
        }

        try
        {
            File.Delete(_keyFilePath);
        }
        catch (IOException)
        {
            // A leftover temp file is not worth failing a test over.
        }

        _scope.Dispose();
    }

    // A background attempt that meets a sign-in question opens no dialog, makes one dial, and stops
    // as Degraded with the sign-in sentence. Mutants: the interactive responder handed to the
    // background attempt (dialog calls 1); the retry loop carrying on after a needed prompt, or a
    // responder that records nothing (both die on the status, which becomes the aborted-by-policy
    // sentence instead of the sign-in one).
    [Fact]
    public async Task ABackgroundReconnectThatNeedsASignIn_OpensNoDialogAndStopsDegraded()
    {
        SshHandlerInteractivePromptTests.RecordingDialog dialog = SshHandlerInteractivePromptTests.RecordingDialog.Create("123456");
        Rig rig = await CreateRigAsync(AsService(dialog), DialPrompts.SignIn);

        await LoseTheTunnelAsync(rig, 45401);

        Assert.Equal(0, dialog.Calls);
        Assert.Equal(1, rig.Dials);
        Assert.Equal(rig.Localizer.Format("StatusTunnelReconnectNeedsSignIn", 45401), rig.Host.StatusText);
        Assert.Equal(TunnelLifecycleState.Degraded, rig.ViewModel.GetSupervisedState(45401));
    }

    // The user's Reconnect click is the one moment the dialog may open. Mutant: the click reuses the
    // no-prompt mode (dialog calls 0, the tunnel stays Degraded).
    [Fact]
    public async Task TheReconnectClick_LetsTheSignInDialogOpenAndBringsTheTunnelBack()
    {
        SshHandlerInteractivePromptTests.RecordingDialog dialog = SshHandlerInteractivePromptTests.RecordingDialog.Create("123456");
        Rig rig = await CreateRigAsync(AsService(dialog), DialPrompts.SignIn);
        await LoseTheTunnelAsync(rig, 45402);
        TunnelInfo degraded = Assert.Single(rig.ViewModel.List);

        await rig.ViewModel.ReconnectCommand.ExecuteAsync(degraded);

        Assert.Equal(1, dialog.Calls);
        Assert.Equal(2, rig.Dials);
        Assert.Equal(TunnelLifecycleState.Active, rig.ViewModel.GetSupervisedState(45402));
    }

    // With the confirmation setting on, a background attempt refuses the signature, says why, and
    // stops. Mutants: the confirm callback not swapped (the real helper declines without recording,
    // so the status is the generic abort); a null callback while the setting is on (the dial
    // succeeds and the tunnel is Active).
    [Fact]
    public async Task ABackgroundReconnectThatNeedsAnAgentConfirmation_RefusesAndStopsDegraded()
    {
        Rig rig = await CreateRigAsync(dialog: null, DialPrompts.AgentConfirm, confirmAgentSigning: true);

        await LoseTheTunnelAsync(rig, 45403);

        Assert.Equal(1, rig.Dials);
        Assert.Equal(rig.Localizer.Format("StatusTunnelReconnectNeedsAgentConfirm", 45403), rig.Host.StatusText);
        Assert.Equal(TunnelLifecycleState.Degraded, rig.ViewModel.GetSupervisedState(45403));
    }

    // With the setting off there is nothing to confirm: the background dial carries no callback and
    // the agent signs as before. Mutant: the refuser installed whatever the setting says (the dial
    // is refused and the tunnel stays Degraded).
    [Fact]
    public async Task ABackgroundReconnectWithTheConfirmationSettingOff_HasNoConfirmCallbackAndSucceeds()
    {
        Rig rig = await CreateRigAsync(dialog: null, DialPrompts.AgentConfirm, confirmAgentSigning: false);

        await LoseTheTunnelAsync(rig, 45404, expectedState: TunnelLifecycleState.Active);

        Assert.Null(Assert.Single(rig.Captured).ConfirmAgentSign);
        Assert.Equal(rig.Localizer.Format("StatusTunnelReconnected", 45404), rig.Host.StatusText);
    }

    // The click after an agent-confirmation stop does not reuse the refuser: the confirm callback
    // of the click's dial is the ordinary one, not the one the view model builds for a background
    // attempt. (Without a UI dialog service the real helper declines too, so the outcome cannot tell
    // them apart; the source of the callback can.) Mutant: the click's dial is given the background
    // refuser as ConfirmAgentSign.
    [Fact]
    public async Task TheReconnectClickAfterAnAgentConfirmationStop_DoesNotReuseTheRefuser()
    {
        Rig rig = await CreateRigAsync(dialog: null, DialPrompts.AgentConfirm, confirmAgentSigning: true);
        await LoseTheTunnelAsync(rig, 45405);
        TunnelInfo degraded = Assert.Single(rig.ViewModel.List);

        await rig.ViewModel.ReconnectCommand.ExecuteAsync(degraded);

        Assert.Equal(2, rig.Dials);
        Func<ISshAgentKey, bool> clickConfirm = Assert.IsType<Func<ISshAgentKey, bool>>(rig.Captured[1].ConfirmAgentSign);
        Assert.NotEqual(typeof(TunnelsViewModel), clickConfirm.Method.DeclaringType?.DeclaringType);
        Assert.Equal(TunnelLifecycleState.Degraded, rig.ViewModel.GetSupervisedState(45405));
    }

    // Both refusers now live in BackgroundPrompts, so the test above can no longer tell them
    // apart by their owner. This one names the owners: the background dial's confirm callback is
    // built by BackgroundPrompts (positive control), the click's by the interactive helper.
    // Mutant: the click's dial is given the background refuser.
    [Fact]
    public async Task TheReconnectClick_ConfirmComesFromTheInteractiveHelper_NotTheBackgroundRefuser()
    {
        Rig rig = await CreateRigAsync(dialog: null, DialPrompts.AgentConfirm, confirmAgentSigning: true);
        await LoseTheTunnelAsync(rig, 45480);
        TunnelInfo degraded = Assert.Single(rig.ViewModel.List);

        await rig.ViewModel.ReconnectCommand.ExecuteAsync(degraded);

        Assert.Equal(2, rig.Dials);
        Func<ISshAgentKey, bool> background = Assert.IsType<Func<ISshAgentKey, bool>>(rig.Captured[0].ConfirmAgentSign);
        Func<ISshAgentKey, bool> click = Assert.IsType<Func<ISshAgentKey, bool>>(rig.Captured[1].ConfirmAgentSign);
        Assert.Equal(typeof(BackgroundPrompts), OwnerOf(background));
        Assert.Equal(typeof(SshAgentSignConfirmHelper), OwnerOf(click));
    }

    private static Type? OwnerOf(Delegate callback)
        => callback.Method.DeclaringType?.DeclaringType ?? callback.Method.DeclaringType;

    // The click keeps the interactive host-key rules of a manual open. The background attempt stops
    // on the unknown key without asking; the click asks the interactive verifier once, which
    // accepts. Mutant: the click uses the background verifier (calls 0, the tunnel stays Degraded).
    [Fact]
    public async Task TheReconnectClick_AsksTheInteractiveHostKeyVerifier()
    {
        RecordingVerifier interactive = new(HostKeyDecision.Accept);
        Rig rig = await CreateRigAsync(dialog: null, DialPrompts.None, askAboutHostKey: true, verifier: interactive);
        await LoseTheTunnelAsync(rig, 45406, minimumDials: 0);
        Assert.Equal(0, interactive.Calls);
        TunnelInfo degraded = Assert.Single(rig.ViewModel.List);

        await rig.ViewModel.ReconnectCommand.ExecuteAsync(degraded);

        Assert.Equal(1, interactive.Calls);
        Assert.Equal(TunnelLifecycleState.Active, rig.ViewModel.GetSupervisedState(45406));
    }

    // A gateway that asks for the stored password through keyboard-interactive is still answered
    // silently in the background: the stored answer is spent before the responder is consulted.
    // Mutant: the stored password dropped from the background dial (the prompt reaches the
    // responder, which cancels, and the tunnel stops Degraded).
    [Fact]
    public async Task ABackgroundReconnectStillAnswersAPlainPasswordPromptFromTheStoredPassword()
    {
        Rig rig = await CreateRigAsync(dialog: null, DialPrompts.PasswordPrompt, storedPassword: true);

        await LoseTheTunnelAsync(rig, 45407, expectedState: TunnelLifecycleState.Active);

        Assert.Equal(1, rig.Dials);
    }

    // The user path is untouched: a preset the user starts shows the dialog. Mutant: the manual open
    // given the no-prompt mode (dialog calls 0).
    [Fact]
    public async Task AUserStartedPreset_StillShowsTheSignInDialog()
    {
        SshHandlerInteractivePromptTests.RecordingDialog dialog = SshHandlerInteractivePromptTests.RecordingDialog.Create("123456");
        Rig rig = await CreateRigAsync(AsService(dialog), DialPrompts.SignIn);
        SavedTunnelPresetDto preset = new()
        {
            Name = "db",
            GatewayId = GatewayId,
            Mode = SavedTunnelPresetDto.ModeLocal,
            LocalPort = 45408,
            RemoteHost = "target.example.test",
            RemotePort = 3389
        };

        await rig.ViewModel.StartPresetCommand.ExecuteAsync(preset);

        Assert.Equal(1, dialog.Calls);
    }

    // Reconnect only acts on a Degraded supervised row. Mutant: the guard removed (the Active row
    // is dialled).
    [Fact]
    public async Task TheReconnectCommand_IgnoresAnActiveRowAndAnUnknownRow()
    {
        Rig rig = await CreateRigAsync(dialog: null, DialPrompts.None);
        TunnelInfo active = RegisterSupervisedLocalTunnel(rig, 45409, () => true);
        TunnelInfo unknown = new(
            "bastion",
            LocalPort: 45499,
            RemoteHost: "target.example.test",
            RemotePort: 3389,
            StartedAt: DateTime.UtcNow,
            IsAlive: false);

        await rig.ViewModel.ReconnectCommand.ExecuteAsync(active);
        await rig.ViewModel.ReconnectCommand.ExecuteAsync(unknown);

        Assert.Equal(0, rig.Dials);
        Assert.Equal(TunnelLifecycleState.Active, rig.ViewModel.GetSupervisedState(45409));
    }

    // The vault is locked while the tunnel drops: the gateway secret cannot be read, which says
    // nothing about the network. No attempt is spent, and the unlock brings the tunnel back.
    [Fact]
    public async Task ATunnelLostWhileTheVaultIsLocked_WaitsAndComesBackAfterTheUnlock()
    {
        using var dek = VaultKeyManager.GenerateDek();
        CredentialProtector.SetVaultEnabled(true);
        CredentialProtector.SetVaultKey(dek);
        Rig rig = await CreateRigAsync(dialog: null, DialPrompts.None, storedPassword: true);
        CredentialProtector.ClearVaultKey();

        await LoseTheTunnelAsync(rig, 45491, expectedState: TunnelLifecycleState.Reconnecting, minimumDials: 0);
        Assert.Equal(0, rig.Dials);

        CredentialProtector.SetVaultKey(dek);
        rig.ViewModel.ResumeReconnectsAwaitingUnlock();

        await WaitUntilAsync(() => rig.ViewModel.GetSupervisedState(45491) == TunnelLifecycleState.Active);
        Assert.Equal(1, rig.Dials);
    }

    // A tunnel closed while it waits for the unlock stays closed.
    [Fact]
    public async Task ATunnelClosedWhileItWaitsForTheUnlock_IsNotDialled()
    {
        using var dek = VaultKeyManager.GenerateDek();
        CredentialProtector.SetVaultEnabled(true);
        CredentialProtector.SetVaultKey(dek);
        Rig rig = await CreateRigAsync(dialog: null, DialPrompts.None, storedPassword: true);
        CredentialProtector.ClearVaultKey();
        await LoseTheTunnelAsync(rig, 45492, expectedState: TunnelLifecycleState.Reconnecting, minimumDials: 0);

        await rig.ViewModel.CloseCommand.ExecuteAsync(Assert.Single(rig.ViewModel.List));
        CredentialProtector.SetVaultKey(dek);
        rig.ViewModel.ResumeReconnectsAwaitingUnlock();

        Assert.Equal(0, rig.Dials);
        Assert.Null(rig.ViewModel.GetSupervisedState(45492));
    }

    [Fact]
    public void TheWorkspaceUnlock_ResumesTheWaitingTunnels()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "MainViewModel.cs"),
            "private void OnWorkspaceLockStateChanged()");

        SourceStatements.AssertStatementChain(
            logic,
            "_uiDispatcher.Invoke(() =>",
            "else",
            "Tunnels.ResumeReconnectsAwaitingUnlock();");
    }

    private static IDialogService AsService(SshHandlerInteractivePromptTests.RecordingDialog dialog) =>
        (IDialogService)(object)dialog;

    private async Task<Rig> CreateRigAsync(
        IDialogService? dialog,
        DialPrompts prompts,
        bool confirmAgentSigning = false,
        bool askAboutHostKey = false,
        bool storedPassword = false,
        IHostKeyVerifier? verifier = null)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        Rig rig = new(
            localizer,
            _keyFilePath,
            dialog,
            prompts,
            confirmAgentSigning,
            askAboutHostKey,
            storedPassword,
            verifier ?? new RecordingVerifier(HostKeyDecision.Reject));
        _rigs.Add(rig);
        return rig;
    }

    // Loses the supervised tunnel and waits for the background reconnect to settle in a state.
    private static async Task LoseTheTunnelAsync(
        Rig rig,
        int port,
        TunnelLifecycleState expectedState = TunnelLifecycleState.Degraded,
        int minimumDials = 1)
    {
        bool alive = true;
        RegisterSupervisedLocalTunnel(rig, port, () => alive);
        alive = false;
        rig.Manager.SweepDeadTunnels();
        await WaitUntilAsync(() => rig.Dials >= minimumDials && rig.ViewModel.GetSupervisedState(port) == expectedState);
    }

    private static TunnelInfo RegisterSupervisedLocalTunnel(Rig rig, int port, Func<bool> isAlive)
    {
        TunnelInfo info = new(
            "bastion",
            LocalPort: port,
            RemoteHost: "target.example.test",
            RemotePort: 3389,
            StartedAt: DateTime.UtcNow,
            IsAlive: true);
        Assert.True(rig.Manager.TryRegisterExternalTunnel(info, new NoopHandle(), isAlive));
        NewTunnelDialogViewModel dialog = new(rig.Settings.SshGateways, rig.Localizer, new HashSet<int>())
        {
            SelectedGateway = rig.Gateway,
            ForwardMode = TunnelForwardMode.Local,
            RemoteHost = "target.example.test",
            RemotePort = 3389,
            LocalPort = port,
            AutoReconnect = true
        };
        rig.ViewModel.RegisterSupervision(dialog, info);
        return info;
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.True(predicate(), "Condition was not met before timeout.");
    }

    /// <summary>What the faked dial asks of the parameters it was given.</summary>
    private enum DialPrompts
    {
        None,
        SignIn,
        AgentConfirm,
        PasswordPrompt
    }

    private sealed class NoopHandle : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class FakeAgentKey : ISshAgentKey
    {
        public string Comment => "test-key";

        public string KeyType => "ssh-ed25519";

        public byte[] PublicKeyBlob { get; } = [1, 2, 3, 4];

        public byte[] Sign(byte[] data, SshAgentSignFlags flags) => [];
    }

    private sealed class RecordingVerifier(HostKeyDecision decision) : IHostKeyVerifier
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
            return Task.FromResult(decision);
        }
    }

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

        public void RunOnUi(Action action) => action();
    }

    /// <summary>
    /// A real view model over a tunnel manager whose dials are decided by the test. The dial hands
    /// the parameters it was given the questions a gateway would ask, and succeeds when they are
    /// answered.
    /// </summary>
    private sealed class Rig : IDisposable
    {
        private readonly bool _askAboutHostKey;
        private readonly DialPrompts _prompts;
        private readonly List<SshConnectionParams> _captured = [];
        private int _dials;
        private SshConnectionParams? _current;

        public Rig(
            LocalizationManager localizer,
            string keyFilePath,
            IDialogService? dialog,
            DialPrompts prompts,
            bool confirmAgentSigning,
            bool askAboutHostKey,
            bool storedPassword,
            IHostKeyVerifier interactiveVerifier)
        {
            _askAboutHostKey = askAboutHostKey;
            _prompts = prompts;
            Localizer = localizer;
            Gateway = new SshGatewayDto
            {
                Id = GatewayId,
                Name = "bastion",
                Host = "gw.example.test",
                Port = 22,
                User = "ssh-user",
                KeyPath = keyFilePath,
                SshPasswordEncrypted = storedPassword ? CredentialProtector.Protect(StoredSecret) : null
            };
            Settings = new AppSettings
            {
                SshGateways = [Gateway],
                TunnelAutoReconnectMaxAttempts = 2,
                SshConfirmAgentSigning = confirmAgentSigning
            };
            Host = new TestTunnelsHost(Settings);
            Manager = new TunnelManager(
                ResolveAsync,
                CreateClient,
                ConnectAsync,
                StartForward,
                Timeout.InfiniteTimeSpan);
            ViewModel = new TunnelsViewModel(
                Host,
                localizer,
                Manager,
                new ConnectionStateMachine(),
                new HostKeyStore(),
                interactiveVerifier,
                new InMemoryConfigManager(),
                _ => new SshAgentRegistry([]),
                dialog);
            ViewModel.ReconnectDelay = _ => TimeSpan.Zero;
        }

        public LocalizationManager Localizer { get; }

        public SshGatewayDto Gateway { get; }

        public AppSettings Settings { get; }

        public TestTunnelsHost Host { get; }

        public TunnelManager Manager { get; }

        public TunnelsViewModel ViewModel { get; }

        /// <summary>How many times a client was created, which is how many dials were made.</summary>
        public int Dials => Volatile.Read(ref _dials);

        public IReadOnlyList<SshConnectionParams> Captured
        {
            get
            {
                lock (_captured)
                {
                    return [.. _captured];
                }
            }
        }

        public void Dispose()
        {
            ViewModel.Dispose();
            Manager.Dispose();
        }

        private async Task<PinnedFingerprintVerifier> ResolveAsync(
            SshConnectionParams connectionParams,
            string verificationHost,
            int verificationPort,
            HostKeyStore hostKeyStore,
            IHostKeyVerifier verifier,
            CancellationToken cancellationToken)
        {
            if (_askAboutHostKey)
            {
                HostKeyDecision decision = await verifier.VerifyAsync(
                    verificationHost,
                    verificationPort,
                    "ssh-ed25519",
                    "SHA256:presented",
                    "SHA256:stored",
                    cancellationToken);
                if (decision == HostKeyDecision.Reject)
                {
                    throw new HostKeyRejectedException(
                        verificationHost,
                        verificationPort,
                        "ssh-ed25519",
                        "SHA256:presented",
                        storedFingerprint: null);
                }
            }

            return new PinnedFingerprintVerifier(verificationHost, verificationPort, "SHA256:pinned");
        }

        private SshClient CreateClient(SshConnectionParams connectionParams)
        {
            Interlocked.Increment(ref _dials);
            lock (_captured)
            {
                _captured.Add(connectionParams);
            }

            _current = connectionParams;
            return new SshClient(new ConnectionInfo(
                connectionParams.Host,
                connectionParams.Port,
                connectionParams.Username,
                new NoneAuthenticationMethod(connectionParams.Username)));
        }

        private Task ConnectAsync(
            SshClient client,
            string verificationHost,
            int verificationPort,
            PinnedFingerprintVerifier pinnedVerifier,
            CancellationToken cancellationToken,
            string cancelLogMessage)
        {
            SshConnectionParams p = _current!;
            switch (_prompts)
            {
                case DialPrompts.SignIn:
                    if (p.KeyboardInteractiveResponder?.Invoke("Verification code:") is null)
                    {
                        throw new KeyboardInteractiveCancelledException();
                    }

                    break;
                case DialPrompts.AgentConfirm:
                    if (p.ConfirmAgentSign is { } confirm && !confirm(new FakeAgentKey()))
                    {
                        throw new SshAgentSigningDeclinedException(verificationHost, verificationPort, "SHA256:test");
                    }

                    break;
                case DialPrompts.PasswordPrompt:
                    SshConnectionFactory.AnswerKeyboardInteractivePrompts(
                        [new AuthenticationPrompt(1, false, "Password:")],
                        p.Password ?? string.Empty,
                        new KeyboardInteractiveObservation(),
                        p.KeyboardInteractiveResponder);
                    break;
            }

            return Task.CompletedTask;
        }

        private static int StartForward(
            SshClient client,
            ForwardedPortLocal port,
            int requestedLocalPort,
            string logContext) => requestedLocalPort;
    }
}
