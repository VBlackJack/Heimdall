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
using System.Windows.Controls.Primitives;
using System.Windows.Media;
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

    [StaTheory]
    [InlineData("")]
    [InlineData("15x")]
    public void Save_IsRefused_ForTheDelayBoxOfAPostConnectStep(string text)
    {
        ServerDialogViewModel viewModel = new()
        {
            IsEditMode = true,
            IsProtocolSelected = true,
            ConnectionType = "SSH",
            DisplayName = "host",
            RemoteServer = "host.example",
            SshUsername = "ops",
            SshPort = 2222,
        };
        viewModel.PostConnectSteps.Add(new PostConnectStepItemViewModel { Input = "uptime" });

        AssertSaveRefused(viewModel, FindStepDelayBox, text, "PostConnectDelayError");

        Assert.Equal("PostConnectDelayError", viewModel.FirstInvalidField);
    }

    [StaFact]
    public void ARefusedStepDelay_MarksItsRow_AndBringsItIntoView()
    {
        ServerDialogViewModel viewModel = SshProfile();
        for (int index = 0; index < 12; index++)
        {
            viewModel.PostConnectSteps.Add(new PostConnectStepItemViewModel { Input = "uptime" });
        }

        PostConnectStepItemViewModel faulty = viewModel.PostConnectSteps[^1];
        faulty.DelayMsText = "15x";

        WithShownDialog(viewModel, dialog =>
        {
            ClickSave(dialog);
            dialog.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            ListView steps = (ListView)dialog.FindName("DlgSrv_PostConnectStepsList");
            ListViewItem? row = steps.ItemContainerGenerator.ContainerFromItem(faulty) as ListViewItem;
            Assert.True(row is not null, "The faulty step is not scrolled into view.");
            Rect bounds = row.TransformToAncestor(steps).TransformBounds(new Rect(row.RenderSize));
            Assert.True(
                bounds.Bottom > 0 && bounds.Top < steps.ActualHeight,
                "The faulty step is outside the visible part of the list.");
            TextBox box = Assert.Single(Descendants<TextBox>(row), candidate => candidate.Text == "15x");
            Assert.True(Validation.GetHasError(box), "The faulty delay box carries no error mark.");

            box.Text = "200";

            Assert.False(Validation.GetHasError(box), "The corrected delay box still carries the mark.");
        });
    }

    [StaTheory]
    [InlineData("DlgSrv_EndpointPortBox", "2222", nameof(ServerDialogViewModel.EndpointPortError))]
    [InlineData("DlgSrv_LocalPortBox", "50000", nameof(ServerDialogViewModel.LocalPortError))]
    public void TheError_GoesAway_WhenTheStoredNumberIsTypedBack(string boxName, string stored, string errorProperty)
    {
        ServerDialogViewModel viewModel = TunnelledSshProfile();

        WithShownDialog(viewModel, dialog =>
        {
            TextBox box = (TextBox)dialog.FindName(boxName);
            box.Text = stored + "a";
            ClickSave(dialog);
            Assert.NotNull(viewModel.ValidationError);

            box.Text = stored;

            Assert.Null(typeof(ServerDialogViewModel).GetProperty(errorProperty)!.GetValue(viewModel));
            Assert.Null(viewModel.ValidationError);
        });
    }

    [StaFact]
    public void TheError_Stays_WhenTheNewNumberIsOutOfRange()
    {
        ServerDialogViewModel viewModel = TunnelledSshProfile();

        WithShownDialog(viewModel, dialog =>
        {
            TextBox box = (TextBox)dialog.FindName("DlgSrv_EndpointPortBox");
            box.Text = "2222a";
            ClickSave(dialog);

            box.Text = "99999";

            Assert.False(string.IsNullOrEmpty(viewModel.EndpointPortError));
        });
    }

    private static ServerDialogViewModel SshProfile() => new()
    {
        IsEditMode = true,
        IsProtocolSelected = true,
        ConnectionType = "SSH",
        DisplayName = "host",
        RemoteServer = "host.example",
        SshUsername = "ops",
        SshPort = 2222,
    };

    private static ServerDialogViewModel TunnelledSshProfile()
    {
        ServerDialogViewModel viewModel = SshProfile();
        viewModel.DirectConnection = false;
        viewModel.SelectedGatewayId = "gw-1";
        viewModel.UseAutomaticTunnelPort = false;
        viewModel.LocalPort = 50000;
        return viewModel;
    }

    private static void ClickSave(ServerDialog dialog)
        => ((Button)dialog.FindName("DlgSrv_SaveBtn")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void WithShownDialog(ServerDialogViewModel viewModel, Action<ServerDialog> act)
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

            Exception? failure = null;
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                try
                {
                    act(dialog);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                viewModel.IsDirty = false;
                dialog.Close();
            });

            dialog.ShowDialog();

            if (failure is not null)
            {
                ExceptionDispatchInfo.Throw(failure);
            }
        });
    }

    // The row only exists once its tab has been shown; Save is then pressed from another tab.
    private static TextBox FindStepDelayBox(ServerDialog dialog)
    {
        TabItem options = (TabItem)dialog.FindName("DlgSrv_TabOptions");
        TabControl tabs = (TabControl)options.Parent;
        object first = tabs.SelectedItem;
        tabs.SelectedItem = options;
        dialog.UpdateLayout();
        ListView steps = (ListView)dialog.FindName("DlgSrv_PostConnectStepsList");
        steps.BringIntoView();
        dialog.UpdateLayout();
        TextBox box = Assert.Single(
            Descendants<TextBox>(steps),
            candidate => candidate.Text == "150");
        tabs.SelectedItem = first;
        dialog.UpdateLayout();
        return box;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void AssertSaveRefused(
        ServerDialogViewModel viewModel,
        string boxName,
        string text,
        string errorProperty)
        => AssertSaveRefused(
            viewModel,
            dialog => (TextBox)dialog.FindName(boxName),
            text,
            errorProperty);

    private static void AssertSaveRefused(
        ServerDialogViewModel viewModel,
        Func<ServerDialog, TextBox> findBox,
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
                TextBox box = findBox(dialog);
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
