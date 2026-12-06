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
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Tests;

/// <summary>
/// The notice a teardown posts on the main status line when the last save of an external-editor
/// file was kept on this computer instead of being sent: worded with the file name, held while
/// the workspace is locked, dropped at shutdown, and carried over a reconnect.
/// </summary>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditExternalSaveKeptNoticeTests : IDisposable
{
    private const string FileName = "settings.conf";
    private const string Profile = "profile-1";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-external-kept-notice-" + Guid.NewGuid().ToString("N"));

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private bool _locked;
    private bool _shuttingDown;

    public InlineEditExternalSaveKeptNoticeTests()
    {
        FileLogger.SetEnabled(true);
        Directory.CreateDirectory(_root);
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

    [Fact]
    public async Task ATeardownThatKeptAnUnsentSave_SaysItWithTheFileName()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);

        h.Recovery.NotifyExternalSaveKept(FileName);
        h.Dispatcher.RunQueued();

        string said = Assert.Single(h.Shown);
        Assert.Equal(localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName), said);
        Assert.Contains(FileName, said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhileTheWorkspaceIsLocked_TheNoticeWaits_AndIsPostedOnUnlock()
    {
        Harness h = NewHarness(await EnglishAsync());
        _locked = true;

        h.Recovery.NotifyExternalSaveKept(FileName);
        h.Dispatcher.RunQueued();
        Assert.Empty(h.Shown);

        _locked = false;
        h.Recovery.FlushQueuedNotices();
        h.Dispatcher.RunQueued();

        _ = Assert.Single(h.Shown);
    }

    [Fact]
    public async Task AtShutdown_NothingIsShown()
    {
        Harness h = NewHarness(await EnglishAsync());

        h.Recovery.NotifyExternalSaveKept(FileName);
        _shuttingDown = true;
        h.Dispatcher.RunQueued();

        Assert.Empty(h.Shown);
    }

    [Fact]
    public async Task ForAReconnect_TheConnectedStatusOfTheNextSessionTakesTheNoticeOnce()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);

        h.Recovery.NotifyExternalSaveKept(FileName, Profile);
        h.Dispatcher.RunQueued();

        string expected = localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName);
        Assert.Equal(expected, h.Recovery.TakeReconnectNoticeSuffix(Profile));
        Assert.Null(h.Recovery.TakeReconnectNoticeSuffix(Profile));
    }

    [Fact]
    public async Task AnInlineEditAndAnUnsentExternalSave_AreSaidTogether()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = h.Recovery.Keep(Request(document, null, "not-an-entry-id", null));
        h.Recovery.NotifyExternalSaveKept(FileName);
        h.Dispatcher.RunQueued();

        string expected = localizer[RecoveredEditLocaleKeys.LostStatus] + " "
            + localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName);
        Assert.Equal(expected, Assert.Single(h.Shown));
    }

    [Fact]
    public async Task APaneThatTakesItsInlineNotice_LeavesTheExternalSentenceForTheConnectedStatus()
    {
        LocalizationManager localizer = await EnglishAsync();
        Harness h = NewHarness(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = h.Recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated, null, "pane-one"));
        h.Recovery.NotifyExternalSaveKept(FileName, Profile);
        h.Dispatcher.RunQueued();

        InlineEditPaneNotice? notice = h.Recovery.TakePaneNotice("pane-one");

        string external = localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName);
        Assert.NotNull(notice);
        Assert.DoesNotContain(FileName, notice.Value.Text, StringComparison.Ordinal);
        Assert.Equal(external, h.Recovery.TakeReconnectNoticeSuffix(Profile));
        Assert.Null(h.Recovery.TakeReconnectNoticeSuffix(Profile));
    }

    private InlineEditKeepRequest Request(
        RemoteTextDocument document,
        DisconnectReason? noted,
        string? replaceEntryId,
        string? paneId)
        => new(
            "typed after the file was opened",
            Profile,
            "Pane title",
            "host.example",
            "/remote/" + FileName,
            FileName,
            document,
            noted,
            EditorFolder: null,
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

    private Harness NewHarness(LocalizationManager localizer)
    {
        RecordingDispatcher dispatcher = new();
        List<string> shown = [];
        InlineEditRecovery recovery = new(
            new RecoveredEditStore(_root),
            dispatcher,
            localizer,
            () => _shuttingDown,
            () => _locked)
        {
            SetStatusText = shown.Add,
        };
        return new Harness(recovery, dispatcher, shown);
    }

    private static async Task<LocalizationManager> EnglishAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

    private sealed record Harness(InlineEditRecovery Recovery, RecordingDispatcher Dispatcher, List<string> Shown);

    /// <summary>Queues what it is given and runs it only when told to, as a dispatcher turn does.</summary>
    private sealed class RecordingDispatcher : IUiDispatcher
    {
        private readonly List<Action> _queue = [];

        public void RunQueued()
        {
            List<Action> pending = [.. _queue];
            _queue.Clear();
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
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> action) => throw new NotSupportedException();

        public bool CheckAccess() => false;
    }
}
