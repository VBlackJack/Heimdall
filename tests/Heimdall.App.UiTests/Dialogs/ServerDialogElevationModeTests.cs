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
using System.Windows.Threading;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;
using Heimdall.Core.Models;

namespace Heimdall.App.UiTests.Dialogs;

/// <summary>
/// The Elevation mode list of a Local Shell profile offers its four modes and shows the stored
/// one. It was filled from the constructor, before the dialog had a view-model, so it stayed empty.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class ServerDialogElevationModeTests
{
    [StaFact]
    public void TheList_OffersEveryMode_ShowsTheStoredOne_AndWritesTheChoiceBack()
    {
        WpfTestHost.Invoke(() =>
        {
            WpfTestHost.ResetLocale();
            ServerDialogViewModel viewModel = new()
            {
                IsEditMode = true,
                IsProtocolSelected = true,
                ConnectionType = "Local",
                ElevationMode = ElevationMode.Gsudo,
            };
            viewModel.IsDirty = false;

            // The construction path of the product: the view-model arrives after the constructor.
            ServerDialog dialog = new(WpfTestHost.Localizer) { DataContext = viewModel };
            try
            {
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                ComboBox list = (ComboBox)dialog.FindName("DlgSrv_ElevationModeCmb");

                Assert.Equal(4, list.Items.Count);
                Assert.Equal(
                    Enum.GetValues<ElevationMode>(),
                    list.Items.Cast<ComboBoxItem>().Select(item => (ElevationMode)item.Tag));
                Assert.All(
                    list.Items.Cast<ComboBoxItem>(),
                    item => Assert.False(string.IsNullOrWhiteSpace(item.Content as string)));
                Assert.Equal(ElevationMode.Gsudo, (list.SelectedItem as ComboBoxItem)?.Tag);
                Assert.False(viewModel.IsDirty);

                list.SelectedIndex = (int)ElevationMode.Runas;

                Assert.Equal(ElevationMode.Runas, viewModel.ElevationMode);
            }
            finally
            {
                viewModel.IsDirty = false;
                dialog.Close();
            }
        });
    }
}
