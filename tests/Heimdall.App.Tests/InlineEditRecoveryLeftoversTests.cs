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
using System.Text;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Core.StateMachine;
using Heimdall.Core.Utilities;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// Leftovers of the inline edit recovery: a failed split-pane reconnect must not leave its notice
/// suffix for the next connection of that profile, and the copy kept in the editor folder must not
/// carry the remote file name.
/// </summary>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditRecoveryLeftoversTests : IDisposable
{
    private const string ProfileA = "a-profile-that-is-gone";
    private const string ProfileB = "another-profile";
    private const string SecretRemoteName = "SECRETREMOTENAME.conf";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-recovery-leftovers-" + Guid.NewGuid().ToString("N"));

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly QueueDispatcher _dispatcher = new();
    private readonly TunnelManager _tunnels = new();
    private readonly ConfigManager _config;
    private readonly EmbeddedSessionManager _manager = new(
        null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, AlwaysAvailableToolAvailability.Instance);

    public InlineEditRecoveryLeftoversTests()
    {
        FileLogger.SetEnabled(true);
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        _config = new ConfigManager(_root);
    }

    public void Dispose()
    {
        _manager.Dispose();
        _tunnels.Dispose();
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temporary folder the next run cleans up.
        }
    }

    [Fact]
    public async Task ForgettingTheSuffix_DropsItForItsProfile()
    {
        InlineEditRecovery recovery = NewRecovery(new RecoveredEditStore(_root));
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA));
        _dispatcher.RunQueued();

        recovery.ForgetReconnectSuffix(ProfileA);

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task ForgettingTheSuffixOfAnotherProfile_KeepsIt()
    {
        InlineEditRecovery recovery = NewRecovery(new RecoveredEditStore(_root));
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA));
        _dispatcher.RunQueued();

        recovery.ForgetReconnectSuffix(ProfileB);

        Assert.NotNull(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task AFailedSplitPaneReconnect_LeavesNoSuffixForTheNextConnectionOfThatProfile()
    {
        InlineEditRecovery recovery = NewRecovery(new RecoveredEditStore(_root));
        _manager.EditRecovery = recovery;
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA));
        _dispatcher.RunQueued();
        SplitService split = NewSplitService();
        (SessionTabViewModel tab, SessionPaneModel pane) = NewTab();

        await split.ReconnectPaneAsync(tab, pane.PaneId);

        Assert.Equal(SessionStatusTokens.Error, pane.Status);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task AReconnectThatFailsBeforeTheNoticeRuns_StoresNoSuffixAfterwards()
    {
        InlineEditRecovery recovery = NewRecovery(new RecoveredEditStore(_root));
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA));

        recovery.ForgetReconnectSuffix(ProfileA);
        _dispatcher.RunQueued();

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task AFailedSplitPaneReconnect_BeforeTheNoticeRuns_LeavesNoSuffix()
    {
        InlineEditRecovery recovery = NewRecovery(new RecoveredEditStore(_root));
        _manager.EditRecovery = recovery;
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA));
        SplitService split = NewSplitService();
        (SessionTabViewModel tab, SessionPaneModel pane) = NewTab();

        await split.ReconnectPaneAsync(tab, pane.PaneId);
        _dispatcher.RunQueued();

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task AHandlerFailureWithADiagnostic_LeavesNoSuffix()
    {
        InlineEditRecovery recovery = NewRecovery(new RecoveredEditStore(_root));
        _manager.EditRecovery = recovery;
        await SaveProfileAsync();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA));
        _dispatcher.RunQueued();
        SplitService split = NewSplitService(new FailingConnectionService(withDiagnostic: true));
        (SessionTabViewModel tab, SessionPaneModel pane) = NewTab();

        await split.ReconnectPaneAsync(tab, pane.PaneId);

        Assert.Equal(SessionStatusTokens.Error, pane.Status);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task AReconnectThatStopsOnAQuestion_LeavesNoSuffix()
    {
        InlineEditRecovery recovery = NewRecovery(new RecoveredEditStore(_root));
        _manager.EditRecovery = recovery;
        await SaveProfileAsync();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA));
        _dispatcher.RunQueued();
        SplitService split = NewSplitService(new FailingConnectionService(withDiagnostic: false));
        (SessionTabViewModel tab, SessionPaneModel pane) = NewTab();
        BackgroundPromptRecorder recorder = new() { SignInNeeded = true };

        await split.ReconnectPaneAsync(tab, pane.PaneId, recorder);

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task TheCopyKeptInTheEditorFolder_DoesNotCarryTheRemoteFileName()
    {
        string folder = Path.Combine(_root, "editor");
        Directory.CreateDirectory(folder);
        string dataRoot = Path.Combine(_root, "failing-root");
        string storeFolder = ApplicationDataPathResolver.GetRecoveredEditsDirectory(dataRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(storeFolder)!);
        File.WriteAllText(storeFolder, "not a directory");
        InlineEditRecovery recovery = NewRecovery(new RecoveredEditStore(dataRoot));
        RemoteTextDocument document = await ReadDocumentAsync();

        InlineEditKeepResult result = recovery.Keep(Request(document, ProfileA, editorFolder: folder));

        Assert.Equal(InlineEditKeepOutcome.KeptInEditorFolder, result.Outcome);
        string name = Path.GetFileName(Assert.Single(Directory.GetFiles(folder)));
        Assert.DoesNotContain("SECRETREMOTENAME", name, StringComparison.Ordinal);
        Assert.StartsWith("unsaved-", name, StringComparison.Ordinal);
        Assert.EndsWith(".txt", name, StringComparison.Ordinal);
    }

    private InlineEditRecovery NewRecovery(RecoveredEditStore store)
        => new(
            store,
            _dispatcher,
            new LocalizationManager(),
            () => false,
            () => false)
        {
            SetStatusText = _ => { },
        };

    private (SessionTabViewModel Tab, SessionPaneModel Pane) NewTab()
    {
        SessionPaneModel pane = new()
        {
            PaneId = "pane-under-test",
            HostControl = new DisposableHost(),
            OriginalServerId = ProfileA,
            ConnectionType = "SSH",
        };
        SessionTabViewModel tab = new()
        {
            RootContent = new SplitContainerModel
            {
                First = pane,
                Second = new SessionPaneModel { PaneId = "sibling", ConnectionType = "TOOL:NOTES" },
                Orientation = SplitOrientation.Horizontal,
            },
        };
        return (tab, pane);
    }

    private Task SaveProfileAsync()
        => _config.SaveServersAsync(
        [
            new ServerProfileDto { Id = ProfileA, DisplayName = "Server A", ConnectionType = "SSH" },
        ]);

    private SplitService NewSplitService(IConnectionService? connectionService = null)
        => new(
            _config,
            new LocalizationManager(),
            new ConnectionStateMachine(),
            _tunnels,
            _manager,
            connectionService!,
            new ToolRegistry(),
            null!,
            new PaneCloseArbiter(),
            AlwaysAvailableToolAvailability.Instance);

    private static InlineEditKeepRequest Request(
        RemoteTextDocument document,
        string profileId,
        string? editorFolder = null)
        => new(
            "typed text",
            profileId,
            "Pane title",
            "host.example",
            "/remote/" + SecretRemoteName,
            SecretRemoteName,
            document,
            DisconnectReason.ReconnectInitiated,
            editorFolder,
            null)
        {
            PaneId = "pane-under-test",
        };

    private async Task<RemoteTextDocument> ReadDocumentAsync()
    {
        string path = Path.Combine(_root, "read-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes("downloaded content"));
        return await RemoteTextFileCodec.ReadAsync(path);
    }

    private sealed class FailingConnectionService(bool withDiagnostic) : IConnectionService
    {
        public AppSettings? CurrentSettings => null;

        public PreflightResult RunPreflight(ServerProfileDto server, AppSettings settings)
            => PreflightResult.Ok();

        public Task<ConnectionResult> ConnectSshAsync(
            ServerProfileDto server,
            AppSettings settings,
            CancellationToken ct = default)
            => Task.FromResult(new ConnectionResult(
                false,
                "refused",
                null,
                withDiagnostic
                    ? new SessionDiagnostic(SessionFailureStage.GenericFailure, "ErrorSplitSessionFailed", Detail: null)
                    : null));

        public Task<ConnectionResult> ConnectRdpAsync(
            ServerProfileDto server,
            AppSettings settings,
            CancellationToken ct = default,
            RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
            => Task.FromException<ConnectionResult>(new NotSupportedException());

        public Task<ConnectionResult> ConnectSftpAsync(ServerProfileDto server, AppSettings settings, CancellationToken ct = default)
            => Task.FromException<ConnectionResult>(new NotSupportedException());

        public Task<ConnectionResult> ConnectVncAsync(ServerProfileDto server, AppSettings settings, CancellationToken ct = default)
            => Task.FromException<ConnectionResult>(new NotSupportedException());

        public Task<ConnectionResult> ConnectWebAsync(ServerProfileDto server, AppSettings settings, CancellationToken ct = default)
            => Task.FromException<ConnectionResult>(new NotSupportedException());

        public Task<ConnectionResult> ConnectTelnetAsync(ServerProfileDto server, AppSettings settings, CancellationToken ct = default)
            => Task.FromException<ConnectionResult>(new NotSupportedException());

        public Task<ConnectionResult> ConnectFtpAsync(ServerProfileDto server, AppSettings settings, CancellationToken ct = default)
            => Task.FromException<ConnectionResult>(new NotSupportedException());

        public Task<ConnectionResult> ConnectCitrixAsync(ServerProfileDto server, AppSettings settings, CancellationToken ct = default)
            => Task.FromException<ConnectionResult>(new NotSupportedException());

        public Task<ConnectionResult> ConnectLocalShellAsync(ServerProfileDto server, AppSettings settings, CancellationToken ct = default)
            => Task.FromException<ConnectionResult>(new NotSupportedException());

        public Task<ConnectionResult> ConnectWinRmAsync(ServerProfileDto server, AppSettings settings, CancellationToken ct = default)
            => Task.FromException<ConnectionResult>(new NotSupportedException());

        public void Dispose()
        {
        }
    }

    private sealed class DisposableHost : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class QueueDispatcher : IUiDispatcher
    {
        private readonly List<Action> _queue = [];
        private readonly List<TaskCompletionSource> _completions = [];

        public void RunQueued()
        {
            List<Action> pending = [.. _queue];
            _queue.Clear();
            foreach (TaskCompletionSource completion in _completions)
            {
                completion.TrySetResult();
            }

            _completions.Clear();
            foreach (Action action in pending)
            {
                action();
            }
        }

        public void Invoke(Action action) => throw new NotSupportedException();

        public T Invoke<T>(Func<T> func) => throw new NotSupportedException();

        public Task InvokeAsync(Action action)
        {
            _queue.Add(action);
            TaskCompletionSource completion = new();
            _completions.Add(completion);
            return completion.Task;
        }

        public Task InvokeAsync(Func<Task> action) => throw new NotSupportedException();

        public bool CheckAccess() => false;
    }
}
