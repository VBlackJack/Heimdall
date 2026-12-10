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

using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Heimdall.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Services;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins that a reload resolves the selection again among the fresh entries.
/// </summary>
/// <remarks>
/// The reload rebuilds every row. <see cref="CommandLibraryViewModel.SelectedEntry"/> used to
/// keep the object from before it, a row no longer in <see cref="CommandLibraryViewModel.AllEntries"/>,
/// whose action could even have been deleted. Run on one dispatcher thread, as the view runs
/// it: the reload rebuilds a collection view, which refuses changes from another thread.
/// </remarks>
public sealed class CommandLibraryReloadSelectionTests
{
    [Fact]
    public void AfterAReload_TheSelectedEntryIsOneOfTheFreshEntries()
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = new FakeActionService(
            [
                CommandLibraryTestHelpers.CreateLinuxAction("tail", "Tail a log", "tail -f /var/log/syslog"),
                CommandLibraryTestHelpers.CreateLinuxAction("disk", "Disk usage", "df -h"),
            ]);
            using var viewModel = await CreateViewModelAsync(actions);
            viewModel.SelectedEntry = viewModel.AllEntries.Single(entry => entry.Source.Id == "disk");
            var before = viewModel.SelectedEntry;

            await viewModel.ReloadAsync();

            Assert.NotNull(viewModel.SelectedEntry);
            Assert.NotSame(before, viewModel.SelectedEntry);
            Assert.Contains(viewModel.AllEntries, entry => ReferenceEquals(entry, viewModel.SelectedEntry));
            Assert.Equal("disk", viewModel.SelectedEntry!.Source.Id);
        });
    }

    [Fact]
    public void AfterTheSelectedActionIsDeleted_NothingIsSelected()
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = new FakeActionService(
            [
                CommandLibraryTestHelpers.CreateLinuxAction("tail", "Tail a log", "tail -f /var/log/syslog"),
                CommandLibraryTestHelpers.CreateLinuxAction("disk", "Disk usage", "df -h"),
            ]);
            using var viewModel = await CreateViewModelAsync(actions);
            viewModel.SelectedEntry = viewModel.AllEntries.Single(entry => entry.Source.Id == "disk");

            await actions.DeleteActionAsync("disk");
            await viewModel.ReloadAsync();

            Assert.Null(viewModel.SelectedEntry);
        });
    }

    [Fact]
    public void AfterASingleReload_TheSelectionAndTheSearchTextAreKept()
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);

            await viewModel.ReloadAsync();

            AssertDiskSelectedAmongFreshEntries(viewModel);
            Assert.Equal(SearchTerm, viewModel.SearchText);
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst)]
    [InlineData(OverlapOrder.BothLoadsEndTogether)]
    public void WhenTwoReloadsOverlap_TheSelectedActionStaysSelected(OverlapOrder order)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);

            await RunOverlappingReloadsAsync(viewModel, actions, order, whileBothAreLoading: null);

            AssertDiskSelectedAmongFreshEntries(viewModel);
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst)]
    [InlineData(OverlapOrder.BothLoadsEndTogether)]
    public void WhenTwoReloadsOverlap_TheSearchTextIsKept(OverlapOrder order)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);

            await RunOverlappingReloadsAsync(viewModel, actions, order, whileBothAreLoading: null);

            Assert.Equal(SearchTerm, viewModel.SearchText);
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst)]
    [InlineData(OverlapOrder.BothLoadsEndTogether)]
    public void WhenTheOperatorSelectsAnActionDuringOverlappingReloads_ThatSelectionWins(OverlapOrder order)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);

            await RunOverlappingReloadsAsync(
                viewModel,
                actions,
                order,
                whileBothAreLoading: () => viewModel.SelectedEntry = viewModel.AllEntries.Single(entry => entry.Source.Id == "tail"));

            Assert.NotNull(viewModel.SelectedEntry);
            Assert.Equal("tail", viewModel.SelectedEntry!.Source.Id);
            Assert.Contains(viewModel.AllEntries, entry => ReferenceEquals(entry, viewModel.SelectedEntry));
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst)]
    [InlineData(OverlapOrder.BothLoadsEndTogether)]
    public void WhenTheSelectedActionIsDeletedDuringOverlappingReloads_NothingIsSelected(OverlapOrder order)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);

            await RunOverlappingReloadsAsync(
                viewModel,
                actions,
                order,
                whileBothAreLoading: () => actions.DeleteActionAsync("disk").GetAwaiter().GetResult());

            Assert.Null(viewModel.SelectedEntry);
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst)]
    [InlineData(OverlapOrder.BothLoadsEndTogether)]
    public void WhenTheSearchIsClearedDuringOverlappingReloads_ItStaysCleared(OverlapOrder order)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);
            viewModel.SearchDebounceDelay = EndsAtOnce;

            await RunOverlappingReloadsAsync(
                viewModel,
                actions,
                order,
                whileBothAreLoading: () =>
                {
                    // The reloads have already emptied the box, so a clear has to follow a keystroke.
                    viewModel.SearchText = "x";
                    viewModel.SearchText = string.Empty;
                });

            Assert.Equal(string.Empty, viewModel.SearchText);
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst)]
    public void WhenTheSearchIsClearedBetweenTwoLoads_ItStaysCleared(OverlapOrder order)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);
            viewModel.SearchDebounceDelay = EndsAtOnce;

            await RunOverlappingReloadsAsync(
                viewModel,
                actions,
                order,
                whileBothAreLoading: null,
                afterFirstLoadEnds: () =>
                {
                    // The load that ended has put the search back in the box; the operator clears it.
                    Assert.Equal(SearchTerm, viewModel.SearchText);
                    viewModel.SearchText = string.Empty;
                });

            Assert.Equal(string.Empty, viewModel.SearchText);
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst)]
    public void WhenAnotherSearchIsTypedBetweenTwoLoads_ThatSearchIsKept(OverlapOrder order)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);
            viewModel.SearchDebounceDelay = EndsAtOnce;
            const string typed = "tail";

            await RunOverlappingReloadsAsync(
                viewModel,
                actions,
                order,
                whileBothAreLoading: null,
                afterFirstLoadEnds: () => viewModel.SearchText = typed);

            Assert.Equal(typed, viewModel.SearchText);
        });
    }

    [Fact]
    public void WhenTheSearchIsClearedWhileTheLastReloadWaitsOutTheDebounce_ItStaysCleared()
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);
            var debounce = new DebounceGate();
            viewModel.SearchDebounceDelay = debounce.Delay;
            var loadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            actions.GetAllActionsGate = () => loadGate.Task;

            var reload = viewModel.ReloadAsync();
            var waiting = debounce.NextWaitStartedAsync();
            loadGate.SetResult();
            await waiting;

            viewModel.SearchText = string.Empty;
            debounce.EndAllWaits();
            await reload.WaitAsync(HangBound);

            Assert.Equal(string.Empty, viewModel.SearchText);
            AssertDiskSelectedAmongFreshEntries(viewModel);
        });
    }

    [Fact]
    public void WhenASecondReloadStartsDuringTheFirstOnesDebounce_TheSelectionAndTheSearchAreKept()
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);
            var debounce = new DebounceGate();
            viewModel.SearchDebounceDelay = debounce.Delay;
            var gates = new Queue<TaskCompletionSource>();
            var firstLoad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondLoad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gates.Enqueue(firstLoad);
            gates.Enqueue(secondLoad);
            actions.GetAllActionsGate = () => gates.Dequeue().Task;

            var first = viewModel.ReloadAsync();
            var firstWaiting = debounce.NextWaitStartedAsync();
            firstLoad.SetResult();
            await firstWaiting;

            var second = viewModel.ReloadAsync();
            var secondWaiting = debounce.NextWaitStartedAsync();
            secondLoad.SetResult();
            await secondWaiting;
            debounce.EndAllWaits();
            await Task.WhenAll(first, second).WaitAsync(HangBound);

            AssertDiskSelectedAmongFreshEntries(viewModel);
            Assert.Equal(SearchTerm, viewModel.SearchText);
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst, true)]
    [InlineData(OverlapOrder.FirstLoadEndsFirst, false)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst, true)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst, false)]
    [InlineData(OverlapOrder.BothLoadsEndTogether, true)]
    [InlineData(OverlapOrder.BothLoadsEndTogether, false)]
    public void WhenOneOfTwoOverlappingReloadsNamesAnAction_ThatActionIsSelected(OverlapOrder order, bool firstNamesIt)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);

            await RunOverlappingReloadsAsync(
                viewModel,
                actions,
                order,
                whileBothAreLoading: null,
                firstActionId: firstNamesIt ? "tail" : null,
                secondActionId: firstNamesIt ? null : "tail");

            Assert.NotNull(viewModel.SelectedEntry);
            Assert.Equal("tail", viewModel.SelectedEntry!.Source.Id);
            Assert.Contains(viewModel.AllEntries, entry => ReferenceEquals(entry, viewModel.SelectedEntry));
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst, true)]
    [InlineData(OverlapOrder.FirstLoadEndsFirst, false)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst, true)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst, false)]
    [InlineData(OverlapOrder.BothLoadsEndTogether, true)]
    [InlineData(OverlapOrder.BothLoadsEndTogether, false)]
    public void AfterAnOverlapWhereOneLoadFailed_TheNextSingleReloadBehavesNormally(OverlapOrder order, bool firstFails)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            await SelectDiskAndSearchAsync(viewModel);

            await RunOverlappingReloadsAsync(
                viewModel,
                actions,
                order,
                whileBothAreLoading: null,
                firstLoadFails: firstFails,
                secondLoadFails: !firstFails);
            AssertDiskSelectedAmongFreshEntries(viewModel);

            // Nothing from the overlap may leak into the next reload: it keeps the pick made after it.
            actions.GetAllActionsGate = null;
            viewModel.SelectedEntry = viewModel.AllEntries.Single(entry => entry.Source.Id == "tail");
            await viewModel.ReloadAsync();

            Assert.NotNull(viewModel.SelectedEntry);
            Assert.Equal("tail", viewModel.SelectedEntry!.Source.Id);
            Assert.Contains(viewModel.AllEntries, entry => ReferenceEquals(entry, viewModel.SelectedEntry));
            Assert.Equal(SearchTerm, viewModel.SearchText);
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst)]
    [InlineData(OverlapOrder.BothLoadsEndTogether)]
    public void WhenAnActionIsPickedInTheBoundListDuringOverlappingReloads_ThatPickSurvivesTheRebuild(OverlapOrder order)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            var list = AttachActionList(viewModel);
            viewModel.SelectedEntry = viewModel.AllEntries.Single(entry => entry.Source.Id == "disk");
            Assert.Same(viewModel.SelectedEntry, list.SelectedItem);

            var selectionSeen = new List<string?>();
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CommandLibraryViewModel.SelectedEntry))
                {
                    selectionSeen.Add(viewModel.SelectedEntry?.Source.Id);
                }
            };

            await RunOverlappingReloadsAsync(
                viewModel,
                actions,
                order,
                whileBothAreLoading: () =>
                    list.SelectedItem = viewModel.AllEntries.Single(entry => entry.Source.Id == "tail"));

            // The bound list is what pushes a null into the view model when the entries are rebuilt.
            Assert.True(
                selectionSeen.Skip(selectionSeen.IndexOf("tail")).Contains(null),
                "seen: " + string.Join(",", selectionSeen.Select(id => id ?? "null")));
            Assert.NotNull(viewModel.SelectedEntry);
            Assert.Equal("tail", viewModel.SelectedEntry!.Source.Id);
            Assert.Same(viewModel.SelectedEntry, list.SelectedItem);
            Assert.Contains(viewModel.AllEntries, entry => ReferenceEquals(entry, viewModel.SelectedEntry));
        });
    }

    [Theory]
    [InlineData(OverlapOrder.FirstLoadEndsFirst)]
    [InlineData(OverlapOrder.SecondLoadEndsFirst)]
    [InlineData(OverlapOrder.BothLoadsEndTogether)]
    public void WhenTheSelectionIsClearedInTheBoundListDuringOverlappingReloads_NothingIsSelected(OverlapOrder order)
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            var list = AttachActionList(viewModel);
            viewModel.SelectedEntry = viewModel.AllEntries.Single(entry => entry.Source.Id == "disk");

            await RunOverlappingReloadsAsync(
                viewModel,
                actions,
                order,
                whileBothAreLoading: () =>
                {
                    // The reloads have already emptied the list, so a deselection follows a pick.
                    list.SelectedItem = viewModel.AllEntries.Single(entry => entry.Source.Id == "tail");
                    list.SelectedItem = null;
                });

            Assert.Null(viewModel.SelectedEntry);
            Assert.Null(list.SelectedItem);
        });
    }

    [Fact]
    public void WhenTheEntriesAreRebuilt_TheBoundListPushesANullIntoTheSelection()
    {
        StaDispatcherRunner.Run(async () =>
        {
            var actions = CreateActions();
            using var viewModel = await CreateViewModelAsync(actions);
            var list = AttachActionList(viewModel);
            viewModel.SelectedEntry = viewModel.AllEntries.Single(entry => entry.Source.Id == "disk");
            Assert.Same(viewModel.SelectedEntry, list.SelectedItem);

            viewModel.AllEntries.Clear();

            Assert.Null(list.SelectedItem);
            Assert.Null(viewModel.SelectedEntry);
        });
    }

    /// <summary>The order in which the two gated loads of an overlap are let through.</summary>
    public enum OverlapOrder
    {
        /// <summary>The first load ends and its reload returns, then the second.</summary>
        FirstLoadEndsFirst,

        /// <summary>The second load ends and its reload returns, then the first.</summary>
        SecondLoadEndsFirst,

        /// <summary>Both loads are let through at once.</summary>
        BothLoadsEndTogether,
    }

    private const string SearchTerm = "disk";

    /// <summary>Upper bound that turns a hang into a failure; never used as a wait.</summary>
    private static readonly TimeSpan HangBound = TimeSpan.FromSeconds(30);

    private static FakeActionService CreateActions() => new(
    [
        CommandLibraryTestHelpers.CreateLinuxAction("tail", "Tail a log", "tail -f /var/log/syslog"),
        CommandLibraryTestHelpers.CreateLinuxAction("disk", "Disk usage", "df -h"),
    ]);

    private static async Task SelectDiskAndSearchAsync(CommandLibraryViewModel viewModel)
    {
        await viewModel.ApplySearchAsync(SearchTerm);
        viewModel.SelectedEntry = viewModel.AllEntries.Single(entry => entry.Source.Id == "disk");
    }

    private static void AssertDiskSelectedAmongFreshEntries(CommandLibraryViewModel viewModel)
    {
        Assert.NotNull(viewModel.SelectedEntry);
        Assert.Equal("disk", viewModel.SelectedEntry!.Source.Id);
        Assert.Contains(viewModel.AllEntries, entry => ReferenceEquals(entry, viewModel.SelectedEntry));
    }

    /// <summary>
    /// Starts two reloads, each held at its load, and lets them through in the given order.
    /// </summary>
    /// <param name="viewModel">The library under test.</param>
    /// <param name="actions">The action source whose loads are gated.</param>
    /// <param name="order">Which load ends first.</param>
    /// <param name="whileBothAreLoading">Runs once both reloads are held at their load.</param>
    private static async Task RunOverlappingReloadsAsync(
        CommandLibraryViewModel viewModel,
        FakeActionService actions,
        OverlapOrder order,
        Action? whileBothAreLoading,
        Action? afterFirstLoadEnds = null,
        string? firstActionId = null,
        string? secondActionId = null,
        bool firstLoadFails = false,
        bool secondLoadFails = false)
    {
        var gates = new Queue<TaskCompletionSource>();
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gates.Enqueue(firstGate);
        gates.Enqueue(secondGate);
        actions.GetAllActionsGate = () => gates.Dequeue().Task;

        var first = firstActionId is null ? viewModel.ReloadAsync() : viewModel.ReloadAsync(firstActionId);
        var second = secondActionId is null ? viewModel.ReloadAsync() : viewModel.ReloadAsync(secondActionId);
        Assert.Empty(gates);

        whileBothAreLoading?.Invoke();

        void EndLoad(TaskCompletionSource gate, bool fails)
        {
            if (fails)
            {
                gate.SetException(new InvalidOperationException("The load failed."));
            }
            else
            {
                gate.SetResult();
            }
        }

        switch (order)
        {
            case OverlapOrder.FirstLoadEndsFirst:
                EndLoad(firstGate, firstLoadFails);
                await first.WaitAsync(HangBound);
                afterFirstLoadEnds?.Invoke();
                EndLoad(secondGate, secondLoadFails);
                await second.WaitAsync(HangBound);
                break;
            case OverlapOrder.SecondLoadEndsFirst:
                EndLoad(secondGate, secondLoadFails);
                await second.WaitAsync(HangBound);
                afterFirstLoadEnds?.Invoke();
                EndLoad(firstGate, firstLoadFails);
                await first.WaitAsync(HangBound);
                break;
            default:
                EndLoad(firstGate, firstLoadFails);
                EndLoad(secondGate, secondLoadFails);
                await Task.WhenAll(first, second).WaitAsync(HangBound);
                break;
        }
    }

    /// <summary>
    /// A search debounce the test ends itself: it says when a wait has begun and ends every
    /// pending wait on demand, honouring cancellation the way the real delay does.
    /// </summary>
    private sealed class DebounceGate
    {
        private readonly List<TaskCompletionSource> _waits = [];
        private TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Delay(TimeSpan delay, CancellationToken token)
        {
            var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => wait.TrySetCanceled(token));
            _waits.Add(wait);
            _started.TrySetResult();
            return wait.Task;
        }

        /// <summary>Completes when the next wait begins; ask for it before causing the wait.</summary>
        public Task NextWaitStartedAsync()
        {
            _started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _started.Task.WaitAsync(HangBound);
        }

        public void EndAllWaits()
        {
            foreach (var wait in _waits)
            {
                wait.TrySetResult();
            }
        }
    }

    /// <summary>A debounce that ends at once, so a search edit made by the test needs no wait.</summary>
    private static Task EndsAtOnce(TimeSpan delay, CancellationToken token)
        => token.IsCancellationRequested ? Task.FromCanceled(token) : Task.CompletedTask;

    /// <summary>Binds a real list to the library the way the view does (CommandLibraryView.xaml).</summary>
    private static ListView AttachActionList(CommandLibraryViewModel viewModel)
    {
        var list = new ListView { DataContext = viewModel };
        list.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(CommandLibraryViewModel.ActionsView)));
        list.SetBinding(
            Selector.SelectedItemProperty,
            new Binding(nameof(CommandLibraryViewModel.SelectedEntry)) { Mode = BindingMode.TwoWay });
        return list;
    }

    private static async Task<CommandLibraryViewModel> CreateViewModelAsync(FakeActionService actions)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILocalizationService, FakeTwinShellLocalizationService>();
        services.AddScoped<IActionService>(_ => actions);
        services.AddScoped<IFavoritesService, FakeFavoritesService>();
        services.AddScoped<ISearchService, SearchService>();
        services.AddScoped<ICommandGeneratorService, CommandGeneratorService>();

        var viewModel = new CommandLibraryViewModel(
            services.BuildServiceProvider(),
            configManager: null!,
            await CommandLibraryTestHelpers.CreateAppLocalizerAsync(),
            new SilentDialogService(),
            gitSyncService: null!,
            transferService: null!);

        await viewModel.InitializeAsync(targetHost: null);
        return viewModel;
    }
}
