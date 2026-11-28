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
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// What the tunnel supervisor does when a tunnel it watches is lost: it reconnects without ever
/// asking the user about a host key, it finds the lost tunnel by the key it was registered under,
/// and it leaves nothing open behind a close the user made while it was dialling.
/// </summary>
public sealed class TunnelSupervisionTests : IDisposable
{
    private const string GatewayId = "8f0f1f38-4a1b-4b58-9b0e-8b2f6f1a0d21";

    private readonly string _keyFilePath;
    private readonly List<Rig> _rigs = [];

    public TunnelSupervisionTests()
    {
        _keyFilePath = Path.Combine(Path.GetTempPath(), $"heimdall-supervision-{Guid.NewGuid():N}.pem");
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
    }

    // A background reconnect has nobody to answer a host-key question. Proved against the mutant
    // that hands the reconnect the view model's own verifier: the accepting verifier is asked,
    // the reconnect carries on, and this goes red.
    [Fact]
    public async Task AReconnectAgainstAnUntrustedHostKey_NeverAsksAndStopsDegraded()
    {
        RecordingVerifier interactive = new(HostKeyDecision.Accept);
        Rig rig = await CreateRigAsync(interactive, askAboutHostKey: true);
        bool alive = true;
        RegisterSupervisedLocalTunnel(rig, 45320, () => alive);

        alive = false;
        rig.Manager.SweepDeadTunnels();
        await WaitUntilAsync(() => rig.ViewModel.List.Any(t => t.State == TunnelLifecycleState.Degraded));

        Assert.Equal(0, interactive.Calls);
        Assert.Equal(
            rig.Localizer.Format("StatusTunnelReconnectStoppedHostKey", 45320),
            rig.Host.StatusText);
    }

    // The user path keeps the interactive verifier. Proved against the mutant that always hands
    // the dial the rejecting verifier: the interactive one is never asked and this goes red.
    [Fact]
    public async Task AUserStartedPreset_StillAsksTheInteractiveVerifier()
    {
        RecordingVerifier interactive = new(HostKeyDecision.Accept);
        Rig rig = await CreateRigAsync(interactive, askAboutHostKey: true);
        SavedTunnelPresetDto preset = new()
        {
            Name = "db",
            GatewayId = GatewayId,
            Mode = SavedTunnelPresetDto.ModeLocal,
            LocalPort = 45330,
            RemoteHost = "target.example.test",
            RemotePort = 3389
        };

        await rig.ViewModel.StartPresetCommand.ExecuteAsync(preset);

        Assert.Equal(1, interactive.Calls);
    }

    // A -R tunnel is tracked under a negative key and shown by its remote bind port. A local
    // tunnel that happens to sit on that same number is a different tunnel and must not be
    // dialled a second time. Proved against the mutant that looks the loss up by the reported
    // port: the local tunnel is found, and a reconnect starts.
    [Fact]
    public async Task LosingARemoteTunnel_DoesNotRedialALocalTunnelOnTheSameNumber()
    {
        RecordingVerifier interactive = new(HostKeyDecision.Reject);
        Rig rig = await CreateRigAsync(interactive, askAboutHostKey: false);
        int delaysRequested = 0;
        rig.ViewModel.ReconnectDelay = _ =>
        {
            Interlocked.Increment(ref delaysRequested);
            return Timeout.InfiniteTimeSpan;
        };
        RegisterSupervisedLocalTunnel(rig, 45300, () => true);
        rig.RegisterDeadRemoteTunnel(trackingKey: -7, bindPort: 45300);

        rig.Manager.SweepDeadTunnels();

        Assert.Equal(0, delaysRequested);
        Assert.Equal(rig.Localizer.Format("StatusTunnelLost", 45300), rig.Host.StatusText);
        Assert.True(rig.Manager.HasTunnel(45300));
        Assert.Equal(1, rig.ViewModel.SupervisedTunnelCount);
        Assert.Equal(TunnelLifecycleState.Active, rig.ViewModel.GetSupervisedState(45300));
    }

    // The same mutant, from the other side: a supervised -R tunnel was never found, so it never
    // reconnected.
    [Fact]
    public async Task LosingASupervisedRemoteTunnel_StartsItsReconnect()
    {
        RecordingVerifier interactive = new(HostKeyDecision.Reject);
        Rig rig = await CreateRigAsync(interactive, askAboutHostKey: false);
        rig.ViewModel.ReconnectDelay = _ => Timeout.InfiniteTimeSpan;
        NewTunnelDialogViewModel dialog = new(rig.Settings.SshGateways, rig.Localizer, new HashSet<int>())
        {
            SelectedGateway = rig.Gateway,
            ForwardMode = TunnelForwardMode.Remote,
            RemotePort = 9090,
            LocalPort = 5000,
            AutoReconnect = true
        };
        TunnelInfo opened = rig.RegisterDeadRemoteTunnel(trackingKey: -8, bindPort: 9090, remoteLocalPort: 5000);
        rig.ViewModel.RegisterSupervision(dialog, opened);

        rig.Manager.SweepDeadTunnels();

        TunnelInfo shown = Assert.Single(rig.ViewModel.List);
        Assert.Equal(TunnelLifecycleState.Reconnecting, shown.State);
        Assert.Contains("9090", rig.Host.StatusText, StringComparison.Ordinal);
    }

    // The user closes the tunnel while the reconnect is dialling. The dial then succeeds under a
    // key the close never named, which is what a -R reconnect does: nothing may stay open, and
    // supervision may not come back. The close is made from inside the open notification, the
    // one moment after the dial's own cancellation check and before the supervisor looks again.
    // Proved against the mutant that drops the check after the dial: the tunnel stays registered
    // and this goes red.
    [Fact]
    public async Task ACloseDuringTheReconnectDial_LeavesNoTunnelAndNoSupervision()
    {
        RecordingVerifier interactive = new(HostKeyDecision.Reject);
        Rig rig = await CreateRigAsync(interactive, askAboutHostKey: false, connectSucceeds: true);
        rig.ViewModel.ReconnectDelay = _ => TimeSpan.Zero;
        NewTunnelDialogViewModel dialog = new(rig.Settings.SshGateways, rig.Localizer, new HashSet<int>())
        {
            SelectedGateway = rig.Gateway,
            ForwardMode = TunnelForwardMode.Local,
            RemoteHost = "target.example.test",
            RemotePort = 3389,
            LocalPort = 45340,
            AutoReconnect = true
        };
        TunnelInfo opened = rig.RegisterDeadRemoteTunnel(trackingKey: -9, bindPort: 45339);
        rig.ViewModel.RegisterSupervision(dialog, opened);
        Assert.Equal(1, rig.ViewModel.SupervisedTunnelCount);

        TaskCompletionSource closedAgain = new(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Manager.TunnelOpened += reopened =>
        {
            if (reopened.LocalPort == 45340)
            {
                rig.ViewModel.CloseCommand.Execute(opened);
            }
        };
        rig.Manager.TunnelClosed += (port, _) =>
        {
            if (port == 45340)
            {
                closedAgain.TrySetResult();
            }
        };

        rig.Manager.SweepDeadTunnels();
        Task finished = await Task.WhenAny(closedAgain.Task, Task.Delay(TimeSpan.FromSeconds(5)));

        Assert.Same(closedAgain.Task, finished);
        Assert.False(rig.Manager.HasTunnel(45340));
        Assert.Equal(0, rig.ViewModel.SupervisedTunnelCount);
    }

    // The user closes the tunnel while the reconnect is dialling and the manager answers the dial
    // with a cancelled result. The close was the user's own: the status bar must not report it as
    // a security or authentication stop. Proved against the mutant that drops the check on the
    // failure path: the status becomes the aborted-by-policy sentence and this goes red.
    [Fact]
    public async Task ACancelledResultAfterTheUsersClose_SaysNothingAndLeavesNoSupervision()
    {
        RecordingVerifier interactive = new(HostKeyDecision.Reject);
        Rig rig = await CreateRigAsync(interactive, askAboutHostKey: false);
        bool alive = true;
        TunnelInfo info = RegisterSupervisedLocalTunnel(rig, 45350, () => alive);
        bool dialled = false;
        rig.OnConnect = () =>
        {
            dialled = true;
            rig.ViewModel.CloseCommand.Execute(info);
        };

        alive = false;
        rig.Manager.SweepDeadTunnels();
        await WaitUntilAsync(() => dialled);
        await Task.Delay(300);

        Assert.Equal(rig.Localizer.Format("StatusTunnelReconnecting", 45350, 1, 2), rig.Host.StatusText);
        Assert.Equal(0, rig.ViewModel.SupervisedTunnelCount);
        Assert.False(rig.Manager.HasTunnel(45350));
    }

    // A loss that arrives after the manager already holds a live tunnel under the same key is not
    // the tunnel that was supervised: supervision ends, the loss is reported, nothing is redialled.
    // Proved against the mutant that removes that branch: the entry is still Active, a reconnect
    // starts and this goes red.
    [Fact]
    public async Task ALossForAKeyTheManagerHoldsAgain_EndsSupervisionWithoutRedial()
    {
        RecordingVerifier interactive = new(HostKeyDecision.Reject);
        Rig rig = await CreateRigAsync(interactive, askAboutHostKey: false);
        int delaysRequested = 0;
        rig.ViewModel.ReconnectDelay = _ =>
        {
            Interlocked.Increment(ref delaysRequested);
            return Timeout.InfiniteTimeSpan;
        };
        bool alive = true;
        RegisterSupervisedLocalTunnel(rig, 45360, () => alive);
        rig.Host.Deferred = [];

        alive = false;
        rig.Manager.SweepDeadTunnels();
        TunnelInfo replacement = new(
            "bastion",
            LocalPort: 45360,
            RemoteHost: "target.example.test",
            RemotePort: 3389,
            StartedAt: DateTime.UtcNow,
            IsAlive: true);
        Assert.True(rig.Manager.TryRegisterExternalTunnel(replacement, new NoopHandle(), () => true));
        foreach (Action action in rig.Host.Deferred)
        {
            action();
        }

        Assert.Equal(0, rig.ViewModel.SupervisedTunnelCount);
        Assert.Equal(0, delaysRequested);
        Assert.Equal(rig.Localizer.Format("StatusTunnelLost", 45360), rig.Host.StatusText);
    }

    // A -R tunnel is named by its remote bind port in the host-key sentence, not by the local port
    // it forwards to. (The reconnected sentence of a -R tunnel is not covered: a successful -R dial
    // cannot be faked without a seam on the remote forward.)
    [Fact]
    public async Task ARemoteReconnectStoppedOnAHostKey_NamesTheRemoteBindPort()
    {
        RecordingVerifier interactive = new(HostKeyDecision.Accept);
        Rig rig = await CreateRigAsync(interactive, askAboutHostKey: true);
        NewTunnelDialogViewModel dialog = new(rig.Settings.SshGateways, rig.Localizer, new HashSet<int>())
        {
            SelectedGateway = rig.Gateway,
            ForwardMode = TunnelForwardMode.Remote,
            RemotePort = 9091,
            LocalPort = 5001,
            AutoReconnect = true
        };
        TunnelInfo opened = rig.RegisterDeadRemoteTunnel(trackingKey: -10, bindPort: 9091, remoteLocalPort: 5001);
        rig.ViewModel.RegisterSupervision(dialog, opened);

        rig.Manager.SweepDeadTunnels();
        await WaitUntilAsync(() => rig.ViewModel.List.Any(t => t.State == TunnelLifecycleState.Degraded));

        Assert.Equal(0, interactive.Calls);
        Assert.Equal(rig.Localizer.Format("StatusTunnelReconnectStoppedHostKey", 9091), rig.Host.StatusText);
    }

    private async Task<Rig> CreateRigAsync(
        IHostKeyVerifier interactiveVerifier,
        bool askAboutHostKey,
        bool connectSucceeds = false)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        Rig rig = new(localizer, _keyFilePath, interactiveVerifier, askAboutHostKey, connectSucceeds);
        _rigs.Add(rig);
        return rig;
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

    private sealed class NoopHandle : IDisposable
    {
        public void Dispose()
        {
        }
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

    private sealed class DeadClient : SshClient
    {
        public DeadClient()
            : base("127.0.0.1", "u", "p")
        {
        }

        public override bool IsConnected => false;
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

        /// <summary>When set, work for the UI thread is queued here instead of running at once.</summary>
        public List<Action>? Deferred { get; set; }

        public void RunOnUi(Action action)
        {
            if (Deferred is { } queue)
            {
                queue.Add(action);
                return;
            }

            action();
        }
    }

    /// <summary>
    /// A real view model over a tunnel manager whose dials are decided by the test: the host key
    /// is asked about (or trusted) in the pinning step, and the connection either succeeds or is
    /// refused.
    /// </summary>
    private sealed class Rig : IDisposable
    {
        private readonly bool _askAboutHostKey;
        private readonly bool _connectSucceeds;

        public Rig(
            LocalizationManager localizer,
            string keyFilePath,
            IHostKeyVerifier interactiveVerifier,
            bool askAboutHostKey,
            bool connectSucceeds)
        {
            _askAboutHostKey = askAboutHostKey;
            _connectSucceeds = connectSucceeds;
            Localizer = localizer;
            Gateway = new SshGatewayDto
            {
                Id = GatewayId,
                Name = "bastion",
                Host = "gw.example.test",
                Port = 22,
                User = "ssh-user",
                KeyPath = keyFilePath
            };
            Settings = new AppSettings
            {
                SshGateways = [Gateway],
                TunnelAutoReconnectMaxAttempts = 2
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
                _ => new SshAgentRegistry([]));
            ViewModel.ReconnectDelay = _ => TimeSpan.Zero;
        }

        public LocalizationManager Localizer { get; }

        /// <summary>Runs inside the dial, before it answers; the dial is then reported as cancelled.</summary>
        public Action? OnConnect { get; set; }

        public SshGatewayDto Gateway { get; }

        public AppSettings Settings { get; }

        public TestTunnelsHost Host { get; }

        public TunnelManager Manager { get; }

        public TunnelsViewModel ViewModel { get; }

        /// <summary>
        /// Registers a remote-only tunnel whose connection is already gone, under the negative key
        /// the manager would have given it.
        /// </summary>
        public TunnelInfo RegisterDeadRemoteTunnel(int trackingKey, int bindPort, int remoteLocalPort = 5000)
        {
            TunnelInfo info = new(
                "bastion",
                LocalPort: 0,
                RemoteHost: string.Empty,
                RemotePort: 0,
                StartedAt: DateTime.UtcNow,
                IsAlive: true)
            {
                TrackingKey = trackingKey,
                RemoteBindPort = bindPort,
                EffectiveRemoteLocalPort = remoteLocalPort
            };
            TunnelResult registered = Manager.RegisterTunnelSession(
                new TunnelSession(new DeadClient(), forwardedPort: null, info),
                trackingKey,
                info);
            Assert.True(registered.Success);
            return info;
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

        private static SshClient CreateClient(SshConnectionParams connectionParams) =>
            new SshClient(new ConnectionInfo(
                connectionParams.Host,
                connectionParams.Port,
                connectionParams.Username,
                new NoneAuthenticationMethod(connectionParams.Username)));

        private Task ConnectAsync(
            SshClient client,
            string verificationHost,
            int verificationPort,
            PinnedFingerprintVerifier pinnedVerifier,
            CancellationToken cancellationToken,
            string cancelLogMessage)
        {
            if (OnConnect is { } hook)
            {
                hook();
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (_connectSucceeds)
            {
                return Task.CompletedTask;
            }

            throw new SshConnectionException("Connection refused by remote host");
        }

        private static int StartForward(
            SshClient client,
            ForwardedPortLocal port,
            int requestedLocalPort,
            string logContext) => requestedLocalPort;
    }
}
