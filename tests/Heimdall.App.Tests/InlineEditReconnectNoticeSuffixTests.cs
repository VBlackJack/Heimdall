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
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Utilities;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// The notice of an edit kept for a reconnect is held once, for the connected status of the new
/// session, which would otherwise write over it.
/// </summary>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditReconnectNoticeSuffixTests : IDisposable
{
    private const string ProfileA = "profile-a";
    private const string ProfileB = "profile-b";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-reconnect-suffix-" + Guid.NewGuid().ToString("N"));

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly FakeTimeProvider _clock = new();
    private readonly List<string> _shown = [];
    private readonly QueueDispatcher _dispatcher = new();
    private bool _locked;

    public InlineEditReconnectNoticeSuffixTests()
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
    public async Task AReconnectKeep_HoldsTheShownNoticeAsASuffix_TakenOnce()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated));
        _dispatcher.RunQueued();

        string notice = Assert.Single(_shown);
        Assert.Equal(notice, recovery.TakeReconnectNoticeSuffix(ProfileA));
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task AKeepForAnotherReason_HoldsNoSuffix()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = recovery.Keep(Request(document, DisconnectReason.TabClose));
        _dispatcher.RunQueued();

        _ = Assert.Single(_shown);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task ATurnWithOneReconnectKeepAmongOthers_HoldsTheWholeNotice()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = recovery.Keep(Request(document, DisconnectReason.TabClose));
        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated));
        _dispatcher.RunQueued();

        string notice = Assert.Single(_shown);
        Assert.Equal(notice, recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task AReconnectTurnDoesNotMarkTheNextTurn()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated));
        _dispatcher.RunQueued();
        _ = recovery.TakeReconnectNoticeSuffix(ProfileA);

        _ = recovery.Keep(Request(document, DisconnectReason.TabClose));
        _dispatcher.RunQueued();

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task TheSuffix_IsGoneOnceItsLifetimeHasPassed()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated));
        _dispatcher.RunQueued();

        _clock.Advance(InlineEditRecovery.ReconnectNoticeSuffixLifetime + TimeSpan.FromSeconds(1));

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task TheSuffix_IsStillThereJustInsideItsLifetime()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated));
        _dispatcher.RunQueued();

        _clock.Advance(InlineEditRecovery.ReconnectNoticeSuffixLifetime - TimeSpan.FromSeconds(1));

        Assert.NotNull(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task TheSuffix_IsGivenOnlyToTheProfileItWasKeptFor_AndKeptForItWhenAnotherAsks()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated, ProfileA));
        _dispatcher.RunQueued();
        string notice = Assert.Single(_shown);

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileB));
        Assert.Equal(notice, recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task TheSuffix_StaysThroughSeveralOtherProfiles_AndIsTakenOnceByItsOwn()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated, ProfileA));
        _dispatcher.RunQueued();

        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileB));
        Assert.Null(recovery.TakeReconnectNoticeSuffix("profile-c"));
        Assert.NotNull(recovery.TakeReconnectNoticeSuffix(ProfileA));
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task ATurnWithReconnectKeepsForTwoProfiles_HoldsNoSuffix()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated, ProfileA));
        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated, ProfileB));
        _dispatcher.RunQueued();

        _ = Assert.Single(_shown);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileB));
    }

    [Fact]
    public async Task APaneOwnedReconnectKeep_HoldsTheSuffix()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated, ProfileA, paneId: "pane-1"));
        _dispatcher.RunQueued();

        string notice = Assert.Single(_shown);
        Assert.Equal(notice, recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task TheSuffix_IsStillThereExactlyAtItsLifetime()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated));
        _dispatcher.RunQueued();

        _clock.Advance(InlineEditRecovery.ReconnectNoticeSuffixLifetime);

        Assert.NotNull(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task WhileLocked_NoSuffixIsHeld_UntilTheNoticeIsShownOnUnlock()
    {
        InlineEditRecovery recovery = NewRecovery();
        RemoteTextDocument document = await ReadDocumentAsync();
        _locked = true;

        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated));
        _dispatcher.RunQueued();

        Assert.Empty(_shown);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));

        _locked = false;
        recovery.FlushQueuedNotices();
        _dispatcher.RunQueued();

        string notice = Assert.Single(_shown);
        Assert.Equal(notice, recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    private InlineEditRecovery NewRecovery()
        => new(
            new RecoveredEditStore(_root),
            _dispatcher,
            new LocalizationManager(),
            () => false,
            () => _locked,
            timeProvider: _clock)
        {
            SetStatusText = _shown.Add,
        };

    private static InlineEditKeepRequest Request(
        RemoteTextDocument document,
        DisconnectReason reason,
        string profileId = ProfileA,
        string? paneId = null)
        => new(
            "typed text",
            profileId,
            "Pane title",
            "host.example",
            "/remote/settings.conf",
            "settings.conf",
            document,
            reason,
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
