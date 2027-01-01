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
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Heimdall.App.Services;

/// <summary>
/// Screenshot of a session area that holds native child windows, which
/// <see cref="RenderTargetBitmap"/> does not draw: the pixels are copied from the screen, with
/// whatever lies over the area.
/// </summary>
internal static class SessionScreenshot
{
    private const double DefaultDpi = 96;

    /// <summary>Whether a shown element under <paramref name="root"/> is a native child window.</summary>
    public static bool HasNativeSurface(DependencyObject root)
    {
        if (root is UIElement { Visibility: not Visibility.Visible })
        {
            return false;
        }

        if (root is HwndHost)
        {
            return true;
        }

        // The logical tree too: content not yet templated has no visual child.
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject logical && HasNativeSurface(logical))
            {
                return true;
            }
        }

        int count = root is Visual ? VisualTreeHelper.GetChildrenCount(root) : 0;
        for (int i = 0; i < count; i++)
        {
            if (HasNativeSurface(VisualTreeHelper.GetChild(root, i)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Renders the WPF tree of <paramref name="element"/>, or <see langword="null"/> when it has
    /// no size.
    /// </summary>
    public static BitmapSource? Render(FrameworkElement element)
    {
        Size size = element.RenderSize;
        DpiScale dpi = VisualTreeHelper.GetDpi(element);
        int width = (int)(size.Width * dpi.DpiScaleX);
        int height = (int)(size.Height * dpi.DpiScaleY);
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        // Through a brush: rendered directly, an element keeps its offset inside its parent.
        DrawingVisual drawing = new();
        using (DrawingContext context = drawing.RenderOpen())
        {
            VisualBrush brush = new(element)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                // The brush reads the visual in its parent's coordinates.
                Viewbox = new Rect((Point)VisualTreeHelper.GetOffset(element), size),
            };
            context.DrawRectangle(brush, null, new Rect(size));
        }

        RenderTargetBitmap bitmap = new(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        return bitmap;
    }

    /// <summary>The screen rectangle between two corners given in physical pixels.</summary>
    public static Int32Rect ToScreenRect(Point topLeft, Point bottomRight)
    {
        int left = (int)Math.Round(topLeft.X);
        int top = (int)Math.Round(topLeft.Y);
        return new Int32Rect(
            left,
            top,
            Math.Max(0, (int)Math.Round(bottomRight.X) - left),
            Math.Max(0, (int)Math.Round(bottomRight.Y) - top));
    }

    /// <summary>
    /// Copies what the screen shows where <paramref name="element"/> is, or
    /// <see langword="null"/> when it is not shown or has no size.
    /// </summary>
    public static BitmapSource? CopyFromScreen(FrameworkElement element)
    {
        if (!element.IsVisible || Window.GetWindow(element)?.WindowState == WindowState.Minimized)
        {
            return null;
        }

        Int32Rect area = ToScreenRect(
            element.PointToScreen(new Point(0, 0)),
            element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)));
        if (!area.HasArea)
        {
            return null;
        }

        using Drawing.Bitmap copy = new(area.Width, area.Height, Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (Drawing.Graphics graphics = Drawing.Graphics.FromImage(copy))
        {
            graphics.CopyFromScreen(area.X, area.Y, 0, 0, copy.Size);
        }

        Drawing.Imaging.BitmapData data = copy.LockBits(
            new Drawing.Rectangle(Drawing.Point.Empty, copy.Size),
            Drawing.Imaging.ImageLockMode.ReadOnly,
            Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            return BitmapSource.Create(
                area.Width,
                area.Height,
                DefaultDpi,
                DefaultDpi,
                PixelFormats.Bgr32,
                null,
                data.Scan0,
                data.Stride * area.Height,
                data.Stride);
        }
        finally
        {
            copy.UnlockBits(data);
        }
    }
}
