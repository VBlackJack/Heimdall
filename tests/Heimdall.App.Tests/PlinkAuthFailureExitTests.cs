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
using Heimdall.Terminal;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.Tests;

/// <summary>
/// A plink session that ends because the sign-in was refused says so, and is not retried; any other
/// end of the same session keeps the behaviour it had. These tests drive the real view with a fake
/// process-backed session that keeps a standard error tail.
/// </summary>
/// <remarks>Nothing here runs plink.</remarks>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class PlinkAuthFailureExitTests
{
    private const int PlinkFatalExitCode = 1;
    private const int OtherExitCode = 127;
    private const byte TypedByte = 0x61;
    private const string Newline = "\n";
    private static readonly TimeSpan PoolDrain = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan UiDrain = TimeSpan.FromMilliseconds(250);

    private static readonly string[] KeyRefusedLines =
    [
        "Using username \"someone\".",
        "Server refused our key",
        "FATAL ERROR: No supported authentication methods available (server sent: publickey)",
    ];

    private static readonly string[] NetworkLines =
    [
        "Using username \"someone\".",
        "FATAL ERROR: Network error: Connection reset by peer",
    ];

    [Fact]
    public void ARefusedKey_SaysAuthenticationFailed_AndIsNotRetried()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount("auth-key", "SSH", new StandardErrorTail(KeyRefusedLines, false));
            string keyRefused = ssh.Localize("ErrorSshKeyRejected");

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(0, ssh.View.AutoReconnectAttempt);
            Assert.Equal(Visibility.Visible, ssh.Element("ReconnectOverlay").Visibility);
            Assert.NotEqual(Visibility.Visible, ssh.Element("AutoReconnectOverlay").Visibility);
            Assert.Equal(ssh.Localize("SshAuthenticationFailedMessage"), ssh.Text("ReconnectMessageText"));
            string detail = ssh.Text("ReconnectDetailText");
            Assert.Contains(keyRefused, detail, StringComparison.Ordinal);
            Assert.Contains(
                ssh.Localize("SshDisconnectProcessExited").Replace("{0}", "1", StringComparison.Ordinal),
                detail,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ARefusedKey_ReportsTheSentenceAloneAsTheReasonTheSessionEnded()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount(
                "auth-reason",
                "SSH",
                new StandardErrorTail(KeyRefusedLines, false),
                credentialFree: true);
            List<string?> reasons = [];
            ssh.View.SessionEnded += reasons.Add;

            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            string? reason = Assert.Single(reasons);
            Assert.Equal(ssh.Localize("ErrorSshKeyRejected"), reason);
            Assert.DoesNotContain(Newline, reason, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ANetworkError_KeepsTheGenericHeadline_AndTheCountdown()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount("auth-network", "SSH", new StandardErrorTail(NetworkLines, false));

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(1, ssh.View.AutoReconnectAttempt);
            Assert.Equal(ssh.Localize("SshDisconnectedMessage"), ssh.Text("ReconnectMessageText"));
        });
    }

    [Fact]
    public void AnAuthenticationTail_FollowedByOutput_IsNotAnAuthenticationFailure()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount("auth-followed", "SSH", new StandardErrorTail(KeyRefusedLines, true));

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(1, ssh.View.AutoReconnectAttempt);
            Assert.Equal(ssh.Localize("SshDisconnectedMessage"), ssh.Text("ReconnectMessageText"));
        });
    }

    [Fact]
    public void AnExitCodeOtherThanOne_IsNeverClassified_AndTheTailIsNotRead()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount("auth-code", "SSH", new StandardErrorTail(KeyRefusedLines, false));

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(OtherExitCode);
            PumpDispatcher();

            Assert.Equal(0, ssh.Terminal.TailReads);
            Assert.Equal(1, ssh.View.AutoReconnectAttempt);
            Assert.Equal(ssh.Localize("SshDisconnectedMessage"), ssh.Text("ReconnectMessageText"));
        });
    }

    [Fact]
    public void AfterTheUserDisconnected_TheTailIsNotRead_AndTheHeadlineStaysGeneric()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount("auth-user", "SSH", new StandardErrorTail(KeyRefusedLines, false));

            ssh.Element("DisconnectButton").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(0, ssh.Terminal.TailReads);
            Assert.Equal(ssh.Localize("SshDisconnectedMessage"), ssh.Text("ReconnectMessageText"));
        });
    }

    [Fact]
    public void ALocalSession_NeverReadsTheTail()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount("auth-local", "LOCAL", new StandardErrorTail(KeyRefusedLines, false));

            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(0, ssh.Terminal.TailReads);
            Assert.Equal(ssh.Localize("SshDisconnectedMessage"), ssh.Text("ReconnectMessageText"));
        });
    }

    [Fact]
    public void ASessionWithoutATail_KeepsTheGenericEnd()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount("auth-no-tail", "SSH", tail: null);

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(1, ssh.View.AutoReconnectAttempt);
            Assert.Equal(ssh.Localize("SshDisconnectedMessage"), ssh.Text("ReconnectMessageText"));
        });
    }

    [Fact]
    public void TheDrainIsLongWhenTheExitArrivesOnAPoolThread_AndShortOnTheUiThread()
    {
        RunWithApplication(() =>
        {
            using SshFixture onUi = SshFixture.Mount("auth-drain-ui", "SSH", new StandardErrorTail(KeyRefusedLines, false));
            onUi.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();
            Assert.Equal(UiDrain, onUi.Terminal.LastDrainTimeout);

            using SshFixture onPool = SshFixture.Mount("auth-drain-pool", "SSH", new StandardErrorTail(KeyRefusedLines, false));
            Thread pool = new(() => onPool.Terminal.RaiseProcessExited(PlinkFatalExitCode));
            pool.Start();
            pool.Join();
            PumpDispatcher();
            Assert.Equal(PoolDrain, onPool.Terminal.LastDrainTimeout);
        });
    }

    [Fact]
    public void TheSourcePins_TheGateSitsBeforeTheReadAndTheFailureReachesTheClassification()
    {
        string exited = SourceStatements.Method(
            SourceStatements.ViewLogic(),
            "private void OnTerminalProcessExited(int exitCode)");
        SourceStatements.AssertStatementChain(
            exited,
            "SshFailureCode? authenticationFailure = ReadPlinkAuthenticationFailure(exitCode);");
        SourceStatements.AssertStatementChain(exited, "SshSessionDisconnectInfo disconnectInfo =");
        int readAt = exited.IndexOf("ReadPlinkAuthenticationFailure(exitCode);", StringComparison.Ordinal);
        int classifyAt = exited.IndexOf("SshSessionDisconnectInfo disconnectInfo =", StringComparison.Ordinal);
        Assert.True(readAt >= 0 && readAt < classifyAt, "The failure is read after the classification.");
        string classification = exited[classifyAt..];
        Assert.Contains("suppressAutoReconnect,", classification, StringComparison.Ordinal);
        Assert.Contains("authenticationFailure);", classification, StringComparison.Ordinal);

        string read = SourceStatements.Method(
            SourceStatements.ViewLogic(),
            "private SshFailureCode? ReadPlinkAuthenticationFailure(int exitCode)");
        SourceStatements.AssertStatementChain(read, "if (exitCode != PlinkFatalExitCode", "return null;");
        string fromGate = read[read.IndexOf("if (exitCode != PlinkFatalExitCode", StringComparison.Ordinal)..];
        string condition = fromGate[..fromGate.IndexOf('{', StringComparison.Ordinal)];
        Assert.Contains("_userInitiatedDisconnect", condition, StringComparison.Ordinal);
        Assert.Contains("IStandardErrorTailSource", condition, StringComparison.Ordinal);
        SourceStatements.AssertStatementChain(
            read,
            "Heimdall.Terminal.StandardErrorTail tail = tailSource.ReadStandardErrorTail(");
        SourceStatements.AssertStatementChain(read, "if (tail.OutputFollowedLastError)", "return null;");
    }

    [Fact]
    public void TheSourcePins_TheSessionEndsWithTheAuthenticationSentenceAlone()
    {
        string disconnected = SourceStatements.ViewLogic();
        int start = disconnected.IndexOf("SessionEnded?.Invoke(_userInitiatedDisconnect", StringComparison.Ordinal);
        Assert.True(start >= 0, "The end of the session is no longer reported from the disconnect handler.");
        string reported = disconnected[start..disconnected.IndexOf(");", start, StringComparison.Ordinal)];

        Assert.Contains("authenticationSentence", reported, StringComparison.Ordinal);
        Assert.DoesNotContain("panelReason", reported, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSourcePins_TheUserDisconnectFlagIsClearedBeforeTheExitSubscription()
    {
        string attach = SourceStatements.Method(
            SourceStatements.ViewLogic(),
            "public void AttachTerminalSession(");
        SourceStatements.AssertStatementChain(attach, "_userInitiatedDisconnect = false;");
        int reset = attach.IndexOf("_userInitiatedDisconnect = false;", StringComparison.Ordinal);
        int subscribe = attach.IndexOf("_terminalSession.ProcessExited +=", StringComparison.Ordinal);

        Assert.True(reset >= 0 && subscribe >= 0, "The attach no longer resets the flag or subscribes to the exit.");
        Assert.True(reset < subscribe, "The flag is cleared after the exit subscription, which can replay an earlier exit.");
    }

    private static ServiceProvider CreateHostServices() => new ServiceCollection()
        .AddSingleton<IUiDispatcher, WpfUiDispatcher>()
        .AddSingleton<IRemoteClipboardService, RemoteClipboardService>()
        .AddSingleton<IHostKeyVerifier>(RejectingHostKeyVerifier.Instance)
        .BuildServiceProvider();

    private static LocalizationManager CreateEnglishLocalizer()
    {
        LocalizationManager localizer = new();
        Task.Run(() => localizer.LoadAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "locales"), "en"))
            .GetAwaiter()
            .GetResult();
        return localizer;
    }

    private static EmbeddedSessionManager CreateManager(ConnectionStateMachine machine, LocalizationManager localizer)
        => new(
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

    /// <summary>Runs the dispatcher until every operation queued so far, and those they queue, has run.</summary>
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
            // The startup event is queued from the App constructor: without the switch the product
            // startup runs in the test process, against the developer's own data root.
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

    private sealed class SshFixture : IDisposable
    {
        private readonly LocalizationManager _localizer;

        private SshFixture(EmbeddedSshView view, TailTerminalSession terminal, LocalizationManager localizer)
        {
            View = view;
            Terminal = terminal;
            _localizer = localizer;
        }

        public EmbeddedSshView View { get; }

        public TailTerminalSession Terminal { get; }

        public static SshFixture Mount(
            string sessionId,
            string connectionType,
            StandardErrorTail? tail,
            bool credentialFree = false)
        {
            ConnectionStateMachine machine = new();
            Assert.True(machine.TryTransition(sessionId, ConnectionState.Initializing));
            Assert.True(machine.TryTransition(sessionId, ConnectionState.ValidatingConfig));
            Assert.True(machine.TryTransition(sessionId, ConnectionState.LaunchingSsh));
            Assert.True(machine.TryTransition(sessionId, ConnectionState.Connected));
            LocalizationManager localizer = CreateEnglishLocalizer();
            EmbeddedSessionManager manager = CreateManager(machine, localizer);
            SessionPaneModel pane = new()
            {
                PaneId = sessionId + "-pane",
                ServerId = sessionId,
                OriginalServerId = "inventory-" + sessionId,
                Title = sessionId,
                ConnectionType = "SSH",
                Status = "Connected"
            };
            SessionTabViewModel tab = new() { RootContent = pane };
            TailTerminalSession terminal = new(tail);
            EmbeddedSshView view = Assert.IsType<EmbeddedSshView>(manager.CreateHostControl(
                tab,
                pane.Title,
                "SSH",
                new TerminalSessionResult(terminal) { CredentialFreeLaunch = credentialFree },
                new AppSettings { SshAutoReconnect = true }));
            pane.HostControl = view;

            // The embedded terminal is built for the SSH type; the type is then read at the exit.
            pane.ConnectionType = connectionType;
            return new SshFixture(view, terminal, localizer);
        }

        public FrameworkElement Element(string name)
            => Assert.IsAssignableFrom<FrameworkElement>(View.FindName(name));

        public string Text(string name) => Assert.IsType<TextBlock>(View.FindName(name)).Text;

        public string Localize(string key) => _localizer[key];

        public void Dispose() => View.Dispose();
    }

    private sealed class TailTerminalSession : ITerminalSession, IStandardErrorTailSource
    {
        private readonly StandardErrorTail? _tail;

        public TailTerminalSession(StandardErrorTail? tail) => _tail = tail;

        public event Action<ReadOnlyMemory<byte>>? DataReceived
        {
            add { }
            remove { }
        }

        public event Action<int>? ProcessExited;

        public bool IsRunning { get; private set; } = true;

        public int? ProcessId => IsRunning ? 1234 : null;

        public Dictionary<string, string>? EnvironmentVariables { get; set; }

        public int TailReads { get; private set; }

        public TimeSpan? LastDrainTimeout { get; private set; }

        public StandardErrorTail ReadStandardErrorTail(TimeSpan drainTimeout)
        {
            TailReads++;
            LastDrainTimeout = drainTimeout;
            return _tail ?? StandardErrorTail.Empty;
        }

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

        public void RaiseProcessExited(int exitCode)
        {
            IsRunning = false;
            ProcessExited?.Invoke(exitCode);
        }
    }
}
