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
using Heimdall.Core.Utilities;

namespace Heimdall.App.Tests;

/// <summary>
/// The wording of the notice for an unsent external save: it says the copy was kept encrypted in
/// the recovered edits when it was, and keeps the older sentence otherwise.
/// </summary>
public sealed class ExternalKeptCopyNoticeTests : IDisposable
{
    private const string StoredName = "stored.conf";
    private const string PlainName = "plain.conf";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-external-kept-wording-" + Guid.NewGuid().ToString("N"));

    public ExternalKeptCopyNoticeTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temporary folder.
        }
    }

    [Fact]
    public async Task AStoredCopy_SaysItIsKeptEncrypted_AndAnUnstoredOneKeepsTheOlderSentence()
    {
        LocalizationManager localizer = await EnglishAsync();
        List<string> shown = [];
        RecordingDispatcher dispatcher = new();
        InlineEditRecovery recovery = new(
            new RecoveredEditStore(_root),
            dispatcher,
            localizer,
            () => false,
            () => false)
        {
            SetStatusText = shown.Add,
        };

        recovery.NotifyExternalSaveKept(StoredName, stored: true);
        recovery.NotifyExternalSaveKept(PlainName);
        dispatcher.RunQueued();

        string said = Assert.Single(shown);
        string expected = localizer.Format(RecoveredEditLocaleKeys.ExternalSaveStoredStatus, StoredName)
            + " " + localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, PlainName);
        Assert.Equal(expected, said);
        Assert.Contains(StoredName, said, StringComparison.Ordinal);
        Assert.NotEqual(
            localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, StoredName),
            localizer.Format(RecoveredEditLocaleKeys.ExternalSaveStoredStatus, StoredName));
    }

    [Fact]
    public async Task TheChoiceOfSentence_SurvivesTheWaitForAReconnectedPane()
    {
        LocalizationManager localizer = await EnglishAsync();
        RecordingDispatcher dispatcher = new();
        InlineEditRecovery recovery = new(
            new RecoveredEditStore(_root),
            dispatcher,
            localizer,
            () => false,
            () => false);

        recovery.NotifyExternalSaveKept(StoredName, "profile-1", "pane-1", stored: true);
        dispatcher.RunQueued();

        InlineEditPaneNotice? notice = recovery.TakePaneNotice("pane-1", "profile-1");

        Assert.True(notice.HasValue);
        Assert.Equal(localizer.Format(RecoveredEditLocaleKeys.ExternalSaveStoredStatus, StoredName), notice.Value.Text);
    }

    private static async Task<LocalizationManager> EnglishAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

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
