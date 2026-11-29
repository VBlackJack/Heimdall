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
/// A native OpenSSH (ssh.exe, ConPTY) terminal session that exits with an error inside the connect
/// window, before anything was typed, is not retried automatically: the attach restarts the attempt
/// count, so the retry would otherwise loop without end. A plink pipe session was already covered;
/// these tests drive the real view with a fake process-backed session that is not a pipe session.
/// </summary>
/// <remarks>
/// The fake session stands for the native session at the seam the view reads (any attached terminal
/// session). Nothing here runs a real ssh.exe.
/// </remarks>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class NativeSshProcessExitReconnectTests
{
    private const int ConnectFailureExitCode = 255;
    private const byte TypedByte = 0x61;
    private const string PasswordlessSentenceFragment = "started without a password";

    [Fact]
    public void ExitInsideTheConnectWindowWithNoInput_IsNotRetriedAutomatically()
    {
        RunWithApplication(() =>
        {
            using NativeSshFixture ssh = NativeSshFixture.Mount("native-no-input", credentialFree: false);

            ssh.Terminal.RaiseProcessExited(ConnectFailureExitCode);
            PumpDispatcher();

            Assert.Equal(0, ssh.View.AutoReconnectAttempt);
            Assert.Equal(Visibility.Visible, ssh.Element("ReconnectOverlay").Visibility);
            Assert.NotEqual(Visibility.Visible, ssh.Element("AutoReconnectOverlay").Visibility);
        });
    }

    [Fact]
    public void ExitAfterTheUserTyped_StillStartsTheAutoReconnectCountdown()
    {
        RunWithApplication(() =>
        {
            using NativeSshFixture ssh = NativeSshFixture.Mount("native-typed", credentialFree: false);

            ssh.View.WriteBytes([TypedByte]);
            ssh.Terminal.RaiseProcessExited(ConnectFailureExitCode);
            PumpDispatcher();

            Assert.Equal(1, ssh.View.AutoReconnectAttempt);
            Assert.Equal(Visibility.Visible, ssh.Element("AutoReconnectOverlay").Visibility);
        });
    }

    [Fact]
    public void CredentialFreeExitInsideTheWindow_OnANonPlinkSession_GetsNoPasswordlessAdvice()
    {
        RunWithApplication(() =>
        {
            using NativeSshFixture ssh = NativeSshFixture.Mount("native-credential-free", credentialFree: true);

            ssh.Terminal.RaiseProcessExited(ConnectFailureExitCode);
            PumpDispatcher();

            TextBlock detail = Assert.IsType<TextBlock>(ssh.View.FindName("ReconnectDetailText"));
            Assert.DoesNotContain(PasswordlessSentenceFragment, detail.Text, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// What the views resolve from <c>App.Services</c>: nothing that holds the user's profile or
    /// reaches the network. Built per application, on its thread.
    /// </summary>
    private static ServiceProvider CreateHostServices() => new ServiceCollection()
        .AddSingleton<IUiDispatcher, WpfUiDispatcher>()
        .AddSingleton<IRemoteClipboardService, RemoteClipboardService>()
        .AddSingleton<IHostKeyVerifier>(RejectingHostKeyVerifier.Instance)
        .BuildServiceProvider();

    private static void SeedConnected(ConnectionStateMachine machine, string sessionId, ConnectionState launching)
    {
        Assert.True(machine.TryTransition(sessionId, ConnectionState.Initializing));
        Assert.True(machine.TryTransition(sessionId, ConnectionState.ValidatingConfig));
        Assert.True(machine.TryTransition(sessionId, launching));
        Assert.True(machine.TryTransition(sessionId, ConnectionState.Connected));
    }

    private static EmbeddedSessionManager CreateManager(ConnectionStateMachine machine)
    {
        // English strings, so a hint the pane formats can be read back from the panel.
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
            // WPF queues the startup event from the App constructor, and these tests pump the
            // dispatcher: without the switch the product startup runs in the test process,
            // against the developer's own data root.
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

    private sealed class NativeSshFixture : IDisposable
    {
        private NativeSshFixture(EmbeddedSshView view, RaisingTerminalSession terminal)
        {
            View = view;
            Terminal = terminal;
        }

        public EmbeddedSshView View { get; }

        public RaisingTerminalSession Terminal { get; }

        public static NativeSshFixture Mount(string sessionId, bool credentialFree)
        {
            ConnectionStateMachine machine = new();
            SeedConnected(machine, sessionId, ConnectionState.LaunchingSsh);
            EmbeddedSessionManager manager = CreateManager(machine);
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
            RaisingTerminalSession terminal = new();
            EmbeddedSshView view = Assert.IsType<EmbeddedSshView>(manager.CreateHostControl(
                tab,
                pane.Title,
                pane.ConnectionType,
                new TerminalSessionResult(terminal) { CredentialFreeLaunch = credentialFree },
                new AppSettings { SshAutoReconnect = true }));
            pane.HostControl = view;
            return new NativeSshFixture(view, terminal);
        }

        public FrameworkElement Element(string name)
            => Assert.IsAssignableFrom<FrameworkElement>(View.FindName(name));

        public void Dispose() => View.Dispose();
    }

    private sealed class RaisingTerminalSession : ITerminalSession
    {
        public event Action<ReadOnlyMemory<byte>>? DataReceived
        {
            add { }
            remove { }
        }

        public event Action<int>? ProcessExited;

        public bool IsRunning { get; private set; } = true;

        public int? ProcessId => IsRunning ? 1234 : null;

        public Dictionary<string, string>? EnvironmentVariables { get; set; }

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
