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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Utilities;
using static Heimdall.App.Tests.RecoveredEditsTestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// The offer of the edits an earlier session kept: which entries it is for, when it opens, what it
/// marks and when, and that it never stacks on another dialog or opens over a lock screen.
/// </summary>
/// <remarks>
/// A real store in a temporary data root; the dialog service, the lock state, the modal probe and
/// the idle queue are doubles. The idle queue holds what the offer posts, so a test decides when
/// the dispatcher "becomes idle" and what changed in between. The mark that follows the dialog is
/// posted through the dispatcher double and held back the same way.
/// </remarks>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class RecoveredEditsLaunchOfferTests : IDisposable
{
    private static readonly Guid ThisProcess = Guid.NewGuid();

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-recovered-offer-" + Guid.NewGuid().ToString("N"));

    private readonly LocalizationManager _localizer = LoadEnglish();
    private readonly RecoveredEditStore _store;
    private readonly RecordingDialogs _dialogs = new();
    private readonly FakeFileDialogs _files = new();
    private readonly List<Action> _idle = [];
    private readonly List<Action> _marks = [];
    private bool _locked;
    private readonly TaskCompletionSource _dialogOpen = new();
    private bool _modalOpen;

    public RecoveredEditsLaunchOfferTests()
    {
        Directory.CreateDirectory(_root);
        _store = new RecoveredEditStore(_root);

        // A dialog stays up until the test lets it go: the mark is only made for a dialog that is open.
        _dialogs.RecoveredEditsBehavior = _ => _dialogOpen.Task;
    }

    public void Dispose()
    {
        _dialogOpen.TrySetResult();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temporary folder the next run cleans up.
        }
    }

    [Theory]
    [InlineData(RecoveredEditReason.ApplicationExit, false, false, true)]
    [InlineData(RecoveredEditReason.WorkspaceLocked, false, false, true)]
    [InlineData(RecoveredEditReason.Reconnect, false, false, false)]
    [InlineData(RecoveredEditReason.Closed, false, false, false)]
    [InlineData(RecoveredEditReason.ApplicationExit, true, false, false)]
    [InlineData(RecoveredEditReason.WorkspaceLocked, true, false, false)]
    [InlineData(RecoveredEditReason.ApplicationExit, false, true, false)]
    [InlineData(RecoveredEditReason.WorkspaceLocked, false, true, false)]
    public void ShouldOfferAtLaunch_OffersOnlyAnEarlierSessionsUnofferedExitOrLockEntries(
        RecoveredEditReason reason,
        bool writtenByThisProcess,
        bool alreadyOffered,
        bool expectedOffer)
    {
        RecoveredEditEntry entry = Entry("a", reason, writtenByThisProcess ? ThisProcess : Guid.NewGuid(), alreadyOffered);

        IReadOnlyList<string> offered = RecoveredEditsLaunchOffer.ShouldOfferAtLaunch([entry], ThisProcess);

        Assert.Equal(expectedOffer, offered.Count == 1);
    }

    [Fact]
    public void ShouldOfferAtLaunch_WithNothingKept_OffersNothing()
    {
        Assert.Empty(RecoveredEditsLaunchOffer.ShouldOfferAtLaunch([], ThisProcess));
    }

    [Fact]
    public void ShouldOfferAtLaunch_ReturnsTheIdentifiersOfTheCandidatesOnly()
    {
        RecoveredEditEntry[] entries =
        [
            Entry("exit", RecoveredEditReason.ApplicationExit, Guid.NewGuid(), false),
            Entry("closed", RecoveredEditReason.Closed, Guid.NewGuid(), false),
            Entry("locked", RecoveredEditReason.WorkspaceLocked, Guid.NewGuid(), false)
        ];

        IReadOnlyList<string> offered = RecoveredEditsLaunchOffer.ShouldOfferAtLaunch(entries, ThisProcess);

        Assert.Equal(["exit", "locked"], offered);
    }

    [Fact]
    public void ShouldOfferAtLaunch_OffersAnUnsentExternalSaveOfAnEarlierProcess_NotOneOfItsOwn()
    {
        RecoveredEditEntry earlier = Entry("earlier", RecoveredEditReason.ExternalSaveNotSent, Guid.NewGuid(), false);
        RecoveredEditEntry own = Entry("own", RecoveredEditReason.ExternalSaveNotSent, ThisProcess, false);
        RecoveredEditEntry offered = Entry("offered", RecoveredEditReason.ExternalSaveNotSent, Guid.NewGuid(), true);

        IReadOnlyList<string> ids = RecoveredEditsLaunchOffer.ShouldOfferAtLaunch([earlier, own, offered], ThisProcess);

        Assert.Equal(["earlier"], ids);
    }

    [Fact]
    public async Task StartAsync_OpensTheDialogOnceTheDispatcherIsIdle_WithTheLaunchIntroOfTheCandidatesOnly()
    {
        string candidate = Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        string reconnect = Write(RecoveredEditReason.Reconnect, Guid.NewGuid());
        RecoveredEditsLaunchOffer offer = NewOffer();

        await offer.StartAsync();

        Assert.Empty(_dialogs.OpenedRecoveredEdits);
        Assert.Single(_idle);

        RunIdle();

        RecoveredEditsDialogViewModel dialog = Assert.Single(_dialogs.OpenedRecoveredEdits);
        Assert.Equal(2, dialog.Items.Count);
        Assert.Equal(_localizer.Format(RecoveredEditLocaleKeys.LaunchIntroOne, 1), dialog.IntroText);
        Assert.NotEqual(
            _localizer.FormatCount(
                AppConstants.RecoveredEditsRetentionDays,
                RecoveredEditLocaleKeys.IntroOne,
                RecoveredEditLocaleKeys.Intro,
                AppConstants.RecoveredEditsRetentionDays),
            dialog.IntroText);

        await RunMarksAsync();

        Assert.True(IsOffered(candidate));
        Assert.False(IsOffered(reconnect));
    }

    [Fact]
    public async Task StartAsync_WordsTheIntroInThePluralForSeveralCandidates()
    {
        Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        Write(RecoveredEditReason.WorkspaceLocked, Guid.NewGuid());
        RecoveredEditsLaunchOffer offer = NewOffer();

        await offer.StartAsync();
        RunIdle();

        RecoveredEditsDialogViewModel dialog = Assert.Single(_dialogs.OpenedRecoveredEdits);
        Assert.Equal(_localizer.Format(RecoveredEditLocaleKeys.LaunchIntro, 2), dialog.IntroText);
    }

    [Fact]
    public async Task StartAsync_LeavesOutTheEntriesThisProcessWrote_AndTheOnesAlreadyOffered()
    {
        Write(RecoveredEditReason.ApplicationExit, ThisProcess);
        string offered = Write(RecoveredEditReason.WorkspaceLocked, Guid.NewGuid());
        Assert.True(_store.MarkOffered(offered));
        RecoveredEditsLaunchOffer offer = NewOffer();

        await offer.StartAsync();

        Assert.Empty(_idle);
        Assert.Empty(_dialogs.OpenedRecoveredEdits);
    }

    [Fact]
    public async Task TheMark_FollowsTheDialogBeingOpened_NeverPrecedesIt()
    {
        string id = Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        bool offeredWhenTheDialogShowed = true;
        _dialogs.RecoveredEditsBehavior = _ =>
        {
            offeredWhenTheDialogShowed = IsOffered(id);
            return _dialogOpen.Task;
        };
        RecoveredEditsLaunchOffer offer = NewOffer();

        await offer.StartAsync();
        RunIdle();

        Assert.False(offeredWhenTheDialogShowed, "the entry was marked before the dialog was up");
        Assert.Single(_marks);
        Assert.False(IsOffered(id), "the mark ran inline instead of being posted");

        await RunMarksAsync();

        Assert.True(IsOffered(id));
    }

    [Fact]
    public async Task ADialogThatCouldNotOpen_MarksNothing_SoTheNextLaunchOffersAgain()
    {
        string id = Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        RecoveredEditsService service = NewService();
        _locked = true;

        await service.OpenAsync("intro", [id]);

        Assert.Empty(_dialogs.OpenedRecoveredEdits);
        Assert.Empty(_marks);
        Assert.False(IsOffered(id));
    }

    [Fact]
    public async Task AnEntryDiscardedBeforeTheMarkRuns_IsNotBroughtBack()
    {
        string id = Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        _dialogs.RecoveredEditsBehavior = _ =>
        {
            Assert.True(_store.Delete(id));
            return _dialogOpen.Task;
        };
        RecoveredEditsLaunchOffer offer = NewOffer();

        await offer.StartAsync();
        RunIdle();
        await RunMarksAsync();
        await Task.Delay(200);

        Assert.Empty(_store.List(DateTimeOffset.UtcNow));
        Assert.False(File.Exists(Path.Combine(
            ApplicationDataPathResolver.GetRecoveredEditsDirectory(_root),
            id + RecoveredEditStore.EntryExtension)));
    }

    [Fact]
    public async Task ADialogThatFailsToShow_MarksNothing()
    {
        string id = Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        _dialogs.RecoveredEditsBehavior = _ => Task.FromException(new InvalidOperationException("no window"));
        RecoveredEditsLaunchOffer offer = NewOffer();

        await offer.StartAsync();
        RunIdle();
        await RunMarksAsync();
        await Task.Delay(100);

        Assert.False(IsOffered(id));
    }

    [Fact]
    public async Task AFailureWordingTheIntro_EscapesNothing_AndMarksNothing()
    {
        string id = Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        RecoveredEditsLaunchOffer offer = new(
            _store,
            ThisProcess,
            NewService(),
            new ThrowingLocalizer(),
            () => _locked,
            () => _modalOpen,
            _idle.Add);
        await offer.StartAsync();

        RunIdle();
        await RunMarksAsync();

        Assert.Empty(_dialogs.OpenedRecoveredEdits);
        Assert.Empty(_marks);
        Assert.False(IsOffered(id));
    }

    [Fact]
    public void TheStartupProbe_CountsAShutdownAsADialogBeingUp()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "App.xaml.cs");
        string probe = SourceStatements.Method(logic, "private bool IsAnotherStartupDialogOpen()");

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                probe,
                "return IsShuttingDown || System.Windows.Interop.ComponentDispatcher.IsThreadModal || _mainViewModel?.IsOnboardingActive == true;"),
            "the startup probe does not count a shutdown");
    }

    [Fact]
    public async Task StartAsync_RunsOncePerProcess()
    {
        Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        RecoveredEditsLaunchOffer offer = NewOffer();

        await offer.StartAsync();
        RunIdle();
        Assert.Single(_dialogs.OpenedRecoveredEdits);

        // The mark was held back, so the entry is still unoffered: only the guard keeps a second
        // Loaded from offering it again.
        await offer.StartAsync();
        RunIdle();

        Assert.Single(_dialogs.OpenedRecoveredEdits);
        Assert.Empty(_idle);
    }

    [Fact]
    public async Task ALockBetweenTheListingAndIdle_OffersAfterTheUnlock_AndMarksNothingMeanwhile()
    {
        string id = Write(RecoveredEditReason.WorkspaceLocked, Guid.NewGuid());
        RecoveredEditsLaunchOffer offer = NewOffer();
        await offer.StartAsync();
        _locked = true;

        RunIdle();
        offer.OnWorkspaceLockStateChanged();
        RunIdle();

        Assert.Empty(_dialogs.OpenedRecoveredEdits);
        Assert.Empty(_marks);
        Assert.False(IsOffered(id));

        _locked = false;
        offer.OnWorkspaceLockStateChanged();
        RunIdle();

        Assert.Single(_dialogs.OpenedRecoveredEdits);
        await RunMarksAsync();
        Assert.True(IsOffered(id));
    }

    [Fact]
    public async Task AnUnlock_WithNothingWaiting_OffersNothing()
    {
        RecoveredEditsLaunchOffer offer = NewOffer();

        offer.OnWorkspaceLockStateChanged();

        Assert.Empty(_idle);
        RunIdle();
        Assert.Empty(_dialogs.OpenedRecoveredEdits);
        await offer.StartAsync();
        Assert.Empty(_idle);
    }

    [Fact]
    public async Task AnotherDialogUpAtTheStart_SkipsThisLaunch_WithoutListingOrQueueing()
    {
        string id = Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        _modalOpen = true;
        RecoveredEditsLaunchOffer offer = NewOffer();

        await offer.StartAsync();

        Assert.Empty(_idle);
        Assert.Empty(_dialogs.OpenedRecoveredEdits);
        Assert.False(IsOffered(id));
    }

    [Fact]
    public async Task AnotherDialogUpWhenTheDispatcherIsIdle_SkipsThisLaunch_AndMarksNothing()
    {
        string id = Write(RecoveredEditReason.ApplicationExit, Guid.NewGuid());
        RecoveredEditsLaunchOffer offer = NewOffer();
        await offer.StartAsync();
        _modalOpen = true;

        RunIdle();

        Assert.Empty(_dialogs.OpenedRecoveredEdits);
        Assert.Empty(_marks);

        // The offer is dropped for this launch, not held for later: a lock and an unlock do not revive it.
        _modalOpen = false;
        offer.OnWorkspaceLockStateChanged();
        RunIdle();

        Assert.Empty(_dialogs.OpenedRecoveredEdits);
        Assert.False(IsOffered(id));
    }

    [Fact]
    public void TheOffer_StartsInTheLoadedHandler_AfterTheLoad_AndBeforeTheUpdateWork()
    {
        string logic = ViewSource.HandlerBody(
            SourceStatements.Logic("src", "Heimdall.App", "MainWindow.xaml.cs"),
            "Loaded += async (_, _) =>");

        const string load = "if (viewModel.LoadCommand.CanExecute(null))";
        const string restore = "RestoreStartupSelection(viewModel);";
        const string offer = "_ = StartRecoveredEditsLaunchOfferAsync();";
        const string update = "await FinishStartupUpdatesAsync(viewModel);";

        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, load), "the view model load is not a step of the Loaded handler");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, restore), "the startup selection is not a step of the Loaded handler");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, offer), "the launch offer is not a step of the Loaded handler");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, update), "the update work is not a step of the Loaded handler");

        int offerAt = logic.IndexOf(offer, StringComparison.Ordinal);
        Assert.True(logic.IndexOf(load, StringComparison.Ordinal) < offerAt, "the offer starts before the load");
        Assert.True(logic.IndexOf(restore, StringComparison.Ordinal) < offerAt, "the offer starts before the startup selection");
        Assert.True(offerAt < logic.IndexOf(update, StringComparison.Ordinal), "the offer starts after the update work, which never completes");
    }

    [Fact]
    public void TheOffer_IsStartedFromTheMainWindow_NeverFromTheApplicationStartup()
    {
        string startup = ViewSource.HandlerBody(
            SourceStatements.Logic("src", "Heimdall.App", "App.xaml.cs"),
            "protected override async void OnStartup(");

        Assert.DoesNotContain("RecoveredEditsLaunchOffer", startup, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOffer_ResumesAfterAnUnlock_ThroughTheLockServiceItIsBuiltWith()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "App.xaml.cs");
        string factory = SourceStatements.Method(
            logic,
            "private RecoveredEditsLaunchOffer CreateRecoveredEditsLaunchOffer(IServiceProvider sp)");
        string registration = SourceStatements.Method(
            logic,
            "private void ConfigureServices(IServiceCollection services, string dataRoot)");

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(factory, "workspaceLock.LockStateChanged += offer.OnWorkspaceLockStateChanged;"),
            "the offer is not told when the workspace unlocks");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(factory, "return offer;"), "the factory does not return the offer");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(registration, "services.AddSingleton(CreateRecoveredEditsLaunchOffer);"),
            "the container does not build the offer through its factory");
    }

    private static RecoveredEditEntry Entry(string id, RecoveredEditReason reason, Guid process, bool offered)
        => new(
            id,
            FirstKept,
            process,
            reason,
            "profile-1",
            "Pane title",
            "host.example",
            "/etc/app/app.conf",
            "app.conf",
            RecoveredEditEncodingKind.Utf8,
            ReadOnlyMemory<byte>.Empty,
            DecodedWithFallback: false,
            offered);

    private string Write(RecoveredEditReason reason, Guid process)
    {
        Assert.True(_store.TryWrite(Request("text", reason: reason) with { ProcessId = process }, out string id));
        return id;
    }

    private bool IsOffered(string id)
        => _store.List(DateTimeOffset.UtcNow).Single(entry => entry.Id == id).Offered;

    private void RunIdle()
    {
        Action[] queued = [.. _idle];
        _idle.Clear();
        foreach (Action action in queued)
        {
            action();
        }
    }

    // The mark posts a pool-thread write; the double holds the post, then waits for the write.
    private async Task RunMarksAsync()
    {
        Action[] queued = [.. _marks];
        _marks.Clear();
        foreach (Action action in queued)
        {
            action();
        }

        for (int attempt = 0; attempt < 200; attempt++)
        {
            if (_store.List(DateTimeOffset.UtcNow).All(entry => entry.Offered || entry.Reason is RecoveredEditReason.Reconnect))
            {
                return;
            }

            await Task.Delay(10);
        }
    }

    private sealed class ThrowingLocalizer : ICountLocalizer
    {
        public string FormatCount(long count, string oneKey, string otherKey, params object[] args)
            => throw new InvalidOperationException("no wording");
    }

    private RecoveredEditsService NewService()
        => new(
            _store,
            _files,
            _dialogs,
            _localizer,
            new FakeUiDispatcher { InvokeAsyncActionHandler = _marks.Add },
            () => _locked);

    private RecoveredEditsLaunchOffer NewOffer()
        => new(
            _store,
            ThisProcess,
            NewService(),
            _localizer,
            () => _locked,
            () => _modalOpen,
            _idle.Add);
}
