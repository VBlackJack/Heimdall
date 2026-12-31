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

using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.Views;

namespace Heimdall.App.UiTests.Views;

/// <summary>
/// A closed RDP or Citrix view leaves memory. Both host a <c>WindowsFormsHost</c>, which WPF keeps
/// reachable, with the whole view above it, until it is disposed; clearing its child is not enough.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class HostedWindowViewRetentionTests
{
    private const int ViewCount = 4;
    private const int CollectionPasses = 4;
    private const double OtherFontSize = 21;

    [Fact]
    public Task RdpView_Disposed_IsCollected() => AssertCollectedAsync(static () => new EmbeddedRdpView());

    [Fact]
    public Task CitrixView_Disposed_IsCollected() => AssertCollectedAsync(static () => new EmbeddedCitrixView());

    private static Task AssertCollectedAsync(Func<UserControl> create) =>
        WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            Window window = new()
            {
                Width = 900,
                Height = 600,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Left = -10000,
                Top = -10000
            };
            window.Show();
            try
            {
                List<WeakReference> views = [];
                for (int index = 0; index < ViewCount; index++)
                {
                    views.Add(ShowThenDispose(window, create));
                }

                for (int pass = 0; pass < CollectionPasses; pass++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    Drain();
                }

                Assert.Equal(0, views.Count(view => view.IsAlive));
            }
            finally
            {
                window.Close();
            }
        }).Task;

    /// <summary>
    /// Disposes the view while it is still on screen, as closing a session does, and lays it out
    /// again before it goes: a disposed host must take that without throwing.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ShowThenDispose(Window window, Func<UserControl> create)
    {
        UserControl view = create();
        window.Content = view;
        Drain();
        Assert.True(view.IsLoaded);

        ((IDisposable)view).Dispose();
        view.FontSize = OtherFontSize;
        view.InvalidateMeasure();
        window.UpdateLayout();
        window.Content = null;
        Drain();
        return new WeakReference(view);
    }

    private static void Drain() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
}
