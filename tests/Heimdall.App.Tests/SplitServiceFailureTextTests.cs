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

using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Threading;
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A failed split or pane reconnect used to show the exception text in the status line, store it as
/// the pane diagnostic detail, and write it (with the profile display name) to the log. These tests
/// pin the replacement: the status is the localized sentence alone, the diagnostic detail is a fixed
/// localized sentence, and the log carries the exception type and HResult only.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class SplitServiceFailureTextTests : IDisposable
{
    private const string SecretText = "secret-library-text-9f3a";
    private const string ProfileName = "Confidential Profile Name";

    private readonly string _tempDir;
    private readonly string _logDir;
    private readonly ConfigManager _configManager;
    private readonly LocalizationManager _localizer = new();
    private readonly ConnectionStateMachine _connectionSm = new();
    private readonly TunnelManager _tunnelManager = new();
    private readonly RecordingDialogService _dialog = new();
    private string _rdpMode = "Embedded";
    private ObservableCollection<SessionTabViewModel>? _active;

    public SplitServiceFailureTextTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"heimdall-split-text-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_tempDir, "config"));
        _logDir = Path.Combine(_tempDir, "log");
        Directory.CreateDirectory(_logDir);
        _configManager = new ConfigManager(_tempDir);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDir, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        _tunnelManager.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* test cleanup */ }
        catch (UnauthorizedAccessException) { /* test cleanup */ }
    }

    [Fact]
    public async Task Split_WhenHostCreationFails_ShowsTheSentenceAloneAndLogsTypeOnly()
    {
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeSplitAsync(connect: _ => Task.FromResult(SessionCoordinatorPreMountTests.SuccessWithTerminalSession()),
                hostFails: true);

        await sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical, pane.PaneId);

        Assert.Equal(_localizer["ErrorSplitSessionFailed"], captured.Status);
        AssertLogIsTypeOnly("InvalidOperationException");
    }

    [Fact]
    public async Task Split_WhenTheConnectionThrows_ShowsTheSentenceAloneAndLogsTypeOnly()
    {
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeSplitAsync(connect: _ => Task.FromException<ConnectionResult>(new InvalidOperationException(SecretText)),
                hostFails: false);

        await sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical, pane.PaneId);

        Assert.Equal(_localizer["ErrorSplitSessionFailed"], captured.Status);
        AssertLogIsTypeOnly("InvalidOperationException");
    }

    [Fact]
    public async Task Reconnect_WhenHostCreationFails_UsesAFixedDetailAndTheSentenceAlone()
    {
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeReconnectAsync(connect: _ => Task.FromResult(SessionCoordinatorPreMountTests.SuccessWithTerminalSession()),
                hostFails: true);

        await sut.ReconnectPaneAsync(session, pane.PaneId);

        Assert.NotNull(pane.FailureDetails);
        Assert.Equal(_localizer["SshDialogOperationFailed"], pane.FailureDetails!.Detail);
        Assert.Equal(_localizer["ErrorSplitSessionFailed"], captured.Status);
    }

    [Fact]
    public async Task Reconnect_WhenHostCreationFails_LogsTypeOnly()
    {
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured _) =
            await ArrangeReconnectAsync(connect: _ => Task.FromResult(SessionCoordinatorPreMountTests.SuccessWithTerminalSession()),
                hostFails: true);

        await sut.ReconnectPaneAsync(session, pane.PaneId);

        AssertLogIsTypeOnly("InvalidOperationException");
    }

    [Fact]
    public async Task Reconnect_WhenTheConnectionThrows_UsesAFixedDetailAndLogsTypeOnly()
    {
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeReconnectAsync(connect: _ => Task.FromException<ConnectionResult>(new InvalidOperationException(SecretText)),
                hostFails: false);

        await sut.ReconnectPaneAsync(session, pane.PaneId);

        Assert.NotNull(pane.FailureDetails);
        Assert.Equal(_localizer["SshDialogOperationFailed"], pane.FailureDetails!.Detail);
        Assert.Equal(_localizer["ErrorSplitSessionFailed"], captured.Status);
        AssertLogIsTypeOnly("InvalidOperationException");
    }

    [Fact]
    public void CancelSession_WhenACallbackThrows_LogsTypeOnly()
    {
        SplitService sut = CreateSut(
            new ScriptedConnectionService(_ => Task.FromResult(new ConnectionResult(false, null, null))),
            new SessionCoordinatorPreMountTests.FakeEmbeddedSessionManager());
        SessionTabViewModel session = new();
        sut.RegisterSession(session);
        CancellationToken token = sut.GetSessionToken(session);
        using CancellationTokenRegistration registration =
            token.Register(() => throw new InvalidOperationException(SecretText));

        sut.CancelSession(session);

        AssertLogIsTypeOnly("AggregateException");
    }

    [Fact]
    public void CleanupOrphanedPane_WhenTheStateObserverThrows_LogsTypeOnly()
    {
        Exception thrown = new InvalidOperationException(SecretText);
        SplitService sut = CreateSut(
            new ScriptedConnectionService(_ => Task.FromResult(new ConnectionResult(false, null, null))),
            new SessionCoordinatorPreMountTests.FakeEmbeddedSessionManager());
        _connectionSm.TryTransition("srv-orphan", ConnectionState.Initializing);
        InstallStateObserverFault(thrown).Armed = true;

        sut.CleanupOrphanedPane("srv-orphan");

        AssertLoggedLine("Connection state teardown failed for orphaned server", thrown);
        AssertLogHasNoSecrets();
    }

    [Fact]
    public void CloseAllPanes_WhenTheStateObserverThrows_LogsTypeOnly()
    {
        Exception thrown = new InvalidOperationException(SecretText);
        SplitService sut = CreateSut(
            new ScriptedConnectionService(_ => Task.FromResult(new ConnectionResult(false, null, null))),
            new SessionCoordinatorPreMountTests.FakeEmbeddedSessionManager());
        SessionPaneModel pane = new() { ConnectionType = "SSH", ServerId = "srv-close-all", PaneId = "pane-close" };
        SessionTabViewModel session = new() { RootContent = pane };
        _connectionSm.TryTransition("srv-close-all", ConnectionState.Initializing);
        InstallStateObserverFault(thrown).Armed = true;

        PaneCloseResult result = sut.CloseAllPanes(session, CloseRequest.Silent(DisconnectReason.UserAction));

        Assert.True(result.IsClosed);
        AssertLoggedLine("Connection state teardown failed for pane", thrown);
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Reconnect_WhenReleasingTheOldStateThrows_LogsTypeOnly()
    {
        Exception thrown = new InvalidOperationException(SecretText);
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured _) =
            await ArrangeReconnectAsync(connect: _ => Task.FromResult(new ConnectionResult(false, null, null)),
                hostFails: false);
        _connectionSm.TryTransition("primary-runtime", ConnectionState.Initializing);
        InstallStateObserverFault(thrown).Armed = true;

        await sut.ReconnectPaneAsync(session, pane.PaneId);

        AssertLoggedLine("ReconnectPane pre-connect: failed to release old connection state", thrown);
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Reconnect_WhenTearingDownAFailedAttemptThrows_LogsTypeOnly()
    {
        Exception thrown = new InvalidOperationException(SecretText);
        StateObserverFault fault = InstallStateObserverFault(thrown);
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured _) =
            await ArrangeReconnectAsync(
                connect: _ =>
                {
                    fault.Armed = true;
                    return Task.FromResult(new ConnectionResult(false, null, null));
                },
                hostFails: false);

        await sut.ReconnectPaneAsync(session, pane.PaneId);

        AssertLoggedLine("ReconnectPane failure: failed to tear down the failed attempt state", thrown);
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Split_WhenDisposingTheFailedSessionThrows_LogsTypeOnly()
    {
        Exception thrown = new InvalidDataException(SecretText);
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeSplitAsync(
                connect: _ => Task.FromResult(new ConnectionResult(true, null, new ThrowingSessionResult(thrown))),
                hostFails: true);

        await sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical, pane.PaneId);

        Assert.Equal(_localizer["ErrorSplitSessionFailed"], captured.Status);
        AssertLoggedLine("Unexpected exception during host control disposal", thrown);
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Split_WhenTheConnectionFails_LogsNeitherTheNameNorTheErrorText()
    {
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeSplitAsync(connect: _ => Task.FromResult(new ConnectionResult(false, SecretText, null)),
                hostFails: false);

        await sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical, pane.PaneId);

        Assert.NotNull(captured.Status);
        Assert.Single(SplitTreeHelper.EnumerateLeaves(session.RootContent));
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Reconnect_WhenTheConnectionFails_LogsNeitherTheNameNorTheErrorText()
    {
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeReconnectAsync(connect: _ => Task.FromResult(new ConnectionResult(false, SecretText, null)),
                hostFails: false);

        await sut.ReconnectPaneAsync(session, pane.PaneId);

        Assert.NotNull(captured.Status);
        Assert.True(pane.HasFailureDetails);
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Split_WhenThePaneIsGoneAfterTheConnect_LogsNoName()
    {
        bool connected = false;
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeSplitAsync(
                connect: _ =>
                {
                    connected = true;
                    _active!.Clear();
                    return Task.FromResult(SessionCoordinatorPreMountTests.SuccessWithTerminalSession());
                },
                hostFails: false);

        await sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical, pane.PaneId);

        Assert.True(connected);
        Assert.Null(captured.Status);
        Assert.Contains("Cleaned up orphaned pane resources", ReadLog());
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Reconnect_WhenThePaneIsGoneAfterTheConnect_LogsNoName()
    {
        bool connected = false;
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeReconnectAsync(
                connect: _ =>
                {
                    connected = true;
                    _active!.Clear();
                    return Task.FromResult(SessionCoordinatorPreMountTests.SuccessWithTerminalSession());
                },
                hostFails: false);

        await sut.ReconnectPaneAsync(session, pane.PaneId);

        Assert.True(connected);
        Assert.Null(captured.Status);
        Assert.Contains("Cleaned up orphaned pane resources", ReadLog());
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Split_WhenItSucceeds_LogsNoName()
    {
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeSplitAsync(
                connect: _ => Task.FromResult(SessionCoordinatorPreMountTests.SuccessWithTerminalSession()),
                hostFails: false);

        await sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical, pane.PaneId);

        Assert.Null(captured.Status);
        Assert.Equal(2, SplitTreeHelper.EnumerateLeaves(session.RootContent).Count());
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Reconnect_WhenItStopsOnAQuestion_LogsNoName()
    {
        BackgroundPromptRecorder recorder = new() { SignInNeeded = true };
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeReconnectAsync(connect: _ => Task.FromResult(new ConnectionResult(false, null, null)),
                hostFails: false);

        await sut.ReconnectPaneAsync(session, pane.PaneId, recorder);

        Assert.NotNull(captured.Status);
        Assert.Equal(captured.Status, pane.Status);
        AssertLogHasNoSecrets();
    }

    [Fact]
    public async Task Split_WhenAnExternalRdpProfileIsForcedEmbedded_LogsNoNameAndStillTellsTheUser()
    {
        _rdpMode = "External";
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured _) =
            await ArrangeSplitAsync(
                connect: _ => Task.FromResult(SessionCoordinatorPreMountTests.SuccessWithTerminalSession()),
                hostFails: false);

        await sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical, pane.PaneId);

        Assert.Single(_dialog.InfoMessages);
        AssertLogHasNoSecrets();
    }

    private StateObserverFault InstallStateObserverFault(Exception thrown)
    {
        StateObserverFault fault = new(thrown);
        _connectionSm.StateChanged += fault.OnChange;
        return fault;
    }

    private void AssertLogHasNoSecrets()
    {
        string log = ReadLog();
        Assert.DoesNotContain(SecretText, log);
        Assert.DoesNotContain(ProfileName, log);
    }

    private void AssertLoggedLine(string marker, Exception thrown)
    {
        string detail = SshDialogFailureText.LogDetail(thrown);
        Assert.Contains(
            ReadLog().Split('\n'),
            line => line.Contains(marker, StringComparison.Ordinal)
                && line.Contains(detail, StringComparison.Ordinal));
    }

    private sealed class StateObserverFault(Exception thrown)
    {
        public bool Armed { get; set; }

        public void OnChange(ConnectionStateChange change)
        {
            if (Armed)
            {
                throw thrown;
            }
        }
    }

    private sealed class ThrowingSessionResult(Exception thrown) : ISessionResult, IDisposable
    {
        public void Dispose() => throw thrown;
    }

    private void AssertLogIsTypeOnly(string expectedType)
    {
        string log = ReadLog();
        Assert.Contains(expectedType, log);
        Assert.DoesNotContain(SecretText, log);
        Assert.DoesNotContain(ProfileName, log);
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        StringBuilder all = new();
        foreach (string file in Directory.GetFiles(_logDir, "heimdall_*.log"))
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            all.Append(reader.ReadToEnd());
        }

        return all.ToString();
    }

    private SplitService CreateSut(IConnectionService connectionService, IEmbeddedSessionManager sessionManager)
        => new(
            _configManager,
            _localizer,
            _connectionSm,
            _tunnelManager,
            sessionManager,
            connectionService,
            new ToolRegistry(),
            dialogService: _dialog,
            closeArbiter: new PaneCloseArbiter(),
            toolAvailability: AlwaysAvailableToolAvailability.Instance);

    private async Task<(SplitService, SessionTabViewModel, SessionPaneModel, Captured)> ArrangeSplitAsync(
        Func<ServerProfileDto, Task<ConnectionResult>> connect,
        bool hostFails)
    {
        await SaveProfileAsync();
        SessionCoordinatorPreMountTests.FakeEmbeddedSessionManager manager = new();
        if (hostFails)
        {
            manager.CreateHostControlBehavior = (_, _) => throw new InvalidOperationException(SecretText);
        }

        SplitService sut = CreateSut(new ScriptedConnectionService(connect), manager);
        SessionPaneModel pane = new() { ConnectionType = "RDP", ServerId = "primary-runtime", PaneId = "pane-1" };
        SessionTabViewModel session = new() { RootContent = pane, Title = "Tab" };
        ObservableCollection<SessionTabViewModel> active = new() { session };
        sut.ActiveSessionsProvider = () => active;
        _active = active;
        Captured captured = new();
        sut.SetStatusText = s => captured.Status = s;
        return (sut, session, pane, captured);
    }

    private async Task<(SplitService, SessionTabViewModel, SessionPaneModel, Captured)> ArrangeReconnectAsync(
        Func<ServerProfileDto, Task<ConnectionResult>> connect,
        bool hostFails)
    {
        (SplitService sut, SessionTabViewModel session, SessionPaneModel pane, Captured captured) =
            await ArrangeSplitAsync(connect, hostFails);
        pane.OriginalServerId = "server-1";
        pane.Title = ProfileName;
        pane.HostControl = new DisposableHost();
        return (sut, session, pane, captured);
    }

    private async Task SaveProfileAsync()
    {
        await _configManager.SaveServersAsync(new List<ServerProfileDto>
        {
            new() { Id = "server-1", DisplayName = ProfileName, ConnectionType = "RDP", RdpMode = _rdpMode }
        });
    }

    private sealed class Captured
    {
        public string? Status { get; set; }
    }

    private sealed class DisposableHost : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class ScriptedConnectionService(Func<ServerProfileDto, Task<ConnectionResult>> connect)
        : IConnectionService
    {
        public AppSettings? CurrentSettings => null;

        public PreflightResult RunPreflight(ServerProfileDto server, AppSettings settings)
            => PreflightResult.Ok();

        public Task<ConnectionResult> ConnectSshAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectRdpAsync(
            ServerProfileDto server,
            AppSettings settings,
            CancellationToken ct = default,
            RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile) => connect(server);

        public Task<ConnectionResult> ConnectSftpAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectVncAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectWebAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectTelnetAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectFtpAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectCitrixAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectLocalShellAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectWinRmAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public void Dispose() { }
    }

    private sealed class RecordingDialogService : IDialogService
    {
        public Task<bool> ShowConfirmAsync(string title, string message, string severity = "info") =>
            Task.FromResult(false);

        public Task<bool?> ShowSaveDiscardCancelAsync(string title, string message) =>
            Task.FromResult<bool?>(null);

        public Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null) =>
            Task.FromResult<string?>(null);

        public Task<string?> ShowPasswordInputAsync(
            string title,
            string prompt,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<ServerDialogResult?> ShowServerDialogAsync(ServerDialogViewModel? editVm = null) =>
            Task.FromResult<ServerDialogResult?>(null);

        public Task<GatewayDialogResult?> ShowGatewayDialogAsync(GatewayDialogViewModel? editVm = null) =>
            Task.FromResult<GatewayDialogResult?>(null);

        public Task<ScheduledTaskDialogResult?> ShowScheduledTaskDialogAsync(
            ScheduledTaskDialogViewModel? editVm = null) =>
            Task.FromResult<ScheduledTaskDialogResult?>(null);

        public Task ShowPinDialogAsync(PinDialogViewModel viewModel) => Task.CompletedTask;

        public Task<PinSetupResult?> ShowPinSetupDialogAsync(PinSetupDialogViewModel viewModel) =>
            Task.FromResult<PinSetupResult?>(null);

        public Task<SnapshotRestoreDialogResult?> ShowSnapshotRestoreDialogAsync(
            SnapshotRestoreDialogViewModel viewModel) =>
            Task.FromResult<SnapshotRestoreDialogResult?>(null);

        public Task<RdpImportSelection?> ShowRdpImportDialogAsync(RdpImportDialogViewModel viewModel) =>
            Task.FromResult<RdpImportSelection?>(null);

        public Task<ImportOutcome?> ShowImportOpenSshConfigAsync(OpenSshParseResult parseResult) =>
            Task.FromResult<ImportOutcome?>(null);

        public Task<ImportOutcome?> ShowImportPuttySessionsAsync(PuttySessionParseResult parseResult) =>
            Task.FromResult<ImportOutcome?>(null);

        public Task<KnownHostsImportOutcome?> ShowImportKnownHostsAsync(KnownHostsImportPreview preview) =>
            Task.FromResult<KnownHostsImportOutcome?>(null);

        public Task ShowTrustedHostKeyDetailsAsync(TrustedHostKeyDetailsDialogViewModel viewModel) =>
            Task.CompletedTask;

        public Task<ImportKnownHostsConflictResolution?> ShowImportKnownHostsConflictAsync(
            ImportKnownHostsConflictDialogViewModel viewModel) =>
            Task.FromResult<ImportKnownHostsConflictResolution?>(null);

        public Task<CommandLibraryPickerResult?> ShowCommandLibraryPickerAsync(
            CommandLibraryPickerDialogViewModel viewModel,
            AutoPrefillContext? prefillContext = null,
            string? existingActionId = null,
            IReadOnlyDictionary<string, string>? existingValues = null) =>
            Task.FromResult<CommandLibraryPickerResult?>(null);

        public Task<int?> ShowBulkEditPortAsync(
            int count,
            int? initialPort,
            CancellationToken cancellationToken) =>
            Task.FromResult<int?>(null);

        public Task<string?> ShowBulkEditUsernameAsync(
            int count,
            string? initialUsername,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task<string?> ShowBulkEditPasswordAsync(
            int count,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public void ShowError(string title, string message)
        {
        }

        public List<string> InfoMessages { get; } = [];

        public void ShowInfo(string title, string message)
        {
            InfoMessages.Add(message);
        }

        public void ShowWarning(string title, string message)
        {
        }
    }
}
