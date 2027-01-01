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

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Terminal;
using Microsoft.Extensions.DependencyInjection;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// The auto-reconnect attempt count restarts only once the shell is reached, not when the session
/// or process starts: a chain of failures that never got as far as a shell stops after the
/// configured number of attempts. The built-in client and plink reach the shell with the first
/// remote output; a native ssh.exe and Telnet, which print a refused sign-in on the same stream as
/// a shell, reach it with the user's first keystroke.
/// </summary>
/// <remarks>
/// Every test drives the real view through the real session manager with a fake session. Nothing
/// here runs a real ssh.exe, plink or server. The class name is chosen to run before
/// CredentialDialogPasswordDirtyTests in its collection, which leaves the application singleton
/// alive after its only test (the collection runs classes in reverse name order).
/// </remarks>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed partial class ShellReachedAutoReconnectTests
{
    private const int ConnectFailureExitCode = 127;
    private const byte TypedByte = 0x61;
    private const string RefusedSignInText = "Permission denied, please try again.";
    private const string ShellText = "last login: today";
    private const int ZeroWindowSeconds = 0;
    private static readonly TimeSpan DisconnectBackstop = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, true, true)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, false, false)]
    public void HasReachedShell_FollowsTheTransportRule(
        bool separatesRemoteOutput,
        bool remoteOutputSeen,
        bool userTyped,
        bool expected)
    {
        Assert.Equal(
            expected,
            TerminalReconnectPolicy.HasReachedShell(separatesRemoteOutput, remoteOutputSeen, userTyped));
    }

    // A plink-like session that was typed into but never produced standard output did not reach a
    // shell: the count keeps going from its seed.
    [Fact]
    public void ASeparatedSession_TypedIntoButSilent_KeepsCounting()
    {
        RunWithApplication(() =>
        {
            using TerminalFixture ssh = TerminalFixture.Mount("plink-typed", plinkLike: true, seed: 1);

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(ConnectFailureExitCode);
            PumpDispatcher();

            Assert.Equal(2, ssh.View.AutoReconnectAttempt);
            Assert.Equal(Visibility.Visible, ssh.Element("AutoReconnectOverlay").Visibility);
        });
    }

    // A plink-like session whose shell wrote something restarts the count, whatever the seed.
    [Fact]
    public void ASeparatedSession_ThatReachedTheShell_RestartsTheCount()
    {
        RunWithApplication(() =>
        {
            using TerminalFixture ssh = TerminalFixture.Mount("plink-shell", plinkLike: true, seed: 2);

            ssh.Terminal.RemoteOutputSeen = true;
            ssh.Terminal.RaiseProcessExited(ConnectFailureExitCode);
            PumpDispatcher();

            Assert.Equal(1, ssh.View.AutoReconnectAttempt);
            Assert.Equal(Visibility.Visible, ssh.Element("AutoReconnectOverlay").Visibility);
        });
    }

    // The chain stops at the configured maximum when the shell is never reached: the panel with its
    // Reconnect, no countdown, and the count where it stopped.
    [Fact]
    public void ASeparatedSession_AtTheMaximum_WithoutAShell_ShowsThePanelAndNoCountdown()
    {
        RunWithApplication(() =>
        {
            using TerminalFixture ssh = TerminalFixture.Mount("plink-max", plinkLike: true, seed: 3);

            ssh.Terminal.RaiseProcessExited(ConnectFailureExitCode);
            PumpDispatcher();

            Assert.Equal(3, ssh.View.AutoReconnectAttempt);
            Assert.Equal(Visibility.Visible, ssh.Element("ReconnectOverlay").Visibility);
            Assert.NotEqual(Visibility.Visible, ssh.Element("AutoReconnectOverlay").Visibility);
        });
    }

    // A native session prints a refused sign-in on the same stream as a shell, so output alone is
    // not a shell: with nothing typed the count keeps going.
    [Fact]
    public void ANativeSession_WithOutputButNoTyping_KeepsCounting()
    {
        RunWithApplication(() =>
        {
            using TerminalFixture ssh = TerminalFixture.Mount("native-output", plinkLike: false, seed: 1);

            ssh.Terminal.RaiseData(System.Text.Encoding.ASCII.GetBytes(RefusedSignInText));
            ssh.Terminal.RaiseProcessExited(ConnectFailureExitCode);
            PumpDispatcher();

            Assert.Equal(2, ssh.View.AutoReconnectAttempt);
            Assert.Equal(Visibility.Visible, ssh.Element("AutoReconnectOverlay").Visibility);
        });
    }

    // A native session the user typed into is a real session: the count restarts.
    [Fact]
    public void ANativeSession_TypedInto_RestartsTheCount()
    {
        RunWithApplication(() =>
        {
            using TerminalFixture ssh = TerminalFixture.Mount("native-typed", plinkLike: false, seed: 2);

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(ConnectFailureExitCode);
            PumpDispatcher();

            Assert.Equal(1, ssh.View.AutoReconnectAttempt);
        });
    }

    // The seed survives the attach: the attach does not restart the count, only the shell does.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSeed_SurvivesTheAttachOfATerminalSession(bool plinkLike)
    {
        RunWithApplication(() =>
        {
            using TerminalFixture ssh = TerminalFixture.Mount("seed-attach", plinkLike, seed: 2);

            Assert.Equal(2, ssh.View.AutoReconnectAttempt);
        });
    }

    // The built-in client has no process and no stderr: its shell is reached when its own data
    // event delivers a byte. The view's own markers must not count.
    [Fact]
    public void TheBuiltInClient_WithNoShellBytes_KeepsCounting()
    {
        RunWithApplication(() =>
        {
            using BuiltInFixture ssh = BuiltInFixture.Mount("builtin-silent", seed: 1, shellText: null);

            ssh.Release();
            ssh.AwaitDisconnect();
            PumpDispatcher();

            Assert.Equal(2, ssh.View.AutoReconnectAttempt);
        });
    }

    [Fact]
    public void TheBuiltInClient_ThatDeliveredAShellChunk_RestartsTheCount()
    {
        RunWithApplication(() =>
        {
            using BuiltInFixture ssh = BuiltInFixture.Mount("builtin-shell", seed: 2, shellText: ShellText);

            ssh.Release();
            ssh.AwaitDisconnect();
            PumpDispatcher();

            Assert.Equal(1, ssh.View.AutoReconnectAttempt);
        });
    }

    // The queued attempt is applied by the real manager to every kind of terminal view, which is
    // what carries it across ad hoc, Telnet and pane reconnects.
    [Theory]
    [InlineData("TELNET")]
    [InlineData("SSH")]
    public void TheManager_AppliesAQueuedAttempt_ToATerminalView(string connectionType)
    {
        RunWithApplication(() =>
        {
            using TerminalFixture ssh = TerminalFixture.Mount(
                "queued-terminal-" + connectionType,
                plinkLike: false,
                seed: 2,
                connectionType: connectionType);

            Assert.Equal(2, ssh.View.AutoReconnectAttempt);
        });
    }

    [Fact]
    public void TheManager_AppliesAQueuedAttempt_ToABuiltInClientView()
    {
        RunWithApplication(() =>
        {
            using BuiltInFixture ssh = BuiltInFixture.Mount("queued-builtin", seed: 2, shellText: null);

            Assert.Equal(2, ssh.View.AutoReconnectAttempt);
        });
    }

    private static AppSettings AutoReconnectSettings() => new()
    {
        SshAutoReconnect = true,
        SshConnectTimeExitWindowSeconds = ZeroWindowSeconds
    };

    private static ServiceProvider CreateHostServices() => new ServiceCollection()
        .AddSingleton<IUiDispatcher, WpfUiDispatcher>()
        .AddSingleton<IRemoteClipboardService, RemoteClipboardService>()
        .AddSingleton<IHostKeyVerifier>(RejectingHostKeyVerifier.Instance)
        .BuildServiceProvider();

    private static void SeedConnected(ConnectionStateMachine machine, string sessionId)
    {
        Assert.True(machine.TryTransition(sessionId, ConnectionState.Initializing));
        Assert.True(machine.TryTransition(sessionId, ConnectionState.ValidatingConfig));
        Assert.True(machine.TryTransition(sessionId, ConnectionState.LaunchingSsh));
        Assert.True(machine.TryTransition(sessionId, ConnectionState.Connected));
    }

    private static EmbeddedSessionManager CreateManager(ConnectionStateMachine machine)
    {
        LocalizationManager localizer = new();
        Task.Run(() => localizer.LoadAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "locales"), "en"))
            .GetAwaiter()
            .GetResult();
        return new EmbeddedSessionManager(
            localizer,
            new ConnectionViewModelCloseTests.TrackingDialogService(confirmResult: true),
            new Heimdall.Ssh.HostKeyStore(),
            machine,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            AlwaysAvailableToolAvailability.Instance);
    }

    private static void PumpDispatcher()
    {
        for (int round = 0; round < 3; round++)
        {
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
        }
    }

    private static void RunWithApplication(Action action)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            bool suppressedBefore = App.SuppressProductLifecycle;
            App.SuppressProductLifecycle = true;
            try
            {
                Assert.Null(Application.Current);
                App application = new();
                application.InitializeComponent();
                using ServiceProvider hostServices = CreateHostServices();
                application.HostServices = hostServices;
                try
                {
                    action();
                }
                finally
                {
                    ResetApplicationSingletonForTest(application);
                }
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                App.SuppressProductLifecycle = suppressedBefore;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private static void ResetApplicationSingletonForTest(App application)
    {
        Assert.Same(application, Application.Current);
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        FieldInfo? appInstance = typeof(Application).GetField("_appInstance", flags);
        FieldInfo? appCreated = typeof(Application).GetField("_appCreatedInThisAppDomain", flags);
        FieldInfo? isShuttingDown = typeof(Application).GetField("_isShuttingDown", flags);
        Assert.NotNull(appInstance);
        Assert.NotNull(appCreated);
        Assert.NotNull(isShuttingDown);
        appInstance.SetValue(null, null);
        appCreated.SetValue(null, false);
        isShuttingDown.SetValue(null, false);
        Assert.Null(Application.Current);
    }

    private static SessionTabViewModel NewTab(string sessionId, string connectionType)
    {
        SessionPaneModel pane = new()
        {
            PaneId = sessionId + "-pane",
            ServerId = sessionId,
            OriginalServerId = "inventory-" + sessionId,
            Title = sessionId,
            ConnectionType = connectionType,
            Status = "Connected"
        };
        return new SessionTabViewModel { RootContent = pane };
    }

    private sealed class TerminalFixture : IDisposable
    {
        private TerminalFixture(EmbeddedSshView view, ShellTerminalSession terminal)
        {
            View = view;
            Terminal = terminal;
        }

        public EmbeddedSshView View { get; }

        public ShellTerminalSession Terminal { get; }

        public static TerminalFixture Mount(
            string sessionId,
            bool plinkLike,
            int seed,
            string connectionType = "SSH")
        {
            ConnectionStateMachine machine = new();
            SeedConnected(machine, sessionId);
            EmbeddedSessionManager manager = CreateManager(machine);
            SessionTabViewModel tab = NewTab(sessionId, connectionType);
            ShellTerminalSession terminal = plinkLike ? new PlinkLikeTerminalSession() : new ShellTerminalSession();
            EmbeddedSessionManager.QueueReconnectAttempt(tab, seed);
            EmbeddedSshView view = Assert.IsType<EmbeddedSshView>(manager.CreateHostControl(
                tab,
                sessionId,
                connectionType,
                new TerminalSessionResult(terminal),
                AutoReconnectSettings()));
            return new TerminalFixture(view, terminal);
        }

        public FrameworkElement Element(string name)
            => Assert.IsAssignableFrom<FrameworkElement>(View.FindName(name));

        public void Dispose() => View.Dispose();
    }

    private sealed class BuiltInFixture : IDisposable
    {
        private readonly TaskCompletionSource _gate;
        private readonly TaskCompletionSource _disconnected;

        private BuiltInFixture(EmbeddedSshView view, TaskCompletionSource gate, TaskCompletionSource disconnected)
        {
            View = view;
            _gate = gate;
            _disconnected = disconnected;
        }

        public EmbeddedSshView View { get; }

        public static BuiltInFixture Mount(string sessionId, int seed, string? shellText)
        {
            ConnectionStateMachine machine = new();
            SeedConnected(machine, sessionId);
            EmbeddedSessionManager manager = CreateManager(machine);
            SessionTabViewModel tab = NewTab(sessionId, "SSH");

            // The gate holds the stream until the view has attached, so the chunk and the
            // transport failure are read after its subscriptions exist.
            TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
            GatedShellStream stream = new(gate.Task, shellText);
            SshShellSession session = new(null, TransportFor(stream));
            Task.Run(() => session.ConnectAsync(
                    new SshConnectionParams { Host = "example.test", Port = 22, Username = "user", Password = "secret" },
                    new Heimdall.Ssh.HostKeyStore(),
                    NeverAskedVerifier.Instance))
                .GetAwaiter()
                .GetResult();

            EmbeddedSessionManager.QueueReconnectAttempt(tab, seed);
            EmbeddedSshView view = Assert.IsType<EmbeddedSshView>(manager.CreateHostControl(
                tab,
                sessionId,
                "SSH",
                new SshSessionResult(session),
                AutoReconnectSettings()));
            session.Disconnected += _ => disconnected.TrySetResult();
            return new BuiltInFixture(view, gate, disconnected);
        }

        public void Release() => _gate.TrySetResult();

        public void AwaitDisconnect() => Assert.True(_disconnected.Task.Wait(DisconnectBackstop));

        public void Dispose() => View.Dispose();

        private static SshShellSession.Transport TransportFor(ISshShellStream stream) =>
            SshShellSession.Transport.Default with
            {
                ResolveHostKeyAsync = static (parameters, _, _, _) => Task.FromResult(
                    new PinnedFingerprintVerifier(parameters.Host, parameters.Port, "SHA256:pinned")),
                CreateClient = static _ => new ConnectedFakeSshClient(),
                ConnectAsync = static (_, _) => Task.CompletedTask,
                CreateShellStream = (_, _, _) => stream
            };
    }

    /// <summary>
    /// Holds its first read until the gate opens, then returns the scripted shell text if there is
    /// any, and then fails like a connection that dropped.
    /// </summary>
    private sealed class GatedShellStream(Task gate, string? shellText) : ISshShellStream
    {
        private bool _textDelivered;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            await gate.WaitAsync(cancellationToken);
            if (shellText is not null && !_textDelivered)
            {
                _textDelivered = true;
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(shellText);
                bytes.CopyTo(buffer);
                return bytes.Length;
            }

            throw new SshConnectionException("Connection lost",
                Renci.SshNet.Messages.Transport.DisconnectReason.ConnectionLost);
        }

        public void Write(byte[] data, int offset, int count)
        {
        }

        public void Flush()
        {
        }

        public void ChangeWindowSize(uint columns, uint rows, uint width, uint height)
        {
        }

        public void Close()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class ConnectedFakeSshClient : SshClient
    {
        public ConnectedFakeSshClient()
            : base(new ConnectionInfo("example.test", 22, "user", new NoneAuthenticationMethod("user")))
        {
        }

        public override bool IsConnected => true;
    }

    private sealed class NeverAskedVerifier : IHostKeyVerifier
    {
        public static NeverAskedVerifier Instance { get; } = new();

        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("The host key is pinned before the handshake in these tests.");
    }

    /// <summary>A native-like process session: it reports no remote-output signal of its own.</summary>
    private class ShellTerminalSession : ITerminalSession
    {
        public event Action<ReadOnlyMemory<byte>>? DataReceived;

        public event Action<int>? ProcessExited;

        public bool IsRunning { get; private set; } = true;

        public int? ProcessId => IsRunning ? 1234 : null;

        public Dictionary<string, string>? EnvironmentVariables { get; set; }

        public bool RemoteOutputSeen { get; set; }

        public Task StartAsync(
            string executable,
            string arguments,
            int columns = 80,
            int rows = 24,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public void Write(ReadOnlySpan<byte> data)
        {
        }

        public void Write(string text)
        {
        }

        public void Resize(int columns, int rows)
        {
        }

        public void Kill()
        {
            IsRunning = false;
        }

        public void Dispose()
        {
            IsRunning = false;
        }

        public void RaiseData(byte[] data) => DataReceived?.Invoke(data);

        public void RaiseProcessExited(int exitCode)
        {
            IsRunning = false;
            ProcessExited?.Invoke(exitCode);
        }
    }

    /// <summary>A plink-like session: standard output is the remote shell, and says so.</summary>
    private sealed class PlinkLikeTerminalSession : ShellTerminalSession, IRemoteOutputSource
    {
        public bool HasReceivedRemoteOutput => RemoteOutputSeen;
    }
}
