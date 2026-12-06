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
/// A split SSH+SFTP tab reconnected from the overlay replaces its SFTP pane, which says in its own
/// status line what became of the unsent save of an external-editor file: the sentence is recorded
/// for the pane that held the file, taken once by the pane that comes back under the same
/// identifier, and never left behind for another pane, another profile or a later connection.
/// </summary>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditExternalSaveKeptPaneNoticeTests : IDisposable
{
    private const string FileName = "settings.conf";
    private const string ProfileA = "profile-a";
    private const string ProfileB = "profile-b";
    private const string PaneA = "pane-a";
    private const string PaneB = "pane-b";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-external-kept-pane-" + Guid.NewGuid().ToString("N"));

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly List<Action> _queue = [];

    public InlineEditExternalSaveKeptPaneNoticeTests()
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
    public async Task APaneThatComesBack_SaysTheExternalSentenceInItsOwnStatus()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);

        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        InlineEditPaneNotice? notice = recovery.TakePaneNotice(PaneA);

        Assert.NotNull(notice);
        Assert.Equal(localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName), notice.Value.Text);
    }

    [Fact]
    public async Task AnInlineEditAndAnExternalSave_OfTheSamePane_AreSaidTogetherByThePane()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = recovery.Keep(Request(document, ProfileA, PaneA));
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        InlineEditPaneNotice? notice = recovery.TakePaneNotice(PaneA);

        Assert.NotNull(notice);
        Assert.Contains(localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName), notice.Value.Text, StringComparison.Ordinal);
        Assert.StartsWith(localizer[RecoveredEditLocaleKeys.LostStatus], notice.Value.Text, StringComparison.Ordinal);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task OnceThePaneSaidIt_NoSuffixAndNoPaneNoticeLinger()
    {
        InlineEditRecovery recovery = NewRecovery(await EnglishAsync());

        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();
        Assert.NotNull(recovery.TakePaneNotice(PaneA));

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
        Assert.Null(recovery.TakePaneNotice(PaneA));
    }

    [Fact]
    public async Task AnotherPaneGetsNothing_AndTheSuffixOfAnotherProfileIsLeftAlone()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);

        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();
        recovery.NotifyExternalSaveKept("other.conf", ProfileB, PaneB);
        RunQueued();

        Assert.Null(recovery.TakePaneNotice("unrelated-pane"));
        Assert.NotNull(recovery.TakePaneNotice(PaneA));

        Assert.Equal(
            localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, "other.conf"),
            recovery.TakeReconnectNoticeSuffix(ProfileB));
    }

    [Fact]
    public async Task APaneNoticeNotTaken_LeavesTheSentenceForTheConnectedStatusOfTheTabReconnect()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);

        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileB));
        Assert.Equal(
            localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName),
            recovery.TakeReconnectNoticeSuffix(ProfileA));
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    private static InlineEditKeepRequest Request(RemoteTextDocument document, string profile, string paneId)
        => new(
            "typed after the file was opened",
            profile,
            "Pane title",
            "host.example",
            "/remote/" + FileName,
            FileName,
            document,
            DisconnectReason.ReconnectInitiated,
            EditorFolder: null,
            "not-an-entry-id")
        {
            PaneId = paneId,
        };

    private void RunQueued()
    {
        List<Action> pending = [.. _queue];
        _queue.Clear();
        foreach (Action action in pending)
        {
            action();
        }
    }

    private InlineEditRecovery NewRecovery(LocalizationManager localizer)
        => new(
            new RecoveredEditStore(_root),
            new QueueingDispatcher(_queue),
            localizer,
            () => false,
            () => false)
        {
            SetStatusText = _ => { },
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

    /// <summary>Queues what it is given and runs it only when told to, as a dispatcher turn does.</summary>
    private sealed class QueueingDispatcher(List<Action> queue) : IUiDispatcher
    {
        public void Invoke(Action action) => throw new NotSupportedException();

        public T Invoke<T>(Func<T> func) => throw new NotSupportedException();

        public Task InvokeAsync(Action action)
        {
            queue.Add(action);
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> action) => throw new NotSupportedException();

        public bool CheckAccess() => false;
    }
}
