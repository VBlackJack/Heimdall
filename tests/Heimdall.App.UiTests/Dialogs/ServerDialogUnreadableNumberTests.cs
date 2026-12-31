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
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;

namespace Heimdall.App.UiTests.Dialogs;

/// <summary>
/// Save refuses a number box whose text it cannot read. The box keeps the previous number behind
/// such text, so the dialog used to close as saved and store that number.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class ServerDialogUnreadableNumberTests
{
    [StaTheory]
    [InlineData("DlgSrv_EndpointPortBox", "22a", nameof(ServerDialogViewModel.EndpointPortError))]
    [InlineData("DlgSrv_EndpointPortBox", "", nameof(ServerDialogViewModel.EndpointPortError))]
    [InlineData("DlgSrv_LocalPortBox", "5a", nameof(ServerDialogViewModel.LocalPortError))]
    [InlineData("DlgSrv_SocksPortBox", "10a", "SocksProxyPortError")]
    [InlineData("DlgSrv_RemoteBindPortBox", "80a", "RemoteBindPortError")]
    [InlineData("DlgSrv_RemoteLocalPortBox", "80a", "RemoteLocalPortError")]
    public void Save_IsRefused_AndTheFieldIsNamed(string boxName, string text, string errorProperty)
        => AssertSaveRefused(
            new ServerDialogViewModel
            {
                IsEditMode = true,
                IsProtocolSelected = true,
                ConnectionType = "SSH",
                DisplayName = "host",
                RemoteServer = "host.example",
                SshUsername = "ops",
                SshPort = 2222,
                DirectConnection = false,
                SelectedGatewayId = "gw-1",
                UseAutomaticTunnelPort = false,
                LocalPort = 50000,
            },
            boxName,
            text,
            errorProperty);

    [StaTheory]
    [InlineData("DlgSrv_RdpFixedWidthBox", "19x", nameof(ServerDialogViewModel.RdpFixedWidthError))]
    [InlineData("DlgSrv_RdpFixedHeightBox", "", nameof(ServerDialogViewModel.RdpFixedHeightError))]
    public void Save_IsRefused_ForAFixedResolutionBox(string boxName, string text, string errorProperty)
        => AssertSaveRefused(
            new ServerDialogViewModel
            {
                IsEditMode = true,
                IsProtocolSelected = true,
                ConnectionType = "RDP",
                DisplayName = "host",
                RemoteServer = "host.example",
                RdpResolutionMode = Heimdall.Core.Configuration.RdpResolutionMode.Fixed,
            },
            boxName,
            text,
            errorProperty);

    private static void AssertSaveRefused(
        ServerDialogViewModel viewModel,
        string boxName,
        string text,
        string errorProperty)
    {
        WpfTestHost.Invoke(() =>
        {
            WpfTestHost.ResetLocale();
            ServerDialog dialog = new(WpfTestHost.Localizer)
            {
                DataContext = viewModel,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10_000,
                Top = -10_000,
                ShowActivated = false,
            };

            bool openAfterSave = false;
            string? error = null;
            string? summary = null;
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                TextBox box = (TextBox)dialog.FindName(boxName);
                box.Text = text;
                Button save = (Button)dialog.FindName("DlgSrv_SaveBtn");
                save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                openAfterSave = dialog.IsVisible;
                error = typeof(ServerDialogViewModel).GetProperty(errorProperty)?.GetValue(viewModel) as string;
                summary = viewModel.ValidationError;
                if (openAfterSave)
                {
                    viewModel.IsDirty = false;
                    dialog.Close();
                }
            });

            dialog.ShowDialog();

            Assert.True(openAfterSave, "The dialog closed as saved although the box could not be read.");
            Assert.False(string.IsNullOrEmpty(error), $"{errorProperty} does not name the problem.");
            Assert.Equal(error, summary);
        });
    }
}
