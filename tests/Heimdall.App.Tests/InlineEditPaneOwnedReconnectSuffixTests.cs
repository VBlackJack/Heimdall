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
using Heimdall.App.ViewModels.Session;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Utilities;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// A reconnect keep of a hosted view, which always has an owner pane, holds the notice as a suffix
/// for the connected status; a pane that tells its own view takes the suffix back so the notice is
/// not said twice. Requests are built the way the SFTP view builds them: pane identifier set, profile
/// identifier of the pane's server.
/// </summary>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditPaneOwnedReconnectSuffixTests : IDisposable
{
    private const string ProfileA = "profile-a";
    private const string ProfileB = "profile-b";
    private const string PaneA = "pane-a";
    private const string PaneB = "pane-b";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-pane-suffix-" + Guid.NewGuid().ToString("N"));

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly FakeTimeProvider _clock = new();
    private readonly List<string> _shown = [];
    private readonly QueueDispatcher _dispatcher = new();

    public InlineEditPaneOwnedReconnectSuffixTests()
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
    public async Task APaneOwnedReconnectKeep_HoldsTheSuffixForItsProfile()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = recovery.Keep(Request(document, ProfileA, PaneA));
        _dispatcher.RunQueued();

        string notice = Assert.Single(_shown);
        Assert.Equal(notice, recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task APaneNoticeTaken_ClearsTheSuffixOfItsProfile()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA, PaneA));
        _dispatcher.RunQueued();

        InlineEditPaneNotice? paneNotice = recovery.TakePaneNotice(PaneA);

        Assert.NotNull(paneNotice);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task APaneNoticeTaken_LeavesTheSuffixOfAnotherProfileUntouched()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA, PaneA));
        _dispatcher.RunQueued();
        _ = recovery.Keep(Request(document, ProfileB, PaneB));
        _dispatcher.RunQueued();

        Assert.NotNull(recovery.TakePaneNotice(PaneA));

        Assert.Equal(_shown[1], recovery.TakeReconnectNoticeSuffix(ProfileB));
    }

    [Fact]
    public async Task APaneNoticeNotTaken_LeavesTheSuffixForTheConnectedStatus()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA, PaneA));
        _dispatcher.RunQueued();

        Assert.Null(recovery.TakePaneNotice("another-pane"));

        Assert.NotNull(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task APaneOwnedReconnectKeep_ReachesTheConnectedTextOfItsProfile()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, ProfileA, PaneA));
        _dispatcher.RunQueued();

        string text = SessionCoordinator.ComposeConnectedText(
            "Connected to: srv01",
            null,
            recovery.TakeReconnectNoticeSuffix(ProfileA));

        string notice = Assert.Single(_shown);
        Assert.Equal("Connected to: srv01. " + notice, text);
    }

    private InlineEditRecovery NewRecovery()
        => new(
            new RecoveredEditStore(_root),
            _dispatcher,
            new LocalizationManager(),
            () => false,
            () => false,
            timeProvider: _clock)
        {
            SetStatusText = _shown.Add,
        };

    private static InlineEditKeepRequest Request(RemoteTextDocument document, string profileId, string paneId)
        => new(
            "typed text",
            profileId,
            "Pane title",
            "host.example",
            "/remote/settings.conf",
            "settings.conf",
            document,
            DisconnectReason.ReconnectInitiated,
            null,
            null)
        {
            PaneId = paneId,
        };

    private async Task<RemoteTextDocument> ReadDocumentAsync()
    {
        string path = Path.Combine(_root, "read-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes("downloaded content"));
        return await RemoteTextFileCodec.ReadAsync(path);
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
