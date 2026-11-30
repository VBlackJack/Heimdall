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
using Heimdall.App.Localization;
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
/// Plink always runs in batch mode, so a refusal that used to hang on a hidden console ends at once
/// and reaches the user as a classified "Authentication failed." with the reason. These tests drive
/// the real view with a fake process-backed session that keeps a standard error tail; the tails are
/// the lines the bundled Plink 0.83 printed in a live measurement.
/// </summary>
/// <remarks>Nothing here runs plink.</remarks>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class PlinkAlwaysBatchExitTests
{
    private const int PlinkFatalExitCode = 1;
    private const byte TypedByte = 0x61;

    private const string UsernameLine = "Using username \"someone\".";
    private const string BatchClosingLine = "FATAL ERROR: Cannot answer interactive prompts in batch mode";

    [Fact]
    public void ARefusedKeyOnAPasswordCapableServer_EndsAsAuthenticationFailed_WithTheKeyReason()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount(
                "batch-key",
                new StandardErrorTail([UsernameLine, "Server refused our key", BatchClosingLine], false),
                credentialFree: false);

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(0, ssh.View.AutoReconnectAttempt);
            Assert.Equal(ssh.Localize("SshAuthenticationFailedMessage"), ssh.Text("ReconnectMessageText"));
            string detail = ssh.Text("ReconnectDetailText");
            Assert.Contains(ssh.Localize("ErrorSshKeyRejected"), detail, StringComparison.Ordinal);
            Assert.DoesNotContain(
                ssh.Localize(SshLocalizationKeys.ErrorSshPasswordlessSignInFailed),
                detail,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void AWrongStoredPassword_EndsAsAuthenticationFailed_WithThePasswordReason_AndIsNotRetried()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount(
                "batch-password",
                new StandardErrorTail(
                    [UsernameLine, "Access denied", "FATAL ERROR: Configured password was not accepted"],
                    false),
                credentialFree: false);

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(0, ssh.View.AutoReconnectAttempt);
            Assert.Equal(ssh.Localize("SshAuthenticationFailedMessage"), ssh.Text("ReconnectMessageText"));
            Assert.Contains(
                ssh.Localize("ErrorSshPasswordRejected"),
                ssh.Text("ReconnectDetailText"),
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ASuccessfulSecondFactorTail_AtExitCodeOne_IsNotAnAuthenticationFailure()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount(
                "batch-success-tail",
                new StandardErrorTail([UsernameLine, "Further authentication required"], false),
                credentialFree: false);

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(1, ssh.View.AutoReconnectAttempt);
            Assert.Equal(ssh.Localize("SshDisconnectedMessage"), ssh.Text("ReconnectMessageText"));
        });
    }

    [Fact]
    public void AnInteractivePromptRefused_OnALaunchThatCarriedCredentials_SaysTheServerAskedForMore()
    {
        RunWithApplication(() =>
        {
            // The measured tail of a passphrase-protected key and of a second factor without a
            // stored answer: the batch closing line alone.
            using SshFixture ssh = SshFixture.Mount(
                "batch-prompt",
                new StandardErrorTail([UsernameLine, "Further authentication required", BatchClosingLine], false),
                credentialFree: false);

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            Assert.Equal(0, ssh.View.AutoReconnectAttempt);
            Assert.Equal(ssh.Localize("SshAuthenticationFailedMessage"), ssh.Text("ReconnectMessageText"));
            string detail = ssh.Text("ReconnectDetailText");
            Assert.Contains(
                ssh.Localize(SshLocalizationKeys.SshPlinkInteractivePromptRefused),
                detail,
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                ssh.Localize("ErrorSshKeyboardInteractiveNoPassword"),
                detail,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void AnInteractivePromptRefused_OnACredentialFreeLaunch_KeepsTheNoPasswordSentence()
    {
        RunWithApplication(() =>
        {
            using SshFixture ssh = SshFixture.Mount(
                "batch-prompt-credential-free",
                new StandardErrorTail([UsernameLine, BatchClosingLine], false),
                credentialFree: true);

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(PlinkFatalExitCode);
            PumpDispatcher();

            string detail = ssh.Text("ReconnectDetailText");
            Assert.Contains(
                ssh.Localize("ErrorSshKeyboardInteractiveNoPassword"),
                detail,
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                ssh.Localize(SshLocalizationKeys.SshPlinkInteractivePromptRefused),
                detail,
                StringComparison.Ordinal);
        });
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
            StandardErrorTail? tail,
            bool credentialFree)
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
