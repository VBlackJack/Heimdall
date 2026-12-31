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

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;

namespace Heimdall.App.UiTests.Views;

/// <summary>
/// The local browser, laid out without a window: what a double-click that is not on a row does, and
/// what the path bar shows after a folder could not be opened.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class LocalFileBrowserViewInputTests
{
    /// <summary>
    /// With no window the pointer reads as the list's own origin, which is its column header: the
    /// place a sort, a column fit or a scroll is clicked, never a row.
    /// </summary>
    [StaFact]
    public void ADoubleClickOutsideTheRows_DoesNotOpenTheSelectedFile()
    {
        WithView((view, viewModel) =>
        {
            List<string> opened = [];
            view.EditInEditorRequested += opened.Add;
            ListView list = (ListView)view.FindName("FileListView");
            list.SelectedItem = Assert.Single(list.Items.Cast<LocalFileEntry>());

            list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = Control.MouseDoubleClickEvent,
                Source = list,
            });

            Assert.Empty(opened);
        });
    }

    [StaFact]
    public void ThePathBar_ShowsTheShownFolderAgain_AfterATypedOneCouldNotBeOpened()
    {
        WithView((view, viewModel) =>
        {
            TextBox bar = (TextBox)view.FindName("PathTextBox");
            string shown = viewModel.CurrentPath;
            string typed = Path.Combine(shown, "missing");
            bar.SetCurrentValue(TextBox.TextProperty, typed);

            Task navigation = viewModel.NavigateToPath(typed);
            PumpUntil(() => navigation.IsCompleted);

            Assert.Equal(shown, bar.Text);
        });
    }

    private static void WithView(Action<LocalFileBrowserView, LocalFileBrowserViewModel> assert)
    {
        WpfTestHost.ResetLocale();
        string folder = Path.Combine(Path.GetTempPath(), "heimdall-local-input-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "note.txt"), "x");

        try
        {
            WpfTestHost.Invoke(() =>
            {
                LocalFileBrowserView view = new(folder, WpfTestHost.Localizer);
                LocalFileBrowserViewModel viewModel = Assert.IsType<LocalFileBrowserViewModel>(view.DataContext);
                PumpUntil(() => viewModel.Files.Count > 0 && !viewModel.IsLoading);
                view.Measure(new Size(700, 500));
                view.Arrange(new Rect(0, 0, 700, 500));
                view.UpdateLayout();

                assert(view, viewModel);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The local browser did not settle in time.");
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
        }
    }
}
