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
using Heimdall.Core.Models;
using Heimdall.Core.Utilities;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// A tab-level reconnect (the SSH overlay's Reconnect) builds a new tab, so the new SFTP pane has a
/// new identifier. The sentence about an unsent external-editor save must still reach the user, once:
/// the connected status of the new session is rewritten by the next change to the tab, so it leaves
/// the sentence to the SFTP pane of the same profile when one will open, and carries it itself when
/// none will.
/// </summary>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditExternalSaveKeptTabReconnectTests : IDisposable
{
    private const string FileName = "settings.conf";
    private const string ProfileA = "profile-a";
    private const string ProfileB = "profile-b";
    private const string PaneA = "pane-a";
    private const string PaneB = "pane-b";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-external-kept-tab-" + Guid.NewGuid().ToString("N"));

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly FakeTimeProvider _clock = new();
    private readonly List<Action> _queue = [];

    public InlineEditExternalSaveKeptTabReconnectTests()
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
    public async Task ATabLevelReconnect_LeavesTheSentenceToTheNewSftpPane_AndSaysItOnce()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        // The new SSH session connects first and its connected status asks, then the SFTP pane opens.
        string? statusSuffix = TakeAsConnectedStatus(recovery, ProfileA, paneWillSayIt: true);
        InlineEditPaneNotice? paneNotice = recovery.TakePaneNotice(PaneB, ProfileA);

        Assert.Null(statusSuffix);
        Assert.NotNull(paneNotice);
        Assert.Equal(localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName), paneNotice.Value.Text);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
        Assert.Null(TakeAsConnectedStatus(recovery, ProfileA, paneWillSayIt: true));
        Assert.Null(recovery.TakePaneNotice(PaneB, ProfileA));
    }

    [Fact]
    public async Task ATabLevelReconnectWithNoSftpPane_CarriesTheSentenceInTheConnectedStatus_AndNoPaneSaysItAgain()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        string? statusSuffix = TakeAsConnectedStatus(recovery, ProfileA, paneWillSayIt: false);

        Assert.Equal(localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName), statusSuffix);
        Assert.Null(recovery.TakePaneNotice(PaneB, ProfileA));
    }

    [Fact]
    public async Task ASamePaneReconnect_StillSaysTheSentenceInThePaneOfTheSameIdentifier()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        InlineEditPaneNotice? paneNotice = recovery.TakePaneNotice(PaneA, ProfileA);

        Assert.NotNull(paneNotice);
        Assert.Equal(localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName), paneNotice.Value.Text);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
        Assert.Null(recovery.TakePaneNotice(PaneA, ProfileA));
    }

    [Fact]
    public async Task AnotherProfileGetsNothing_AndTheNoticeStaysForItsOwnProfile()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        Assert.Null(recovery.TakePaneNotice(PaneB, ProfileB));
        Assert.Null(TakeAsConnectedStatus(recovery, ProfileB, paneWillSayIt: true));

        InlineEditPaneNotice? own = recovery.TakePaneNotice(PaneB, ProfileA);
        Assert.NotNull(own);
        Assert.Equal(localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName), own.Value.Text);
    }

    [Fact]
    public async Task NothingLingersPastItsLifetime()
    {
        InlineEditRecovery recovery = NewRecovery(await EnglishAsync());
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        _clock.Advance(InlineEditRecovery.ReconnectNoticeSuffixLifetime + TimeSpan.FromSeconds(1));

        Assert.Null(recovery.TakePaneNotice(PaneB, ProfileA));
        Assert.Null(TakeAsConnectedStatus(recovery, ProfileA, paneWillSayIt: true));
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task AnInlineEditAndAnExternalSaveOfTheLostPane_AreSaidTogetherByTheNewPane()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA, PaneA));
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        Assert.Null(TakeAsConnectedStatus(recovery, ProfileA, paneWillSayIt: true));
        InlineEditPaneNotice? paneNotice = recovery.TakePaneNotice(PaneB, ProfileA);

        Assert.NotNull(paneNotice);
        Assert.StartsWith(localizer[RecoveredEditLocaleKeys.LostStatus], paneNotice.Value.Text, StringComparison.Ordinal);
        Assert.Contains(
            localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName),
            paneNotice.Value.Text,
            StringComparison.Ordinal);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task AnInlineOnlyKeep_StillReachesTheConnectedStatus_WhateverThePane()
    {
        InlineEditRecovery recovery = NewRecovery(await EnglishAsync());
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA, PaneA));
        RunQueued();

        Assert.Null(recovery.TakePaneNotice(PaneB, ProfileA));
        Assert.NotNull(TakeAsConnectedStatus(recovery, ProfileA, paneWillSayIt: true));
    }

    // What the connected status of the new session does: say it is leaving the sentence to a pane,
    // when the session hosts one, then take the suffix.
    private static string? TakeAsConnectedStatus(InlineEditRecovery recovery, string profile, bool paneWillSayIt)
    {
        if (paneWillSayIt)
        {
            recovery.LeaveKeptNoticeToPane(profile);
        }

        return recovery.TakeReconnectNoticeSuffix(profile);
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
            () => false,
            timeProvider: _clock)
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
