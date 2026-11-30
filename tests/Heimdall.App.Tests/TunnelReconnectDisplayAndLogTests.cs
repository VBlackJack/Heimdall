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
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Renci.SshNet;
using Renci.SshNet.Common;
using Xunit;

namespace Heimdall.App.Tests;

/// <summary>
/// What a supervised tunnel that lost its connection shows in the grids (the bind address and the
/// gateway route it was opened with), and what the log says when the automatic reconnect stops
/// because the user has to decide: the port and the reason, never a host or an account.
/// </summary>
[Collection("ExternalToolLaunchFileLogger")]
[SupportedOSPlatform("windows")]
public sealed class TunnelReconnectDisplayAndLogTests : IDisposable
{
    private const string GatewayId = "b1c7a0de-3f5e-4a4b-8d7c-0e9f2a6c1b33";
    private const string GatewayHost = "gw-log-sentinel.example.test";
    private const string GatewayUser = "log-sentinel-user";

    private readonly string _keyFilePath;
    private readonly string _logDirectory;
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly List<Rig> _rigs = [];

    public TunnelReconnectDisplayAndLogTests()
    {
        _keyFilePath = Path.Combine(Path.GetTempPath(), $"heimdall-reconnect-log-{Guid.NewGuid():N}.pem");
        File.WriteAllText(_keyFilePath, "not parsed: the SSH client factory is replaced in these tests");
        _logDirectory = Path.Combine(Path.GetTempPath(), "Heimdall.TunnelReconnectLog.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        foreach (Rig rig in _rigs)
        {
            rig.Dispose();
        }

        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            File.Delete(_keyFilePath);
            if (Directory.Exists(_logDirectory))
            {
                Directory.Delete(_logDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A leftover temp file is not worth failing a test over.
        }
    }

    // Mutants: the snapshot dropping the bind address (the row reads as the bare port); the
    // registration not storing it on the supervised entry.
    [Fact]
    public async Task AReconnectingTunnel_KeepsItsBindAddressInTheGrid()
    {
        Rig rig = await CreateRigAsync(Prompts.None);
        rig.ViewModel.ReconnectDelay = static _ => Timeout.InfiniteTimeSpan;

        await LoseTheTunnelAsync(rig, 45611, expectedState: TunnelLifecycleState.Reconnecting, bindHost: "127.0.0.2", route: null);

        TunnelInfo row = Assert.Single(rig.ViewModel.List);
        Assert.Equal("127.0.0.2:45611", row.LocalDisplay);
    }

    // Mutants: the snapshot's GatewayRoute left unset (the row shows the profile name); the route
    // fallback dropped (a tunnel opened without a recorded route shows nothing useful).
    [Fact]
    public async Task AReconnectingTunnel_ShowsTheRouteItWasOpenedThrough()
    {
        Rig rig = await CreateRigAsync(Prompts.None);
        rig.ViewModel.ReconnectDelay = static _ => Timeout.InfiniteTimeSpan;

        await LoseTheTunnelAsync(rig, 45612, expectedState: TunnelLifecycleState.Reconnecting, bindHost: "127.0.0.1", route: "edge > bastion");

        TunnelInfo row = Assert.Single(rig.ViewModel.List);
        Assert.Equal("edge > bastion", row.GatewayDisplay);
    }

    [Fact]
    public async Task AReconnectingTunnelWithoutARecordedRoute_ShowsTheGatewayName()
    {
        Rig rig = await CreateRigAsync(Prompts.None);
        rig.ViewModel.ReconnectDelay = static _ => Timeout.InfiniteTimeSpan;

        await LoseTheTunnelAsync(rig, 45613, expectedState: TunnelLifecycleState.Reconnecting, bindHost: "127.0.0.1", route: null);

        TunnelInfo row = Assert.Single(rig.ViewModel.List);
        Assert.Equal("bastion", row.GatewayDisplay);
    }

    // Mutants: the log line removed from the sign-in stop; the reason swapped for the other one.
    [Fact]
    public async Task AReconnectThatNeedsASignIn_LogsThePortAndTheReason()
    {
        Rig rig = await CreateRigAsync(Prompts.SignIn);

        await LoseTheTunnelAsync(rig, 45621, TunnelLifecycleState.Degraded);

        string log = ReadLog();
        Assert.Contains("Tunnel auto-reconnect stopped on port 45621: sign-in needed", log, StringComparison.Ordinal);
        AssertNoIdentity(log);
    }

    [Fact]
    public async Task AReconnectThatNeedsAnAgentConfirmation_LogsThePortAndTheReason()
    {
        Rig rig = await CreateRigAsync(Prompts.AgentConfirm, confirmAgentSigning: true);

        await LoseTheTunnelAsync(rig, 45622, TunnelLifecycleState.Degraded);

        string log = ReadLog();
        Assert.Contains("Tunnel auto-reconnect stopped on port 45622: agent confirmation needed", log, StringComparison.Ordinal);
        AssertNoIdentity(log);
    }

    // Mutant: the log line removed from the host key stop.
    [Fact]
    public async Task AReconnectStoppedByAHostKey_LogsThePortAndTheReason()
    {
        Rig rig = await CreateRigAsync(Prompts.HostKey);

        await LoseTheTunnelAsync(rig, 45623, TunnelLifecycleState.Degraded);

        string log = ReadLog();
        Assert.Contains("Tunnel auto-reconnect stopped on port 45623: host key not trusted", log, StringComparison.Ordinal);
        AssertNoIdentity(log);
    }

    private static void AssertNoIdentity(string log)
    {
        Assert.DoesNotContain(GatewayHost, log, StringComparison.Ordinal);
        Assert.DoesNotContain(GatewayUser, log, StringComparison.Ordinal);
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string logFile = Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log"));
        return File.ReadAllText(logFile);
    }

    private async Task<Rig> CreateRigAsync(Prompts prompts, bool confirmAgentSigning = false)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        Rig rig = new(localizer, _keyFilePath, prompts, confirmAgentSigning);
        _rigs.Add(rig);
        return rig;
    }

    private static async Task LoseTheTunnelAsync(
        Rig rig,
        int port,
        TunnelLifecycleState expectedState,
        string bindHost = "127.0.0.1",
        string? route = null)
    {
        bool alive = true;
        TunnelInfo info = new(
            GatewayHost,
            LocalPort: port,
            RemoteHost: "target.example.test",
            RemotePort: 3389,
            StartedAt: DateTime.UtcNow,
            IsAlive: true)
        {
            LocalBindHost = bindHost,
            GatewayRoute = route
        };
        Assert.True(rig.Manager.TryRegisterExternalTunnel(info, new NoopHandle(), () => alive));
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

        alive = false;
        rig.Manager.SweepDeadTunnels();
        await WaitUntilAsync(() => rig.ViewModel.GetSupervisedState(port) == expectedState);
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

    private enum Prompts
    {
        None,
        SignIn,
        AgentConfirm,
        HostKey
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

    private sealed class RejectingVerifier : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default) => Task.FromResult(HostKeyDecision.Reject);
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

    /// <summary>A real view model over a tunnel manager whose dials are decided by the test.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly Prompts _prompts;
        private SshConnectionParams? _current;

        public Rig(LocalizationManager localizer, string keyFilePath, Prompts prompts, bool confirmAgentSigning)
        {
            _prompts = prompts;
            Localizer = localizer;
            Gateway = new SshGatewayDto
            {
                Id = GatewayId,
                Name = "bastion",
                Host = GatewayHost,
                Port = 22,
                User = GatewayUser,
                KeyPath = keyFilePath
            };
            Settings = new AppSettings
            {
                SshGateways = [Gateway],
                TunnelAutoReconnectMaxAttempts = 2,
                SshConfirmAgentSigning = confirmAgentSigning
            };
            Manager = new TunnelManager(
                ResolveAsync,
                CreateClient,
                ConnectAsync,
                StartForward,
                Timeout.InfiniteTimeSpan);
            ViewModel = new TunnelsViewModel(
                new TestTunnelsHost(Settings),
                localizer,
                Manager,
                new ConnectionStateMachine(),
                new HostKeyStore(),
                new RejectingVerifier(),
                new InMemoryConfigManager(),
                _ => new SshAgentRegistry([]),
                null);
            ViewModel.ReconnectDelay = _ => TimeSpan.Zero;
        }

        public LocalizationManager Localizer { get; }

        public SshGatewayDto Gateway { get; }

        public AppSettings Settings { get; }

        public TunnelManager Manager { get; }

        public TunnelsViewModel ViewModel { get; }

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
            if (_prompts == Prompts.HostKey)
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
                case Prompts.SignIn:
                    if (p.KeyboardInteractiveResponder?.Invoke("Verification code:") is null)
                    {
                        throw new KeyboardInteractiveCancelledException();
                    }

                    break;
                case Prompts.AgentConfirm:
                    if (p.ConfirmAgentSign is { } confirm && !confirm(new FakeAgentKey()))
                    {
                        throw new SshAgentSigningDeclinedException(verificationHost, verificationPort, "SHA256:test");
                    }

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
