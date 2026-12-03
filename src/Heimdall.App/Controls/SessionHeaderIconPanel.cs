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
using System.Windows.Data;
using System.Windows.Media;
using Binding = System.Windows.Data.Binding;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace Heimdall.App.Controls;

/// <summary>
/// The icon cluster of a session header: icons that do not fit leave the strip, lowest priority
/// first, and a "More" slot takes their place.
/// </summary>
/// <remarks>
/// <para>Every child is one of three kinds. A slot with a <see cref="DropOrderProperty"/> above
/// zero wraps one icon (a <see cref="Decorator"/>): when the icon is shown and does not fit, the
/// slot is collapsed, which also takes the icon out of the Tab order and the automation tree. A slot
/// flagged <see cref="IsOverflowButtonProperty"/> wraps the "More" button and is shown only while
/// something overflows. Any other child (the badges) always stays: a warning with no menu
/// equivalent must not vanish.</para>
/// <para>The wrapped icon keeps its own visibility, which the view still sets as before; the
/// panel only decides whether the slot around it is shown.</para>
/// </remarks>
public sealed class SessionHeaderIconPanel : Panel
{
    /// <summary>Per slot: when it leaves the strip; the lowest leaves first, zero never leaves.</summary>
    public static readonly DependencyProperty DropOrderProperty = DependencyProperty.RegisterAttached(
        "DropOrder",
        typeof(int),
        typeof(SessionHeaderIconPanel),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    /// <summary>Marks the slot that holds the "More" button.</summary>
    public static readonly DependencyProperty IsOverflowButtonProperty = DependencyProperty.RegisterAttached(
        "IsOverflowButton",
        typeof(bool),
        typeof(SessionHeaderIconPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    /// <summary>The width kept for what sits beside the panel (status and a minimum title).</summary>
    public static readonly DependencyProperty ReservedWidthProperty = DependencyProperty.Register(
        nameof(ReservedWidth),
        typeof(double),
        typeof(SessionHeaderIconPanel),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    // The visibility of the icon inside a slot, mirrored onto the slot by a binding so that a
    // change reaches the panel even while the slot is collapsed (an icon's IsVisible does not
    // change then). The binding belongs to the slot: nothing outside the tree holds the panel.
    private static readonly DependencyProperty MirroredIconVisibilityProperty = DependencyProperty.RegisterAttached(
        "MirroredIconVisibility",
        typeof(Visibility),
        typeof(SessionHeaderIconPanel),
        new PropertyMetadata(Visibility.Visible, OnMirroredIconVisibilityChanged));

    private readonly HashSet<UIElement> _watched = [];
    private List<UIElement> _overflowed = [];

    /// <summary>Creates the panel; what does not fit is clipped, never drawn over its neighbours.</summary>
    public SessionHeaderIconPanel()
    {
        ClipToBounds = true;
    }

    /// <inheritdoc cref="ReservedWidthProperty"/>
    public double ReservedWidth
    {
        get => (double)GetValue(ReservedWidthProperty);
        set => SetValue(ReservedWidthProperty, value);
    }

    /// <summary>The icons the last layout took out of the strip, in strip order.</summary>
    public IReadOnlyList<UIElement> OverflowedIcons => _overflowed;

    /// <summary>Gets the drop order of a slot.</summary>
    public static int GetDropOrder(DependencyObject element) =>
        (int)(element ?? throw new ArgumentNullException(nameof(element))).GetValue(DropOrderProperty);

    /// <summary>Sets the drop order of a slot.</summary>
    public static void SetDropOrder(DependencyObject element, int value) =>
        (element ?? throw new ArgumentNullException(nameof(element))).SetValue(DropOrderProperty, value);

    /// <summary>Gets whether a slot holds the "More" button.</summary>
    public static bool GetIsOverflowButton(DependencyObject element) =>
        (bool)(element ?? throw new ArgumentNullException(nameof(element))).GetValue(IsOverflowButtonProperty);

    /// <summary>Sets whether a slot holds the "More" button.</summary>
    public static void SetIsOverflowButton(DependencyObject element, bool value) =>
        (element ?? throw new ArgumentNullException(nameof(element))).SetValue(IsOverflowButtonProperty, value);

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        Size unbounded = new(double.PositiveInfinity, availableSize.Height);
        double fixedWidth = 0;
        double moreWidth = 0;
        UIElement? moreSlot = null;
        List<UIElement> slots = [];
        List<double> widths = [];
        List<int> orders = [];

        foreach (UIElement child in InternalChildren)
        {
            if (GetIsOverflowButton(child))
            {
                moreSlot = child;
                UIElement button = Content(child);
                button.Measure(unbounded);
                moreWidth = button.DesiredSize.Width;
            }
            else if (GetDropOrder(child) > 0)
            {
                UIElement icon = Content(child);
                Watch(child, icon);
                icon.Measure(unbounded);
                slots.Add(child);
                widths.Add(icon.Visibility == Visibility.Visible ? icon.DesiredSize.Width : 0);
                orders.Add(GetDropOrder(child));
            }
            else
            {
                child.Measure(unbounded);
                fixedWidth += child.Visibility == Visibility.Collapsed ? 0 : child.DesiredSize.Width;
            }
        }

        double available = double.IsPositiveInfinity(availableSize.Width)
            ? double.PositiveInfinity
            : availableSize.Width - ReservedWidth;
        bool[] collapsed = HeaderOverflowLayout.Collapse(available, fixedWidth, moreWidth, widths, orders);

        List<UIElement> overflowed = [];
        for (int i = 0; i < slots.Count; i++)
        {
            bool shown = widths[i] > 0 && !collapsed[i];
            SetVisibility(slots[i], shown ? Visibility.Visible : Visibility.Collapsed);
            if (widths[i] > 0 && collapsed[i])
            {
                overflowed.Add(Content(slots[i]));
            }
        }

        if (moreSlot is not null)
        {
            SetVisibility(moreSlot, overflowed.Count > 0 ? Visibility.Visible : Visibility.Collapsed);
        }

        _overflowed = overflowed;

        double width = 0;
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(unbounded);
            if (child.Visibility != Visibility.Collapsed)
            {
                width += child.DesiredSize.Width;
                height = Math.Max(height, child.DesiredSize.Height);
            }
        }

        return new Size(
            double.IsPositiveInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width),
            height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        double left = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            // Never past the room the dock gave: the badges and More alone can exceed it, and
            // what lies beyond would be drawn over Reconnect and Disconnect and take their clicks.
            double width = Math.Max(0, Math.Min(child.DesiredSize.Width, finalSize.Width - left));
            child.Arrange(new Rect(left, 0, width, finalSize.Height));
            left += width;
        }

        return finalSize;
    }

    private static UIElement Content(UIElement slot) =>
        slot is Decorator { Child: { } inner } ? inner : slot;

    private static void SetVisibility(UIElement slot, Visibility visibility)
    {
        if (slot.Visibility != visibility)
        {
            slot.Visibility = visibility;
        }
    }

    private void Watch(UIElement slot, UIElement icon)
    {
        if (_watched.Add(slot))
        {
            BindingOperations.SetBinding(
                slot,
                MirroredIconVisibilityProperty,
                new Binding(nameof(Visibility)) { Source = icon, Mode = BindingMode.OneWay });
        }
    }

    private static void OnMirroredIconVisibilityChanged(DependencyObject slot, DependencyPropertyChangedEventArgs e)
    {
        (VisualTreeHelper.GetParent(slot) as SessionHeaderIconPanel)?.InvalidateMeasure();
    }
}
