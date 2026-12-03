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

namespace Heimdall.App.Controls;

/// <summary>
/// Decides which header icons leave the strip for the overflow menu. Pure arithmetic: the panel
/// measures, this chooses.
/// </summary>
internal static class HeaderOverflowLayout
{
    /// <summary>
    /// The width the session header keeps for the title when the icons share what is left.
    /// </summary>
    internal const double MinTitleWidth = 60;

    /// <summary>
    /// Returns, per candidate, whether it must leave the strip.
    /// </summary>
    /// <param name="available">The width the strip is offered, less what the texts keep.</param>
    /// <param name="fixedWidth">The width of the items that never leave the strip.</param>
    /// <param name="moreWidth">The width of the "More" button, spent only when something overflows.</param>
    /// <param name="widths">The natural width of each candidate; zero for one that is not shown.</param>
    /// <param name="dropOrders">
    /// Per candidate, when it leaves: the lowest order leaves first. Orders are distinct; an unshown
    /// candidate is ignored.
    /// </param>
    internal static bool[] Collapse(
        double available,
        double fixedWidth,
        double moreWidth,
        IReadOnlyList<double> widths,
        IReadOnlyList<int> dropOrders)
    {
        ArgumentNullException.ThrowIfNull(widths);
        ArgumentNullException.ThrowIfNull(dropOrders);

        bool[] collapsed = new bool[widths.Count];
        if (double.IsPositiveInfinity(available))
        {
            return collapsed;
        }

        double total = 0;
        foreach (double width in widths)
        {
            total += width;
        }

        if (fixedWidth + total <= available)
        {
            return collapsed;
        }

        double budget = available - fixedWidth - moreWidth;
        foreach (int index in Enumerable.Range(0, widths.Count).OrderBy(i => dropOrders[i]))
        {
            if (total <= budget)
            {
                break;
            }

            if (widths[index] <= 0)
            {
                continue;
            }

            collapsed[index] = true;
            total -= widths[index];
        }

        return collapsed;
    }
}
