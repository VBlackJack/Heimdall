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
using Heimdall.App.ViewModels;

namespace Heimdall.App.UiTests.Infrastructure;

/// <summary>
/// The items host of the session tree in a layout test: it counts its measures, notes the height of
/// each session row, and stops measuring once a budget is spent.
/// </summary>
/// <remarks>
/// It stands in for the shipped panel, which is the same <see cref="VirtualizingStackPanel"/> with
/// one method added. The budget is what lets a layout that never settles fail a test: WPF gives such
/// a layout up after a number of passes but posts the rest, so waiting for it would hang the run.
/// The counters are shared because the tree makes one panel per open folder.
/// </remarks>
public class LayoutRecordingPanel : VirtualizingStackPanel
{
    /// <summary>Panel measures after which a layout is taken for one that never settles.</summary>
    public const int MeasureBudget = 5000;

    private static readonly Dictionary<ServerItemViewModel, List<double>> RowHeights = [];

    /// <summary>Panel measures since the last <see cref="Reset"/>.</summary>
    public static int Measures { get; private set; }

    /// <summary>
    /// Called once when the budget runs out. Returning early from the measure is not enough to end
    /// the layout, because the rows already dirty stay queued: the listener has to empty the tree.
    /// </summary>
    public static Action? BudgetSpent { get; set; }

    /// <summary>
    /// Whether the budget has run out since the last <see cref="ForgetSpentBudget"/>.
    /// <see cref="Reset"/> leaves it alone: a test that starts counting again must not erase that an
    /// earlier layout never came to rest and that the tree was emptied for it.
    /// </summary>
    public static bool BudgetWasSpent { get; private set; }

    /// <summary>The successive heights each session row was given, in order, without repeats.</summary>
    public static IReadOnlyCollection<IReadOnlyList<double>> SessionRowHeights => RowHeights.Values;

    /// <summary>Starts counting again.</summary>
    public static void Reset()
    {
        Measures = 0;
        RowHeights.Clear();
    }

    /// <summary>Clears <see cref="BudgetWasSpent"/>, for a new tree.</summary>
    public static void ForgetSpentBudget() => BudgetWasSpent = false;

    protected override Size MeasureOverride(Size constraint)
    {
        Measures++;
        if (Measures > MeasureBudget)
        {
            if (Measures == MeasureBudget + 1)
            {
                BudgetWasSpent = true;
                BudgetSpent?.Invoke();
            }

            return default;
        }

        Size size = base.MeasureOverride(constraint);
        foreach (FrameworkElement row in InternalChildren.OfType<FrameworkElement>())
        {
            if (row.DataContext is ServerItemViewModel session && row.IsMeasureValid)
            {
                NoteHeight(session, row.DesiredSize.Height);
            }
        }

        return size;
    }

    protected override Size ArrangeOverride(Size arrangeSize) =>
        Measures > MeasureBudget ? arrangeSize : base.ArrangeOverride(arrangeSize);

    private static void NoteHeight(ServerItemViewModel session, double height)
    {
        if (!RowHeights.TryGetValue(session, out List<double>? heights))
        {
            RowHeights[session] = heights = [];
        }

        if (heights.Count == 0 || heights[^1] != height)
        {
            heights.Add(height);
        }
    }
}
