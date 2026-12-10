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
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Tests;

/// <summary>
/// The notices of a kept inline edit: the turn that mixes outcomes, the warning that goes with a
/// copy in the editor folder or a lost edit, what shutting down and a locked workspace hold back,
/// and the notice a split pane that reconnects finds in its own view.
/// </summary>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditKeptNoticeTests : IDisposable
{
    private const string TypedText = "typed after the file was opened";
    private const string FileName = "settings.conf";
    private const string NotAnEntryId = "not-an-entry-id";
    private const string PaneOne = "pane-one";
    private const string PaneTwo = "pane-two";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-kept-notice-" + Guid.NewGuid().ToString("N"));

    private readonly string _editorFolder;
    /// <summary>The idle interval of the other log tests: the test flushes explicitly before it reads.</summary>
    private const int IdleFlushIntervalMs = 60000;

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private bool _locked;
    private bool _shuttingDown;

    public InlineEditKeptNoticeTests()
    {
        FileLogger.SetEnabled(true);
        _editorFolder = Path.Combine(_root, "editor");
        Directory.CreateDirectory(_editorFolder);
    }

    public void Dispose()
    {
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

    // The mixed turn --------------------------------------------------------------------------

    [Fact]
    public async Task ALostEdit_IsSaidTogetherWithTheCountOfTheEditsKept()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = h.Recovery.Keep(Request(document));
        _ = h.Recovery.Keep(Request(document));
        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));
        h.Dispatcher.RunQueued();

        string expected = localizer[RecoveredEditLocaleKeys.LostStatus] + " "
            + localizer.FormatCount(2, RecoveredEditLocaleKeys.KeptStatusOne, RecoveredEditLocaleKeys.KeptStatus, 2);
        Assert.Equal(expected, Assert.Single(h.Shown));
    }

    [Fact]
    public async Task ACopyInTheEditorFolder_IsSaidTogetherWithTheCountOfTheEditsKept()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = h.Recovery.Keep(Request(document));
        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId, editorFolder: _editorFolder));
        h.Dispatcher.RunQueued();

        string expected = localizer[RecoveredEditLocaleKeys.KeptInEditorFolderStatus] + " "
            + localizer.FormatCount(1, RecoveredEditLocaleKeys.KeptStatusOne, RecoveredEditLocaleKeys.KeptStatus, 1);
        Assert.Equal(expected, Assert.Single(h.Shown));
    }

    // The warning -----------------------------------------------------------------------------

    [Fact]
    public async Task TheWarning_IsPostedAfterTheNotice_NeverShownInsideIt()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));
        Assert.Empty(h.Warnings);

        h.Dispatcher.RunQueued();
        _ = Assert.Single(h.Shown);
        Assert.Empty(h.Warnings);
        Assert.Equal(1, h.Dispatcher.Queued);

        h.Dispatcher.RunQueued();
        (string title, string message) = Assert.Single(h.Warnings);
        Assert.Equal(localizer[RecoveredEditLocaleKeys.WarningTitle], title);
        Assert.Equal(localizer[RecoveredEditLocaleKeys.LostStatus], message);
    }

    [Fact]
    public async Task ACopyInTheEditorFolder_GetsItsOwnWarningText()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId, editorFolder: _editorFolder));
        h.Dispatcher.RunQueued();
        h.Dispatcher.RunQueued();

        (_, string message) = Assert.Single(h.Warnings);
        Assert.Equal(localizer[RecoveredEditLocaleKeys.KeptInEditorFolderStatus], message);
    }

    [Fact]
    public async Task AKeptEdit_GetsNoWarning()
    {
        Harness h = NewHarness(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = h.Recovery.Keep(Request(document));
        h.Dispatcher.RunQueued();

        Assert.Equal(0, h.Dispatcher.Queued);
        Assert.Empty(h.Warnings);
    }

    [Fact]
    public async Task WithNoWarningHook_NothingIsPostedForAWarning()
    {
        Harness h = NewHarness(await EnglishAsync(), withWarningHook: false);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));
        h.Dispatcher.RunQueued();

        _ = Assert.Single(h.Shown);
        Assert.Equal(0, h.Dispatcher.Queued);
    }

    [Fact]
    public async Task TheWarning_IsHeldBackWhileTheWorkspaceIsLocked_AndShownOnceItIsUnlocked()
    {
        Harness h = NewHarness(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));
        h.Dispatcher.RunQueued();
        Assert.Equal(1, h.Dispatcher.Queued);

        _locked = true;
        h.Dispatcher.RunQueued();
        Assert.Empty(h.Warnings);

        _locked = false;
        h.Recovery.FlushQueuedNotices();
        h.Dispatcher.RunQueued();

        _ = Assert.Single(h.Warnings);
    }

    [Fact]
    public async Task TheWarning_IsNotShownOnceTheApplicationIsShuttingDown()
    {
        Harness h = NewHarness(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));
        h.Dispatcher.RunQueued();
        Assert.Equal(1, h.Dispatcher.Queued);

        _shuttingDown = true;
        h.Dispatcher.RunQueued();

        Assert.Empty(h.Warnings);
    }

    [Fact]
    public async Task ALostEditKeptWhileLocked_GivesExactlyOneWarning_OnUnlock()
    {
        Harness h = NewHarness(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));
        h.Dispatcher.RunQueued();
        _locked = true;
        h.Dispatcher.RunQueued();
        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));

        _locked = false;
        h.Recovery.FlushQueuedNotices();
        RunAll(h.Dispatcher);

        _ = Assert.Single(h.Warnings);
    }

    [Fact]
    public async Task WhileOneWarningIsOpen_AnotherTeardownGivesOneMoreAtMost_WhenItCloses()
    {
        int depth = 0;
        int deepest = 0;
        bool first = true;
        Harness? holder = null;
        RemoteTextDocument document = await ReadDocumentAsync();
        Harness h = NewHarness(
            await EnglishAsync(),
            whileWarningOpen: () =>
            {
                depth++;
                deepest = Math.Max(deepest, depth);
                if (first)
                {
                    first = false;
                    _ = holder!.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));
                    RunAll(holder.Dispatcher);
                }

                depth--;
            });
        holder = h;

        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));
        RunAll(h.Dispatcher);

        Assert.Equal(1, deepest);
        Assert.Equal(2, h.Warnings.Count);
    }

    // Shutting down ---------------------------------------------------------------------------

    [Fact]
    public async Task WhileShuttingDown_TheNoticeShowsNothing_AndTheLogCarriesTheCountsOnly()
    {
        string logDirectory = StartLogCapture();
        Harness h = NewHarness(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();
        _shuttingDown = true;

        _ = h.Recovery.Keep(Request(document, replaceEntryId: NotAnEntryId));
        h.Dispatcher.RunQueued();

        Assert.Empty(h.Shown);
        Assert.Empty(h.Warnings);
        Assert.Equal(0, h.Dispatcher.Queued);
        string log = ReadLog(logDirectory);
        Assert.Contains("skipped at shutdown: 0 kept, 0 in editor folder, 1 lost", log, StringComparison.Ordinal);
        Assert.DoesNotContain(FileName, log, StringComparison.Ordinal);
    }

    // The locked queue ------------------------------------------------------------------------

    [Fact]
    public async Task WhileLocked_NothingIsPosted_AndTheCountsAreFlushedOnUnlock_WithNoFileName()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();
        _locked = true;

        _ = h.Recovery.Keep(Request(document));
        _ = h.Recovery.Keep(Request(document));

        Assert.Equal(0, h.Dispatcher.Queued);
        Assert.Empty(h.Shown);

        h.Recovery.FlushQueuedNotices();
        Assert.Equal(0, h.Dispatcher.Queued);

        _locked = false;
        h.Recovery.FlushQueuedNotices();
        Assert.Equal(1, h.Dispatcher.Queued);
        h.Dispatcher.RunQueued();

        string text = Assert.Single(h.Shown);
        Assert.Equal(
            localizer.FormatCount(2, RecoveredEditLocaleKeys.KeptStatusOne, RecoveredEditLocaleKeys.KeptStatus, 2),
            text);
        Assert.DoesNotContain(FileName, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANoticeThatRunsAfterTheLock_KeepsItsCountsForTheUnlock()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = h.Recovery.Keep(Request(document));
        Assert.Equal(1, h.Dispatcher.Queued);

        _locked = true;
        h.Dispatcher.RunQueued();
        Assert.Empty(h.Shown);

        _ = h.Recovery.Keep(Request(document));
        Assert.Equal(0, h.Dispatcher.Queued);

        _locked = false;
        h.Recovery.FlushQueuedNotices();
        h.Dispatcher.RunQueued();

        Assert.Equal(
            localizer.FormatCount(2, RecoveredEditLocaleKeys.KeptStatusOne, RecoveredEditLocaleKeys.KeptStatus, 2),
            Assert.Single(h.Shown));
    }

    // The notice of a pane that comes back ----------------------------------------------------

    [Fact]
    public async Task ThePaneThatComesBackWithTheSameId_FindsItsNotice()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = h.Recovery.Keep(Request(document, paneId: PaneOne));
        InlineEditPaneNotice? kept = h.Recovery.TakePaneNotice(PaneOne);

        Assert.NotNull(kept);
        Assert.Equal(
            localizer.FormatCount(1, RecoveredEditLocaleKeys.KeptStatusOne, RecoveredEditLocaleKeys.KeptStatus, 1),
            kept.Value.Text);
        Assert.False(kept.Value.IsWarning);

        _ = h.Recovery.Keep(Request(document, paneId: PaneTwo, replaceEntryId: NotAnEntryId));
        InlineEditPaneNotice? lost = h.Recovery.TakePaneNotice(PaneTwo);

        Assert.NotNull(lost);
        Assert.Equal(localizer[RecoveredEditLocaleKeys.LostStatus], lost.Value.Text);
        Assert.True(lost.Value.IsWarning);
    }

    [Fact]
    public async Task TheNoticeOfAPane_IsTakenOnce()
    {
        Harness h = NewHarness(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = h.Recovery.Keep(Request(document, paneId: PaneOne));

        InlineEditPaneNotice? first = h.Recovery.TakePaneNotice(PaneOne);
        InlineEditPaneNotice? second = h.Recovery.TakePaneNotice(PaneOne);

        Assert.NotNull(first);
        Assert.Null(second);
    }

    [Fact]
    public async Task ANewPaneId_FindsNoNotice_AndLeavesTheOthersAlone()
    {
        Harness h = NewHarness(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = h.Recovery.Keep(Request(document, paneId: PaneOne));
        _ = h.Recovery.Keep(Request(document));

        Assert.Null(h.Recovery.TakePaneNotice(PaneTwo));
        Assert.NotNull(h.Recovery.TakePaneNotice(PaneOne));
    }

    [Theory]
    [InlineData(119, true)]
    [InlineData(120, false)]
    public async Task TheNoticeOfAPane_IsDroppedAfterItsLifetime(int seconds, bool stillThere)
    {
        FakeClock clock = new();
        Harness h = NewHarness(await EnglishAsync(), clock: clock);
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = h.Recovery.Keep(Request(document, paneId: PaneOne));

        clock.Advance(TimeSpan.FromSeconds(seconds));

        Assert.Equal(stillThere, h.Recovery.TakePaneNotice(PaneOne) is not null);
    }

    [Fact]
    public async Task TheNoticeOfAPane_IsKeptWhileTheWorkspaceIsLocked()
    {
        Harness h = NewHarness(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = h.Recovery.Keep(Request(document, paneId: PaneOne));
        _locked = true;

        Assert.Null(h.Recovery.TakePaneNotice(PaneOne));

        _locked = false;
        Assert.NotNull(h.Recovery.TakePaneNotice(PaneOne));
    }

    [Fact]
    public async Task TheNoticeOfAPane_IsNotTakenWhileShuttingDown()
    {
        Harness h = NewHarness(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = h.Recovery.Keep(Request(document, paneId: PaneOne));
        _shuttingDown = true;

        Assert.Null(h.Recovery.TakePaneNotice(PaneOne));
    }

    // How the notice reaches the view and the application -------------------------------------

    [Fact]
    public void TheFileView_TakesTheNoticeOfItsPane_WhereItLearnsItsPane()
    {
        string setOwningPane = Flatten(SourceStatements.Method(ViewLogic(), "public void SetOwningPane("));

        SourceStatements.AssertStatementChain(setOwningPane, Flatten("ShowKeptEditNoticeOfThisPane(pane.PaneId);"));
    }

    [Fact]
    public void TheFileView_ShowsTheNotice_OnlyAfterTheFirstDirectoryIsLoaded()
    {
        string show = Flatten(SourceStatements.Method(
            ViewLogic(),
            "private async Task ShowKeptEditNoticeAfterNavigationAsync("));

        SourceStatements.AssertStatementChain(show, "try", Flatten("await _initialNavigation.ConfigureAwait(false);"));
        SourceStatements.AssertStatementChain(show, Flatten("await Dispatcher.InvokeAsync(() =>"));
    }

    [Fact]
    public void TheFileView_DoesNotShowTheNoticeOverAnErrorTheFirstLoadLeft()
    {
        string show = Flatten(SourceStatements.Method(
            ViewLogic(),
            "private async Task ShowKeptEditNoticeAfterNavigationAsync("));

        SourceStatements.AssertStatementChain(
            show,
            Flatten("await Dispatcher.InvokeAsync(() =>"),
            Flatten("if (_disposed || _viewModel.IsErrorStatus)"));
    }

    [Fact]
    public void TheFileView_RemembersItsFirstDirectoryLoad_ForThatNotice()
    {
        string initialize = Flatten(SourceStatements.Method(ViewLogic(), "public void InitializeSession("));

        SourceStatements.AssertStatementChain(initialize, Flatten("_initialNavigation = NavigateInitialAsync(initialRemotePath);"));
    }

    [Fact]
    public void TheFileView_TellsTheRecoveryWhichPaneTheEditBelongedTo()
    {
        string keep = Flatten(SourceStatements.Method(ViewLogic(), "internal void KeepUnsavedInlineEdit("));

        SourceStatements.AssertStatementChain(
            keep,
            "try",
            Flatten("InlineEditKeepResult result = recovery.Keep(new InlineEditKeepRequest("
                + "editor.CurrentText, _ownerPane?.ProfileLookupServerId ?? string.Empty, DescribeClosePane(), "
                + "_sshParams?.LogicalHost ?? _sshParams?.Host ?? string.Empty, source.RemotePath, source.FileName, "
                + "source.Document(), _editConsent.NotedReason, editorFolder, _keptEditEntryId) "
                + "{ LockNoted = _editConsent.LockNoted, PaneId = _ownerPane?.PaneId });"));
    }

    [Fact]
    public void TheContainer_WiresTheWarningAndTheUnlockFlush_WhereItBuildsTheManager()
    {
        string configureServices = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "App.xaml.cs"),
            "private void ConfigureServices("));

        SourceStatements.AssertStatementChain(
            configureServices,
            Flatten("services.AddSingleton<IEmbeddedSessionManager>(sp =>"),
            Flatten("manager.EditRecovery.ShowWarning = (title, message) =>"));
        SourceStatements.AssertStatementChain(
            configureServices,
            Flatten("services.AddSingleton<IEmbeddedSessionManager>(sp =>"),
            Flatten("sp.GetRequiredService<WorkspaceLockService>().LockStateChanged += manager.EditRecovery.FlushQueuedNotices;"));
    }

    // Helpers ---------------------------------------------------------------------------------

    /// <summary>Runs the queue until it is empty, at most a few rounds so a loop fails instead of hanging.</summary>
    private static void RunAll(RecordingDispatcher dispatcher)
    {
        for (int round = 0; round < 10 && dispatcher.Queued > 0; round++)
        {
            dispatcher.RunQueued();
        }
    }

    private static string ViewLogic()
        => SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    private Harness NewHarness(
        LocalizationManager localizer,
        FakeClock? clock = null,
        bool withWarningHook = true,
        Action? whileWarningOpen = null)
    {
        RecordingDispatcher dispatcher = new();
        List<string> shown = [];
        List<(string Title, string Message)> warnings = [];
        InlineEditRecovery recovery = new(
            new RecoveredEditStore(_root),
            dispatcher,
            localizer,
            () => _shuttingDown,
            () => _locked,
            timeProvider: clock)
        {
            SetStatusText = shown.Add,
            ShowWarning = withWarningHook
                ? (title, message) =>
                {
                    warnings.Add((title, message));
                    whileWarningOpen?.Invoke();
                }
            : null,
        };
        return new Harness(recovery, dispatcher, shown, warnings);
    }

    private static InlineEditKeepRequest Request(
        RemoteTextDocument document,
        string? replaceEntryId = null,
        string? editorFolder = null,
        string? paneId = null)
        => new(
            TypedText,
            "profile-1",
            "Pane title",
            "host.example",
            "/remote/" + FileName,
            FileName,
            document,
            NotedReason: null,
            editorFolder,
            replaceEntryId)
        {
            PaneId = paneId,
        };

    private async Task<RemoteTextDocument> ReadDocumentAsync()
    {
        string path = Path.Combine(_root, "read-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllBytesAsync(path, [.. "downloaded"u8]);
        return await RemoteTextFileCodec.ReadAsync(path);
    }

    private static async Task<LocalizationManager> EnglishAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

    private string StartLogCapture()
    {
        string directory = Path.Combine(_root, "log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        FileLogger.Initialize(directory, flushIntervalMs: IdleFlushIntervalMs);
        return directory;
    }

    private static string ReadLog(string directory)
    {
        FileLogger.Flush();
        StringBuilder all = new();
        foreach (string file in Directory.GetFiles(directory, "heimdall_*.log"))
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            all.Append(reader.ReadToEnd());
        }

        return all.ToString();
    }

    private sealed record Harness(
        InlineEditRecovery Recovery,
        RecordingDispatcher Dispatcher,
        List<string> Shown,
        List<(string Title, string Message)> Warnings);

    /// <summary>A clock that moves only when told to.</summary>
    private sealed class FakeClock : TimeProvider
    {
        private const long TicksPerSecond = 1000;
        private long _now;

        public override long TimestampFrequency => TicksPerSecond;

        public override long GetTimestamp() => _now;

        public void Advance(TimeSpan by) => _now += (long)(by.TotalSeconds * TicksPerSecond);
    }

    /// <summary>Queues what it is given and runs it only when told to, as a dispatcher turn does.</summary>
    private sealed class RecordingDispatcher : IUiDispatcher
    {
        private readonly List<Action> _queue = [];
        private readonly List<TaskCompletionSource> _completions = [];

        public int Queued => _queue.Count;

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
