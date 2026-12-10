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

using System.ComponentModel;
using System.Windows.Data;
using Heimdall.App.ViewModels.CommandLibrary;
using TwinShell.Core.Enums;
using ActionModel = TwinShell.Core.Models.Action;

namespace Heimdall.App.ViewModels;

/// <summary>
/// Filtering and search ranking partial of <see cref="CommandLibraryViewModel"/>.
/// Owns the debounced relevance search against <see cref="ISearchService"/>
/// and the synchronous predicate consumed by the view's <c>ICollectionView</c>.
/// </summary>
public sealed partial class CommandLibraryViewModel
{
    /// <summary>
    /// Default debounce delay (ms) before issuing a relevance search after the
    /// user pauses typing. Mirrors the original code-behind value.
    /// </summary>
    private const int SearchDebounceMs = 200;

    /// <summary>
    /// Waits out the search debounce. A test seam: the default is the real delay, and a test
    /// replaces it to know when a search is waiting and to end that wait itself, so an
    /// interleaving does not depend on elapsed time.
    /// </summary>
    internal Func<TimeSpan, CancellationToken, Task> SearchDebounceDelay { get; set; } =
        static (delay, token) => Task.Delay(delay, token);

    /// <summary>
    /// Debounces and runs a relevance search for <paramref name="term"/>. The
    /// VM owns the cancellation token source so rapid typing collapses into a
    /// single executed query. After this returns the view should refresh its
    /// <c>ICollectionView</c> and call <see cref="ResultCountText"/> for the
    /// header line.
    /// </summary>
    /// <param name="term">Raw user input. Whitespace is trimmed.</param>
    public async Task ApplySearchAsync(string term)
    {
        if (!ReferenceEquals(SearchText, term ?? string.Empty) && SearchText != (term ?? string.Empty))
        {
            SearchText = term ?? string.Empty;
        }
        var trimmed = (term ?? string.Empty).Trim();

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        try
        {
            await SearchDebounceDelay(TimeSpan.FromMilliseconds(SearchDebounceMs), token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (trimmed.Length == 0)
        {
            _lastSearchTerm = string.Empty;
            _searchRanks = null;
            ApplyGroupingForSearch(isSearching: false);
            RefreshActionsView();
            return;
        }

        if (trimmed == _lastSearchTerm)
        {
            // Same query - no work needed, but ensure the view still reflects
            // ordering (e.g., after a selection toggled it off and on).
            ApplyGroupingForSearch(isSearching: true);
            RefreshActionsView();
            return;
        }

        if (_searchService is null) return;

        try
        {
            var sources = _allEntries.Select(static e => e.Source).ToList();
            // The category is matched by its stored key and by the label the operator sees.
            var ranked = (await _searchService.SearchAsync(sources, trimmed, ResolveCategoryLabel)).ToList();

            // The debounce above cancels the delay, not the query: once a search is in
            // flight nothing stops it, so two can overlap and finish out of order. A
            // superseded result is dropped here rather than installed over the newer one.
            if (token.IsCancellationRequested) return;

            _searchRanks = BuildRanks(ranked);

            // Claimed only by the query whose results are actually installed. Assigning
            // this before the await was what made a stale result stick: the next
            // identical term short-circuited on this field and re-published the state
            // the losing query had left behind.
            _lastSearchTerm = trimmed;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;

            Heimdall.Core.Logging.FileLogger.Warn(
                $"[CommandLibrary] Search failed: {ex.Message}");
            _searchRanks = null;

            // A failed term is not claimed either, so retyping it retries the search
            // instead of short-circuiting into the unfiltered list.
            _lastSearchTerm = string.Empty;
        }

        ApplyGroupingForSearch(isSearching: _searchRanks is not null);
        RefreshActionsView();
    }

    /// <summary>
    /// Turns the search service's ordered results into a rank-by-id lookup.
    /// </summary>
    /// <remarks>
    /// A duplicate id keeps its best (lowest) rank rather than throwing: the ranking
    /// comes from a service this view model does not own, and a duplicated result is a
    /// reason to show the action once, not to drop the whole search.
    /// </remarks>
    private static Dictionary<string, int> BuildRanks(IReadOnlyList<ActionModel> ranked)
    {
        var ranks = new Dictionary<string, int>(ranked.Count, StringComparer.Ordinal);
        for (var i = 0; i < ranked.Count; i++)
        {
            ranks.TryAdd(ranked[i].Id, i);
        }

        return ranks;
    }

    /// <summary>
    /// Switches the <see cref="ActionsView"/> between grouped-by-category
    /// (no search) and flat-sorted-by-rank (active search). Moved from the
    /// view's imperative path so Phase B XAML does not need to touch the
    /// collection view directly.
    /// </summary>
    private void ApplyGroupingForSearch(bool isSearching)
    {
        if (_actionsView is null) return;

        if (isSearching)
        {
            _actionsView.GroupDescriptions.Clear();
            _actionsView.SortDescriptions.Clear();
            _actionsView.SortDescriptions.Add(
                new SortDescription(
                    nameof(CommandLibraryActionEntry.SearchRank),
                    ListSortDirection.Ascending));
        }
        else if (_actionsView.GroupDescriptions.Count == 0)
        {
            _actionsView.SortDescriptions.Clear();
            _actionsView.GroupDescriptions.Add(
                new PropertyGroupDescription(nameof(CommandLibraryActionEntry.CategoryLabel)));
        }
    }

    /// <summary>
    /// Synchronous filter predicate consumed by the view's
    /// <c>CollectionViewSource</c>. Combines platform / risk / category /
    /// favorites toggles and the active relevance search.
    /// </summary>
    /// <param name="entry">The candidate entry.</param>
    /// <returns>True if the entry should be visible.</returns>
    public bool ShouldShowAction(CommandLibraryActionEntry entry)
    {
        // Platform filter (1 = Windows, 2 = Linux, "Both" passes either)
        if (PlatformFilterIndex == PlatformFilterWindows
            && entry.Source.Platform != Platform.Windows
            && entry.Source.Platform != Platform.Both)
        {
            return false;
        }
        if (PlatformFilterIndex == PlatformFilterLinux
            && entry.Source.Platform != Platform.Linux
            && entry.Source.Platform != Platform.Both)
        {
            return false;
        }

        // Risk filter (0 = All, 1+ = CriticalityLevel offset by 1)
        if (RiskFilterIndex > 0)
        {
            var expectedLevel = (CriticalityLevel)(RiskFilterIndex - 1);
            if (entry.Source.Level != expectedLevel)
            {
                return false;
            }
        }

        // Favorites toggle (orthogonal to other filters)
        if (FavoritesFilterActive && !_favoriteIds.Contains(entry.Source.Id))
        {
            return false;
        }

        // Category filter (0 = All, 1..N = index into Categories)
        if (CategoryFilterIndex > 0)
        {
            var idx = CategoryFilterIndex - 1;
            if (idx >= _categoryList.Count)
            {
                return false;
            }
            if (!string.Equals(entry.Source.Category, _categoryList[idx], StringComparison.Ordinal))
            {
                return false;
            }
        }

        // Tag filter (0 = All, 1..N = index into the loaded tag list). Matched without
        // regard to case, because a tag is something a person typed twice.
        if (TagFilterIndex > 0)
        {
            var index = TagFilterIndex - 1;
            if (index >= _tagList.Count)
            {
                return false;
            }

            var wanted = _tagList[index];
            if (!(entry.Source.Tags ?? []).Any(
                    tag => string.Equals(tag?.Trim(), wanted, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        // Search filter (only consider entries the search service ranked)
        if (_searchRanks is not null && !_searchRanks.ContainsKey(entry.Source.Id))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Computes the localized "X of Y results" header text. <paramref name="visibleCount"/>
    /// is the number the view's <c>ICollectionView</c> currently renders.
    /// </summary>
    public string FormatResultCount(int visibleCount)
        => string.Format(LocalizeKey("ToolCmdLibResultCountFormat"), visibleCount, _allEntries.Count);

    /// <summary>
    /// True when there are active filter or search constraints that would
    /// hide entries. Used by the view to choose between the "no results" and
    /// "empty library" states.
    /// </summary>
    public bool HasActiveFilters
        => FavoritesFilterActive
        || CategoryFilterIndex > 0
        || TagFilterIndex > 0
        || PlatformFilterIndex > 0
        || RiskFilterIndex > 0
        || !string.IsNullOrEmpty(_lastSearchTerm);

    private string ResolveCategoryLabel(string category)
        => CommandPresentationResolver.ResolveCategoryLabel(category, LocalizeKey);

    private void ResetSearchState()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _searchRanks = null;
        _lastSearchTerm = string.Empty;
        SearchText = string.Empty;
    }
}
