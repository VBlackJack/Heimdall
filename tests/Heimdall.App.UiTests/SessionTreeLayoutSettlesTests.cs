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

using Heimdall.App.UiTests.Infrastructure;

namespace Heimdall.App.UiTests;

/// <summary>
/// The session tree's layout comes to rest. Its scrolling estimates the height of the rows it has
/// not shown yet from the ones it has, so a row that changes height just after it is laid out moves
/// the estimate, which brings in other new rows, which change height in turn: with folders of very
/// unequal sizes this went on for ever and froze the window.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class SessionTreeLayoutSettlesTests
{
    private const double SmallTreeHeight = 600;
    private const double TallTreeHeight = 1280;
    private const double TallerTreeHeight = 1408;

    /// <summary>
    /// Sessions per subfolder; a negative count is a closed subfolder. Found by a random search and
    /// then shrunk: many small folders, and two large ones among the last.
    /// </summary>
    private static readonly int[] UnequalFolders =
    [
        12, -1, -1, 4, 3, -1, 8, 8, -1, -1, 12, 8, 3, -1, 4, 12, 1, 8, -1, 4, 4, 2, -1, 5, 1, -1, 60, 1, -1, 4, 30
    ];

    /// <summary>Where the scroll bar is dropped, in pixels.</summary>
    private const double JumpOffset = 4074;

    private const int WheelNotches = 5;

    /// <summary>
    /// Panel measures a taller tree may cost. It costs 25 when every row keeps its height. With
    /// rows that shrink once laid out it took 56,692, and another inventory was still going after
    /// 900,000.
    /// </summary>
    private const int ResizeMeasureLimit = 250;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task NewSessionRow_KeepsTheHeightOfItsFirstLayout(bool searching, bool compact) =>
        ShippedSessionTree.RunAsync(
            ShippedSessionTree.TopFolderWithSubfolders(5, 40),
            SmallTreeHeight,
            searching,
            compact,
            _ =>
            {
                Assert.NotEmpty(LayoutRecordingPanel.SessionRowHeights);
                string[] changes =
                [
                    .. LayoutRecordingPanel.SessionRowHeights
                        .Where(heights => heights.Count > 1)
                        .Select(heights => string.Join(" then ", heights))
                        .Distinct()
                ];
                Assert.True(
                    changes.Length == 0,
                    "new rows changed height once laid out: " + string.Join("; ", changes));
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TallerWindow_AfterAJumpAndTheWheel_ComesToRest(bool searching) =>
        ShippedSessionTree.RunAsync(
            ShippedSessionTree.TopFolderWithSubfolders(UnequalFolders),
            TallTreeHeight,
            searching,
            compact: false,
            tree =>
            {
                tree.JumpTo(JumpOffset);
                tree.WheelDown(WheelNotches);
                double viewport = tree.Viewer.ViewportHeight;
                LayoutRecordingPanel.Reset();

                // The tree is what grows: Windows caps the height of a window at about that of the
                // desktop, so on a short one a taller window is not taller at all.
                tree.Tree.Height = TallerTreeHeight;
                ShippedSessionTree.Settle();

                Assert.True(
                    tree.Viewer.ViewportHeight > viewport,
                    $"the viewport did not grow: {viewport}, then {tree.Viewer.ViewportHeight}");
                Assert.InRange(LayoutRecordingPanel.Measures, 1, ResizeMeasureLimit);
            });

    [Fact]
    public Task Search_GivesTheRowsShownTheirSecondLine_AndTakesItBack() =>
        ShippedSessionTree.RunAsync(
            ShippedSessionTree.TopFolderWithSubfolders(5),
            SmallTreeHeight,
            searching: false,
            compact: false,
            tree =>
            {
                double without = LatestRowHeight();

                tree.Searching = true;
                ShippedSessionTree.Settle();
                double with = LatestRowHeight();

                tree.Searching = false;
                ShippedSessionTree.Settle();

                Assert.True(with > without, $"a row is {without} high, and {with} during a search");
                Assert.Equal(without, LatestRowHeight());
            });

    /// <summary>The height every session row has now, which must be the same for all.</summary>
    private static double LatestRowHeight() =>
        Assert.Single(LayoutRecordingPanel.SessionRowHeights.Select(heights => heights[^1]).Distinct());
}
