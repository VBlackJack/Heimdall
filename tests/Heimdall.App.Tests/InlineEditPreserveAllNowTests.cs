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
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Tests;

/// <summary>
/// The sweep that keeps the unsaved inline edits of every live file pane when the Windows session
/// is ending: who it reaches, how long it keeps starting entries, which reason it writes, and
/// where the application hands it control.
/// </summary>
/// <remarks>
/// The panes are doubles here: what a pane does with its own editor (clean, consented, already
/// kept) is the pane's rule and has its own tests; what is pinned here is the sweep around it.
/// </remarks>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditPreserveAllNowTests : IDisposable
{
    private const string TypedText = "typed after the file was opened";
    private const string FileName = "settings.conf";
    private static readonly TimeSpan OverBudget = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan UnderBudget = TimeSpan.FromMilliseconds(500);

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-preserve-all-" + Guid.NewGuid().ToString("N"));

    public InlineEditPreserveAllNowTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temporary folder the next run cleans up.
        }
    }

    // The registry ----------------------------------------------------------------------------

    [Fact]
    public void TheSweep_AsksEveryRegisteredPaneOnce()
    {
        InlineEditRecovery recovery = NewRecovery(out _);
        FakePane first = new();
        FakePane second = new();
        recovery.Register(first);
        recovery.Register(second);

        recovery.PreserveAllNow();

        Assert.Equal(1, first.KeepCalls);
        Assert.Equal(1, second.KeepCalls);
    }

    [Fact]
    public void AnUnregisteredPane_IsNotAsked()
    {
        InlineEditRecovery recovery = NewRecovery(out _);
        FakePane gone = new();
        FakePane staying = new();
        recovery.Register(gone);
        recovery.Register(staying);

        recovery.Unregister(gone);
        recovery.PreserveAllNow();

        Assert.Equal(0, gone.KeepCalls);
        Assert.Equal(1, staying.KeepCalls);
        Assert.Equal(1, recovery.RegisteredCount);
    }

    [Fact]
    public void ThePaneIsHeldWeakly_ACollectedPaneDropsOutOfTheRegistry()
    {
        InlineEditRecovery recovery = NewRecovery(out _);
        RegisterAPaneNobodyKeeps(recovery);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.Equal(0, recovery.RegisteredCount);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RegisterAPaneNobodyKeeps(InlineEditRecovery recovery)
    {
        recovery.Register(new FakePane());
        Assert.Equal(1, recovery.RegisteredCount);
    }

    // The budget ------------------------------------------------------------------------------

    [Fact]
    public void AfterTheBudget_NoNewEntryIsStarted()
    {
        FakeClock clock = new();
        InlineEditRecovery recovery = NewRecovery(out _, clock);
        FakePane slow = new() { OnKeep = () => clock.Advance(OverBudget) };
        FakePane late = new();
        FakePane later = new();
        recovery.Register(slow);
        recovery.Register(late);
        recovery.Register(later);

        recovery.PreserveAllNow();

        Assert.Equal(1, slow.KeepCalls);
        Assert.Equal(0, late.KeepCalls);
        Assert.Equal(0, later.KeepCalls);
    }

    [Fact]
    public void WithinTheBudget_EveryPaneIsAsked()
    {
        FakeClock clock = new();
        InlineEditRecovery recovery = NewRecovery(out _, clock);
        FakePane first = new() { OnKeep = () => clock.Advance(UnderBudget) };
        FakePane second = new() { OnKeep = () => clock.Advance(UnderBudget) };
        FakePane third = new();
        recovery.Register(first);
        recovery.Register(second);
        recovery.Register(third);

        recovery.PreserveAllNow();

        Assert.Equal(1, third.KeepCalls);
    }

    [Fact]
    public void AFailingPane_DoesNotStopTheSweep_AndNothingEscapes()
    {
        InlineEditRecovery recovery = NewRecovery(out _);
        FakePane failing = new() { OnKeep = () => throw new InvalidOperationException("boom") };
        FakePane after = new();
        recovery.Register(failing);
        recovery.Register(after);

        Exception? thrown = Record.Exception(recovery.PreserveAllNow);

        Assert.Null(thrown);
        Assert.Equal(1, after.KeepCalls);
    }

    // The reason ------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, true, RecoveredEditReason.ApplicationExit)]
    [InlineData(false, true, RecoveredEditReason.Reconnect)]
    [InlineData(true, false, RecoveredEditReason.Reconnect)]
    public void AStaleNotedReconnect_LosesToShuttingDown_OnlyForTheSessionEndKeep(
        bool shutdownFirst,
        bool shuttingDown,
        RecoveredEditReason expected)
    {
        Assert.Equal(
            expected,
            InlineEditRecovery.MapReason(
                DisconnectReason.ReconnectInitiated,
                shuttingDown,
                workspaceLocked: false,
                lockNoted: false,
                shutdownFirst));
    }

    [Fact]
    public async Task TheKeepARegisteredPaneMakesDuringTheSweep_IsWrittenWithTheExitReason_EvenAfterANotedReconnect()
    {
        RecoveredEditStore store = new(_root);
        InlineEditRecovery recovery = NewRecovery(out _, store: store, shuttingDown: true);
        RemoteTextDocument document = await ReadDocumentAsync();
        FakePane pane = new()
        {
            OnKeep = () => _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated))
        };
        recovery.Register(pane);

        recovery.PreserveAllNow();
        _ = recovery.Keep(Request(document, DisconnectReason.ReconnectInitiated, "after the sweep"));

        IReadOnlyList<RecoveredEditEntry> entries = store.List(DateTimeOffset.UtcNow);
        Assert.Equal(2, entries.Count);
        RecoveredEditEntry swept = Assert.Single(entries, entry => store.TryReadText(entry.Id) == TypedText);
        RecoveredEditEntry later = Assert.Single(entries, entry => store.TryReadText(entry.Id) == "after the sweep");
        Assert.Equal(RecoveredEditReason.ApplicationExit, swept.Reason);
        Assert.Equal(RecoveredEditReason.Reconnect, later.Reason);
    }

    [Fact]
    public async Task ALockNotedPane_IsKeptWithTheLockedReason_WhateverRequestWasNotedLater()
    {
        RecoveredEditStore store = new(_root);
        InlineEditRecovery recovery = NewRecovery(out _, store: store);
        RemoteTextDocument document = await ReadDocumentAsync();

        _ = recovery.Keep(Request(document, DisconnectReason.UserAction) with { LockNoted = true });

        RecoveredEditEntry entry = Assert.Single(store.List(DateTimeOffset.UtcNow));
        Assert.Equal(RecoveredEditReason.WorkspaceLocked, entry.Reason);
    }

    [Theory]
    [InlineData(DisconnectReason.UserAction, true, RecoveredEditReason.WorkspaceLocked)]
    [InlineData(DisconnectReason.TabClose, true, RecoveredEditReason.WorkspaceLocked)]
    [InlineData(DisconnectReason.UserAction, false, RecoveredEditReason.Closed)]
    public void TheLockNote_DecidesTheReason_WhenTheWorkspaceIsAlreadyUnlocked(
        DisconnectReason noted,
        bool lockNoted,
        RecoveredEditReason expected)
    {
        Assert.Equal(
            expected,
            InlineEditRecovery.MapReason(noted, shuttingDown: false, workspaceLocked: false, lockNoted));
    }

    // The consent ledger ----------------------------------------------------------------------

    [Fact]
    public void TheLockNote_SurvivesTheLaterNoteOfTheSilentClose_AndARevokedConsent()
    {
        InlineEditConsent consent = new();

        consent.NoteLockTeardown();
        consent.NoteTeardown(CloseRequest.Silent(DisconnectReason.UserAction));
        consent.Revoke();

        Assert.True(consent.LockNoted);
        Assert.Equal(DisconnectReason.UserAction, consent.NotedReason);
    }

    [Fact]
    public void ALedgerThatWasNeverToldOfALock_IsNotLockNoted()
    {
        InlineEditConsent consent = new();

        consent.NoteTeardown(CloseRequest.Silent(DisconnectReason.UserAction));

        Assert.False(consent.LockNoted);
    }

    // The wiring ------------------------------------------------------------------------------

    [Fact]
    public void OnSessionEnding_MarksTheShutdown_ThenPreserves_ThenFlushesTheLog()
    {
        string ending = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "App.xaml.cs"),
            "private void OnSessionEnding("));

        // Ordering is read with IndexOf rather than AssertStatementChain: the chain slices from an
        // anchor to the block it opens, and these statements are siblings with no block between them.
        // Each anchor is still carried through the statement predicate below.
        string mark = Flatten("IsShuttingDown = true;");
        string preserve = Flatten("PreserveUnsavedInlineEdits();");
        string flush = Flatten("Core.Logging.FileLogger.Flush();");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(ending, mark), "the shutdown is not marked by a statement of the handler");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(ending, preserve), "the unsaved edits are not preserved by a statement of the handler");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(ending, flush), "the log is not flushed by a statement of the handler");
        Assert.True(
            ending.IndexOf(mark, StringComparison.Ordinal) < ending.IndexOf(preserve, StringComparison.Ordinal),
            "the edits are preserved before the application knows it is shutting down");
        Assert.True(
            ending.IndexOf(preserve, StringComparison.Ordinal) < ending.IndexOf(flush, StringComparison.Ordinal),
            "the log is flushed before the edits are preserved");
    }

    [Fact]
    public void ThePreservingStep_AsksTheRecoveryTheContainerBuilt_InsideATry()
    {
        string step = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "App.xaml.cs"),
            "private void PreserveUnsavedInlineEdits("));

        SourceStatements.AssertStatementChain(
            step,
            "try",
            Flatten("Services?.GetService<InlineEditRecovery>()?.PreserveAllNow();"));
    }

    [Fact]
    public void TheManager_RegistersEveryFileViewItHandsTheRecoveryTo()
    {
        string createSftpView = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Services", "EmbeddedSessionManager.cs"),
            "EmbeddedSftpView CreateSftpView("));

        string hand = Flatten("view.EditRecovery = EditRecovery;");
        string register = Flatten("EditRecovery?.Register(view);");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(createSftpView, hand),
            "the file view does not get the recovery");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(createSftpView, register),
            "a file view the manager builds is not registered with the recovery");
        Assert.True(
            createSftpView.IndexOf(hand, StringComparison.Ordinal) < createSftpView.IndexOf(register, StringComparison.Ordinal),
            "the view is registered before it has the recovery");
    }

    [Fact]
    public void TheFileView_KeepsItsEdit_ThenLeavesTheRegistry_WhenItIsDisposed()
    {
        string dispose = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs"),
            "public void Dispose()"));

        string keep = Flatten("KeepUnsavedInlineEdit();");
        string unregister = Flatten("EditRecovery?.Unregister(this);");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(dispose, keep), "the dispose does not keep the unsaved edit");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(dispose, unregister), "the dispose does not leave the registry");
        Assert.True(
            dispose.IndexOf(keep, StringComparison.Ordinal) < dispose.IndexOf(unregister, StringComparison.Ordinal),
            "the view leaves the registry before it kept its edit");
    }

    // Helpers ---------------------------------------------------------------------------------

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    private InlineEditRecovery NewRecovery(
        out List<string> shown,
        FakeClock? clock = null,
        RecoveredEditStore? store = null,
        bool shuttingDown = false)
    {
        List<string> lines = [];
        shown = lines;
        return new InlineEditRecovery(
            store ?? new RecoveredEditStore(_root),
            new NeverRunDispatcher(),
            new LocalizationManager(),
            () => shuttingDown,
            () => false,
            timeProvider: clock)
        {
            SetStatusText = lines.Add,
        };
    }

    private static InlineEditKeepRequest Request(
        RemoteTextDocument document,
        DisconnectReason? notedReason,
        string text = TypedText)
        => new(
            text,
            "profile-1",
            "Pane title",
            "host.example",
            "/remote/" + FileName,
            FileName,
            document,
            notedReason,
            EditorFolder: null,
            ReplaceEntryId: null);

    private async Task<RemoteTextDocument> ReadDocumentAsync()
    {
        string path = Path.Combine(_root, "read-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllBytesAsync(path, [.. "downloaded"u8]);
        return await RemoteTextFileCodec.ReadAsync(path);
    }

    /// <summary>A pane that counts the sweep and can run something when asked.</summary>
    private sealed class FakePane : IInlineEditTeardownTarget
    {
        public int KeepCalls { get; private set; }

        public Action? OnKeep { get; init; }

        public void NoteTeardown(CloseRequest request)
        {
        }

        public void ConfirmExitConsent(Guid requestId)
        {
        }

        public void RevokeExitConsent()
        {
        }

        public void KeepUnsavedEdit()
        {
            KeepCalls++;
            OnKeep?.Invoke();
        }
    }

    /// <summary>A clock that moves only when told to.</summary>
    private sealed class FakeClock : TimeProvider
    {
        private const long TicksPerSecond = 1000;
        private long _now;

        public override long TimestampFrequency => TicksPerSecond;

        public override long GetTimestamp() => _now;

        public void Advance(TimeSpan by) => _now += (long)(by.TotalSeconds * TicksPerSecond);
    }

    /// <summary>A dispatcher that accepts the notice and never runs it.</summary>
    private sealed class NeverRunDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => throw new NotSupportedException();

        public T Invoke<T>(Func<T> func) => throw new NotSupportedException();

        public Task InvokeAsync(Action action) => new TaskCompletionSource().Task;

        public Task InvokeAsync(Func<Task> action) => throw new NotSupportedException();

        public bool CheckAccess() => false;
    }
}
