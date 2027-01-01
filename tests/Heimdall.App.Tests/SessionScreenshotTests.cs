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
using System.Windows.Forms.Integration;
using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>
/// WPF renders nothing of a native child window (terminal, remote desktop, web console), so a
/// screenshot of one is taken from the screen.
/// </summary>
/// <remarks>The screen copy itself needs a desktop and is not exercised here.</remarks>
public sealed class SessionScreenshotTests
{
    [Fact]
    public void ANativeSurfaceAnywhereInTheSessionArea_IsFound()
    {
        RunOnStaThread(() =>
        {
            Grid area = new();
            Border pane = new();
            area.Children.Add(new TextBlock());
            area.Children.Add(pane);
            Assert.False(SessionScreenshot.HasNativeSurface(area));

            using WindowsFormsHost surface = new();
            pane.Child = surface;
            Assert.True(SessionScreenshot.HasNativeSurface(area));

            // A surface that is not shown leaves nothing to copy from the screen.
            pane.Visibility = Visibility.Collapsed;
            Assert.False(SessionScreenshot.HasNativeSurface(area));
        });
    }

    [Theory]
    [InlineData(10.4, 20.6, 110.4, 70.6, 10, 21, 100, 50)]
    [InlineData(-1920, 0, -1000, 500, -1920, 0, 920, 500)]
    [InlineData(5, 5, 5, 40, 5, 5, 0, 35)]
    public void TheScreenRectangle_IsInWholePixels(
        double left, double top, double right, double bottom,
        int x, int y, int width, int height)
        => Assert.Equal(
            new Int32Rect(x, y, width, height),
            SessionScreenshot.ToScreenRect(new Point(left, top), new Point(right, bottom)));

    [Fact]
    public void ARenderedElement_IsNotShiftedByItsPlaceInItsParent()
    {
        RunOnStaThread(() =>
        {
            Border area = new()
            {
                Background = System.Windows.Media.Brushes.Red,
                Margin = new Thickness(6),
                Width = 10,
                Height = 10,
            };
            Grid window = new();
            window.Children.Add(area);
            window.Measure(new Size(22, 22));
            window.Arrange(new Rect(0, 0, 22, 22));

            System.Windows.Media.Imaging.BitmapSource bitmap = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(
                SessionScreenshot.Render(area));
            byte[] first = new byte[4];
            bitmap.CopyPixels(new Int32Rect(0, 0, 1, 1), first, 4, 0);

            // Blue, green, red, alpha.
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, first);
        });
    }

    [Fact]
    public void TheShortcut_CopiesTheWholeSessionAreaFromTheScreen()
    {
        string body = SourceStatements.Method(
            System.IO.File.ReadAllText(System.IO.Path.Combine(RepositoryRoot(), "src", "Heimdall.App", "MainWindow.xaml.cs")),
            "private void CaptureActiveSessionScreenshot(MainViewModel vm)");

        SourceStatements.AssertStatementChain(
            body,
            "try",
            "if (SessionScreenshot.HasNativeSurface(SessionContentHost))",
            "bitmap = SessionScreenshot.CopyFromScreen(SessionContentHost);");
        SourceStatements.AssertStatementChain(
            body,
            "try",
            "else if (session.IsSplit)",
            "bitmap = SessionScreenshot.Render(SessionContentHost);");
    }

    private static string RepositoryRoot()
    {
        System.IO.DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, "Heimdall.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory.FullName;
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
