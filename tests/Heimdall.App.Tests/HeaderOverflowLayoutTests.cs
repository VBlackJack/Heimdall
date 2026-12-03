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

using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using Heimdall.App.Controls;

namespace Heimdall.App.Tests;

/// <summary>
/// Which header icons leave the strip for the More menu: the arithmetic, then the panel that
/// measures real elements and applies it.
/// </summary>
[Collection(HeaderOverflowCollection.Name)]
public sealed class HeaderOverflowLayoutTests
{
    private const double IconWidth = 40;
    private const double MoreWidth = 40;
    private const double Height = 24;

    private static readonly double[] FourIcons = [IconWidth, IconWidth, IconWidth, IconWidth];
    private static readonly int[] FourOrders = [4, 3, 2, 1];

    // Kills: an overflow decided when everything fits.
    [Fact]
    public void WhenEveryIconFits_NoneLeaves()
    {
        bool[] collapsed = HeaderOverflowLayout.Collapse(160, 0, MoreWidth, FourIcons, FourOrders);

        Assert.All(collapsed, Assert.False);
    }

    // The More button takes a slot of its own, so one icon too many costs a second one.
    // Kills: the More button's width left out of the budget; dropping in strip order, not priority.
    [Fact]
    public void WhenOneIconDoesNotFit_TheMoreButtonCostsASecond_AndTheLowestPriorityLeavesFirst()
    {
        bool[] collapsed = HeaderOverflowLayout.Collapse(159, 0, MoreWidth, FourIcons, FourOrders);

        Assert.Equal([false, false, true, true], collapsed);
    }

    // Kills: an overflow that stops short of the budget.
    [Fact]
    public void WhenNothingFits_EveryIconLeaves()
    {
        bool[] collapsed = HeaderOverflowLayout.Collapse(30, 0, MoreWidth, FourIcons, FourOrders);

        Assert.All(collapsed, Assert.True);
    }

    // Kills: the fixed items (badges) not counted against the budget.
    [Fact]
    public void TheFixedWidthIsSpentBeforeTheIcons()
    {
        bool[] collapsed = HeaderOverflowLayout.Collapse(160, 50, MoreWidth, FourIcons, FourOrders);

        Assert.Equal([false, true, true, true], collapsed);
    }

    // Kills: an icon that is not shown being collapsed (and listed in the menu).
    [Fact]
    public void AnIconThatIsNotShownIsNeverACandidate()
    {
        bool[] collapsed = HeaderOverflowLayout.Collapse(100, 0, MoreWidth, [0, IconWidth, IconWidth, IconWidth], [1, 2, 3, 4]);

        Assert.False(collapsed[0]);
        Assert.Equal(2, collapsed.Count(c => c));
    }

    // Kills: a drop order read as strip position.
    [Fact]
    public void TheDropOrderDecides_NotThePositionInTheStrip()
    {
        bool[] collapsed = HeaderOverflowLayout.Collapse(120, 0, MoreWidth, FourIcons, [1, 4, 3, 2]);

        Assert.Equal([true, false, false, true], collapsed);
    }

    [Fact]
    public void AnUnboundedStripKeepsEverything()
    {
        bool[] collapsed = HeaderOverflowLayout.Collapse(double.PositiveInfinity, 0, MoreWidth, FourIcons, FourOrders);

        Assert.All(collapsed, Assert.False);
    }

    // Kills: the panel showing the More slot when nothing leaves, or never showing it.
    [Fact]
    public void ThePanel_ShowsMoreOnlyWhileAnIconOverflows()
    {
        RunOnStaThread(() =>
        {
            Fixture roomy = Fixture.Build();
            roomy.Panel.Measure(new Size(400, Height));
            Assert.All(roomy.Slots, slot => Assert.Equal(Visibility.Visible, slot.Visibility));
            Assert.Equal(Visibility.Collapsed, roomy.MoreSlot.Visibility);
            Assert.Empty(roomy.Panel.OverflowedIcons);

            Fixture tight = Fixture.Build();
            tight.Panel.Measure(new Size(159, Height));
            Assert.Equal(Visibility.Visible, tight.MoreSlot.Visibility);
            Assert.Equal([tight.Icons[2], tight.Icons[3]], tight.Panel.OverflowedIcons.Cast<Button>().ToArray());
        });
    }

    // Kills: the panel collapsing the icon, not its slot (the icon keeps its own state), or the
    // wrong end of the strip leaving.
    [Fact]
    public void ThePanel_CollapsesTheSlotsOfTheLowestPriorityIcons_AndLeavesTheIconsOwnStateAlone()
    {
        RunOnStaThread(() =>
        {
            Fixture tight = Fixture.Build();
            tight.Panel.Measure(new Size(159, Height));

            Assert.Equal(
                [Visibility.Visible, Visibility.Visible, Visibility.Collapsed, Visibility.Collapsed],
                tight.Slots.Select(s => s.Visibility).ToArray());
            Assert.All(tight.Icons, icon => Assert.Equal(Visibility.Visible, icon.Visibility));
        });
    }

    // Kills: the reservation for the status and the title ignored.
    [Fact]
    public void ThePanel_LeavesTheReservedWidthToTheTexts()
    {
        RunOnStaThread(() =>
        {
            Fixture fixture = Fixture.Build();
            fixture.Panel.ReservedWidth = 100;
            fixture.Panel.Measure(new Size(240, Height));

            Assert.NotEmpty(fixture.Panel.OverflowedIcons);
            Assert.True(fixture.Panel.DesiredSize.Width <= 240 - 100 + 0.5, $"Desired {fixture.Panel.DesiredSize.Width}");
        });
    }

    // Kills: a badge (a child with no drop order) being shed, and an unshown icon being listed.
    [Fact]
    public void ThePanel_NeverShedsABadge_AndNeverListsAnIconThatIsNotShown()
    {
        RunOnStaThread(() =>
        {
            Fixture fixture = Fixture.Build(withBadge: true);
            fixture.Icons[0].Visibility = Visibility.Collapsed;

            // Three icons shown (120) and a 20 px badge: 140 does not fit in 139.
            fixture.Panel.Measure(new Size(139, Height));

            Assert.Equal(Visibility.Visible, fixture.Badge!.Visibility);
            Assert.DoesNotContain(fixture.Icons[0], fixture.Panel.OverflowedIcons);
            Assert.Equal(2, fixture.Panel.OverflowedIcons.Count);
        });
    }

    // Kills: the badges and More arranged past the room the dock gave (drawn over Disconnect).
    [Fact]
    public void ThePanel_NeverArrangesAChildPastItsFinalSize_AndClips()
    {
        RunOnStaThread(() =>
        {
            SessionHeaderIconPanel panel = new();
            for (int i = 0; i < 3; i++)
            {
                panel.Children.Add(new Border { Width = 20, Height = Height });
            }

            panel.Measure(new Size(50, Height));
            panel.Arrange(new Rect(0, 0, 50, Height));

            Assert.True(panel.ClipToBounds);
            foreach (UIElement child in panel.Children)
            {
                Assert.True(System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot((FrameworkElement)child).Right <= 50.5);
            }
        });
    }

    // Kills: an icon turning visible while its slot is collapsed never reaching the panel.
    [Fact]
    public void ThePanel_IsInvalidated_WhenAnIconInACollapsedSlotBecomesVisible()
    {
        RunOnStaThread(() =>
        {
            Fixture fixture = Fixture.Build();
            fixture.Icons[0].Visibility = Visibility.Collapsed;
            fixture.Panel.Measure(new Size(400, Height));
            Assert.Equal(Visibility.Collapsed, fixture.Slots[0].Visibility);
            Assert.True(fixture.Panel.IsMeasureValid);

            fixture.Icons[0].Visibility = Visibility.Visible;

            Assert.False(fixture.Panel.IsMeasureValid);
        });
    }

    // Kills: a listener on the icons held outside the tree, which keeps every closed header alive.
    [Fact]
    public void ThePanel_IsCollectedOnceNothingReferencesIt()
    {
        WeakReference? weak = null;
        RunOnStaThread(() =>
        {
            weak = MeasureAndDrop();
            for (int i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.False(weak.IsAlive, "The measured panel is still reachable.");
        });
        Assert.NotNull(weak);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference MeasureAndDrop()
    {
        Fixture fixture = Fixture.Build(withBadge: true);
        fixture.Panel.Measure(new Size(100, Height));
        return new WeakReference(fixture.Panel);
    }

    // Kills: an item that runs a click of an icon that was disabled or hidden since the menu opened.
    [Fact]
    public void TheMoreMenu_RunsAnIcon_OnlyWhileItIsEnabledAndShown()
    {
        RunOnStaThread(() =>
        {
            Button icon = new() { Width = IconWidth, Height = Height };
            Assert.True(HeaderOverflowMenu.CanRun(icon));

            icon.IsEnabled = false;
            Assert.False(HeaderOverflowMenu.CanRun(icon));

            icon.IsEnabled = true;
            icon.Visibility = Visibility.Collapsed;
            Assert.False(HeaderOverflowMenu.CanRun(icon));
        });
    }

    private sealed class Fixture
    {
        internal SessionHeaderIconPanel Panel { get; private init; } = null!;

        internal Border[] Slots { get; private init; } = [];

        internal Button[] Icons { get; private init; } = [];

        internal Border MoreSlot { get; private init; } = null!;

        internal FrameworkElement? Badge { get; private init; }

        // Four icons in strip order whose drop orders are 4, 3, 2, 1: the last one leaves first.
        internal static Fixture Build(bool withBadge = false)
        {
            SessionHeaderIconPanel panel = new();
            FrameworkElement? badge = null;
            if (withBadge)
            {
                badge = new Border { Width = 20, Height = Height };
                panel.Children.Add(badge);
            }

            List<Border> slots = [];
            List<Button> icons = [];
            for (int i = 0; i < 4; i++)
            {
                Button icon = new() { Width = IconWidth, Height = Height };
                Border slot = new() { Child = icon };
                SessionHeaderIconPanel.SetDropOrder(slot, 4 - i);
                panel.Children.Add(slot);
                slots.Add(slot);
                icons.Add(icon);
            }

            Border more = new() { Child = new Button { Width = MoreWidth, Height = Height } };
            SessionHeaderIconPanel.SetIsOverflowButton(more, true);
            panel.Children.Add(more);

            return new Fixture
            {
                Panel = panel,
                Slots = [.. slots],
                Icons = [.. icons],
                MoreSlot = more,
                Badge = badge,
            };
        }
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception is not null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeaderOverflowCollection
{
    public const string Name = "HeaderOverflow";
}
