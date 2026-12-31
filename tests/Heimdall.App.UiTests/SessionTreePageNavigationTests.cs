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

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Heimdall.App.Services;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels;

namespace Heimdall.App.UiTests;

/// <summary>
/// Guards Down, Up, Page Up, Page Down and End in the session tree, on the shipped row style: WPF
/// moves by the row's header part, and by the whole row, children included, when it finds none.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class SessionTreePageNavigationTests
{
    private const int TopFolderCount = 4;
    private const int SubFolderCount = 5;
    private const int ServersPerSubFolder = 100;
    private const int SessionsInAFolder = 8;
    private const int SessionsInTheShortLastFolder = 4;
    private const int MaxExpectedRealizedRows = 80;
    private const double LayoutTolerance = 1;
    private const int SessionsAbove = 20;
    private const int SessionsBefore = 3;
    private const int FewSessions = 5;
    private const int MoreSessionsThanAPage = 40;

    // How far, in pixels, the view reaches into a folder never shown: two depths at which a header
    // part with a height of its own was measured to move the landing of the jump.
    private const int ShallowDepth = 20;
    private const int DeeperDepth = 59;

    public enum StartingRow
    {
        OpenFolder,
        ClosedFolder,
        Session,
        SessionInTheLastFolder
    }

    [Theory]
    [InlineData(StartingRow.OpenFolder)]
    [InlineData(StartingRow.ClosedFolder)]
    [InlineData(StartingRow.Session)]
    [InlineData(StartingRow.SessionInTheLastFolder)]
    public Task PageKeys_Repeated_ReachBothEndsWithoutTurningBack(StartingRow start) =>
        SessionTreeHarness.RunAsync(CreateWithAShortLastFolder, harness =>
        {
            harness.Focus(RowToStartFrom(harness, start));

            PageToTheEnd(harness, Key.PageDown, static () => { });
            Assert.Equal(harness.VisibleRows().Count - 1, harness.FocusedRowIndex());

            PageToTheEnd(harness, Key.PageUp, static () => { });
            Assert.Equal(0, harness.FocusedRowIndex());
        });

    [Theory]
    [InlineData(StartingRow.OpenFolder)]
    [InlineData(StartingRow.ClosedFolder)]
    [InlineData(StartingRow.Session)]
    [InlineData(StartingRow.SessionInTheLastFolder)]
    public Task End_WithTheLastFolderOpen_ReachesItsLastSession(StartingRow start) =>
        SessionTreeHarness.RunAsync(CreateWithAShortLastFolder, harness =>
        {
            harness.Focus(RowToStartFrom(harness, start));

            harness.Press(Key.End);

            harness.AssertFocused(harness.Last.Servers[^1]);
        });

    /// <summary>
    /// The walk is made with Down because the defect needs the folder to be reached by scrolling.
    /// With few sessions the whole folder fits in the page, which WPF handles without the part.
    /// </summary>
    [Theory]
    [InlineData(FewSessions)]
    [InlineData(MoreSessionsThanAPage)]
    public Task Down_IntoAFolderReachedByScrolling_GoesToItsFirstSession(int sessions)
    {
        FolderViewModel above = SessionTreeHarness.CreateFolder("above", isExpanded: true, SessionsAbove);
        FolderViewModel target = SessionTreeHarness.CreateFolder("target", isExpanded: true, sessions);

        return SessionTreeHarness.RunAsync(() => SessionTreeHarness.Create([above, target]), harness =>
        {
            WalkDownTo(harness, target);

            harness.Press(Key.Down);

            harness.AssertFocused(target.Servers[0]);
        });
    }

    [Theory]
    [InlineData(FewSessions)]
    [InlineData(MoreSessionsThanAPage)]
    public Task Down_IntoANestedFolderReachedByScrolling_GoesToItsFirstSession(int sessions)
    {
        (IReadOnlyList<FolderViewModel> roots, _, FolderViewModel target) = CreateNestedFolders(sessions);

        return SessionTreeHarness.RunAsync(() => SessionTreeHarness.Create(roots), harness =>
        {
            WalkDownTo(harness, target);

            harness.Press(Key.Down);

            harness.AssertFocused(target.Servers[0]);
        });
    }

    [Theory]
    [InlineData(FewSessions)]
    [InlineData(MoreSessionsThanAPage)]
    public Task Up_FromANestedFolderReachedByScrolling_GoesToTheSessionAboveIt(int sessions)
    {
        (IReadOnlyList<FolderViewModel> roots, FolderViewModel above, FolderViewModel target) =
            CreateNestedFolders(sessions);

        return SessionTreeHarness.RunAsync(() => SessionTreeHarness.Create(roots), harness =>
        {
            WalkDownTo(harness, target);

            harness.Press(Key.Up);

            harness.AssertFocused(above.Servers[^1]);
        });
    }

    [Fact]
    public Task Down_ThroughAFolderReachedByScrolling_KeepsTheFocusedRowWhollyVisible()
    {
        FolderViewModel above = SessionTreeHarness.CreateFolder("above", isExpanded: true, SessionsAbove);
        FolderViewModel target = SessionTreeHarness.CreateFolder("target", isExpanded: true, MoreSessionsThanAPage);

        return SessionTreeHarness.RunAsync(() => SessionTreeHarness.Create([above, target]), harness =>
        {
            Action assertStop = WhollyVisibleCheck(harness);
            harness.Focus(harness.Folders[0]);

            int presses = harness.RowIndex(target.Servers[^1]);
            for (int press = 0; press < presses; press++)
            {
                harness.Press(Key.Down);
                assertStop();
            }

            harness.AssertFocused(target.Servers[^1]);
        });
    }

    [Fact]
    public Task PageKeys_ThroughALargeInventory_KeepTheFocusedRowWhollyVisible() =>
        SessionTreeHarness.RunAsync(CreateLargeInventory, harness =>
        {
            ScrollViewer viewer = Assert.Single(Descendants<ScrollViewer>(harness.Tree));
            ScrollContentPresenter viewport = Assert.Single(Descendants<ScrollContentPresenter>(viewer));
            int mostRealized = 0;
            Action assertVisible = WhollyVisibleCheck(harness);
            void AssertStop()
            {
                assertVisible();
                mostRealized = Math.Max(mostRealized, Descendants<TreeViewItem>(harness.Tree).Count());
            }

            harness.Focus(harness.Folders[0]);
            PageToTheEnd(harness, Key.PageDown, AssertStop);

            Assert.Equal(harness.VisibleRows().Count - 1, harness.FocusedRowIndex());
            TreeViewItem last = Assert.IsAssignableFrom<TreeViewItem>(Keyboard.FocusedElement);
            Assert.InRange(
                viewer.VerticalOffset + BoundsIn(last, viewport).Bottom,
                viewer.ExtentHeight - LayoutTolerance,
                viewer.ExtentHeight + LayoutTolerance);

            PageToTheEnd(harness, Key.PageUp, AssertStop);

            Assert.Equal(0, harness.FocusedRowIndex());
            Assert.InRange(mostRealized, 1, MaxExpectedRealizedRows);
        });

    /// <summary>
    /// A jump of the scroll bar, as the first move on a new tree. WPF places the children of a
    /// folder it has not shown yet from the desired height of the header part, so the part must
    /// have none. The top folders are alike, so the second one starts one share of the extent down.
    /// </summary>
    [Theory]
    [InlineData(ShallowDepth)]
    [InlineData(DeeperDepth)]
    public Task ScrollBarJump_EndingJustInsideAFolderNeverShown_LandsWhereAsked(int depth) =>
        SessionTreeHarness.RunAsync(CreateLargeInventory, harness =>
        {
            ScrollViewer viewer = Assert.Single(Descendants<ScrollViewer>(harness.Tree));
            double extent = viewer.ExtentHeight;
            double asked = (extent / TopFolderCount) - viewer.ViewportHeight + depth;

            viewer.ScrollToVerticalOffset(asked);
            SessionTreeHarness.PumpDispatcher();

            Assert.InRange(viewer.VerticalOffset, asked - LayoutTolerance, asked + LayoutTolerance);
            Assert.InRange(viewer.ExtentHeight, extent - LayoutTolerance, extent + LayoutTolerance);
        });

    /// <summary>A check that the focused row, outline included, lies wholly in the viewport.</summary>
    private static Action WhollyVisibleCheck(SessionTreeHarness harness)
    {
        ScrollViewer viewer = Assert.Single(Descendants<ScrollViewer>(harness.Tree));
        ScrollContentPresenter viewport = Assert.Single(Descendants<ScrollContentPresenter>(viewer));
        return () =>
        {
            TreeViewItem row = Assert.IsAssignableFrom<TreeViewItem>(Keyboard.FocusedElement);
            FrameworkElement border = Assert.IsAssignableFrom<FrameworkElement>(
                row.Template.FindName("SelectionBorder", row));
            Rect bounds = BoundsIn(border, viewport);
            Assert.False(
                TreeInteractionState.NeedsBringIntoView(bounds, new Rect(viewport.RenderSize)),
                $"{SessionTreeHarness.Describe(row.DataContext)} is clipped: top {bounds.Top}, "
                    + $"bottom {bounds.Bottom}, viewport height {viewport.RenderSize.Height}");
        };
    }

    /// <summary>The focused row, with the rows walked so far in the message when there is none.</summary>
    private static object RequireFocusedRow(IReadOnlyList<object> walked)
    {
        object? item = SessionTreeHarness.FocusedItem();
        if (item is null)
        {
            Assert.Fail(
                "The focus is not on a row. Rows walked: "
                    + string.Join(" > ", walked.Select(SessionTreeHarness.Describe)));
        }

        return item;
    }

    /// <summary>Presses Down from the first row until the folder is reached.</summary>
    private static void WalkDownTo(SessionTreeHarness harness, FolderViewModel folder)
    {
        harness.Focus(harness.Folders[0]);
        int presses = harness.RowIndex(folder);
        for (int press = 0; press < presses; press++)
        {
            harness.Press(Key.Down);
        }

        harness.AssertFocused(folder);
    }

    /// <summary>
    /// A root folder of a few sessions, then a root folder holding "above" and "target".
    /// </summary>
    private static (IReadOnlyList<FolderViewModel> Roots, FolderViewModel Above, FolderViewModel Target)
        CreateNestedFolders(int targetSessions)
    {
        FolderViewModel before = SessionTreeHarness.CreateFolder("before", isExpanded: true, SessionsBefore);
        FolderViewModel parent = SessionTreeHarness.CreateFolder("parent", isExpanded: true, serverCount: 0);
        FolderViewModel above = SessionTreeHarness.CreateFolder("above", isExpanded: true, SessionsAbove);
        FolderViewModel target = SessionTreeHarness.CreateFolder("target", isExpanded: true, targetSessions);
        parent.SubFolders.Add(above);
        parent.SubFolders.Add(target);
        return ([before, parent], above, target);
    }

    /// <summary>
    /// Four root folders, the third one closed, the last one short enough to fit in a page: the
    /// case in which WPF, finding no header part, stops on that folder instead of going into it.
    /// </summary>
    private static SessionTreeHarness CreateWithAShortLastFolder() => SessionTreeHarness.Create(
    [
        SessionTreeHarness.CreateFolder("first", isExpanded: true, SessionsInAFolder),
        SessionTreeHarness.CreateFolder("middle", isExpanded: true, SessionsInAFolder),
        SessionTreeHarness.CreateFolder("closed", isExpanded: false, SessionsInAFolder),
        SessionTreeHarness.CreateFolder("last", isExpanded: true, SessionsInTheShortLastFolder)
    ]);

    private static object RowToStartFrom(SessionTreeHarness harness, StartingRow start) => start switch
    {
        StartingRow.OpenFolder => harness.Middle,
        StartingRow.ClosedFolder => harness.Closed,
        StartingRow.Session => harness.Middle.Servers[0],
        _ => harness.Last.Servers[0]
    };

    /// <summary>
    /// Presses the page key until the focus stops moving, refusing any step back.
    /// </summary>
    private static void PageToTheEnd(SessionTreeHarness harness, Key key, Action assertStop)
    {
        IReadOnlyList<object> rows = harness.VisibleRows();
        Dictionary<object, int> indexes = rows
            .Select((row, index) => (row, index))
            .ToDictionary(pair => pair.row, pair => pair.index, ReferenceEqualityComparer.Instance);
        List<object> walked = [];
        walked.Add(RequireFocusedRow(walked));
        int current = indexes[walked[^1]];

        for (int press = 0; press < rows.Count; press++)
        {
            harness.Press(key);
            walked.Add(RequireFocusedRow(walked));
            int next = indexes[walked[^1]];
            assertStop();
            if (next == current)
            {
                return;
            }

            Assert.True(
                key == Key.PageDown ? next > current : next < current,
                $"{key} went from row {current} back to row {next}");
            current = next;
        }

        Assert.Fail($"{key} never stopped moving");
    }

    private static SessionTreeHarness CreateLargeInventory()
    {
        List<FolderViewModel> roots = [];
        for (int top = 0; top < TopFolderCount; top++)
        {
            FolderViewModel folder = SessionTreeHarness.CreateFolder($"top{top}", isExpanded: true, serverCount: 0);
            for (int sub = 0; sub < SubFolderCount; sub++)
            {
                folder.SubFolders.Add(SessionTreeHarness.CreateFolder(
                    $"top{top}-sub{sub}", isExpanded: true, ServersPerSubFolder));
            }

            roots.Add(folder);
        }

        return SessionTreeHarness.Create(roots);
    }

    private static Rect BoundsIn(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T nested in Descendants<T>(child))
            {
                yield return nested;
            }
        }
    }
}
