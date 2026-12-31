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
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;
using Heimdall.Core.Security.Vault;

namespace Heimdall.App.UiTests.Dialogs;

/// <summary>
/// While the master password is being enabled, changed or removed the dialog stays open: closing
/// it did not stop the work, and the user believed nothing had changed.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class VaultBusyDialogCloseTests
{
    private const string Password = "Master1!Vault";

    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(10);

    [StaFact]
    public void EnableDialog_StaysOpenWhileTheWorkRuns()
    {
        TaskCompletionSource<VaultEnableResult> work = new();
        AssertStaysOpenUntilTheWorkEnds(
            () =>
            {
                VaultEnableDialogViewModel viewModel = new(_ => work.Task, WpfTestHost.Localizer);
                viewModel.Evaluate(Password, Password);
                return (new VaultEnableDialog { DataContext = viewModel },
                    () => viewModel.EnableCommand.Execute(Password.ToCharArray()));
            },
            () => work.SetResult(new VaultEnableResult([])));
    }

    [StaFact]
    public void ChangeDialog_StaysOpenWhileTheWorkRuns()
    {
        TaskCompletionSource work = new();
        AssertStaysOpenUntilTheWorkEnds(
            () =>
            {
                VaultChangePasswordDialogViewModel viewModel = new((_, _) => work.Task, WpfTestHost.Localizer);
                viewModel.Evaluate(Password, Password);
                return (new VaultChangePasswordDialog { DataContext = viewModel },
                    () => viewModel.ChangeCommand.Execute(
                        new VaultChangePasswordInput(Password.ToCharArray(), Password.ToCharArray())));
            },
            () => work.SetResult());
    }

    [StaFact]
    public void DisableDialog_StaysOpenWhileTheWorkRuns()
    {
        TaskCompletionSource work = new();
        AssertStaysOpenUntilTheWorkEnds(
            () =>
            {
                VaultDisableDialogViewModel viewModel = new(_ => work.Task, WpfTestHost.Localizer);
                return (new VaultDisableDialog { DataContext = viewModel },
                    () => viewModel.DisableCommand.Execute(Password.ToCharArray()));
            },
            () => work.SetResult());
    }

    [StaFact]
    public void DisableDialog_OffersNoCloseWhileARetryRuns()
    {
        TaskCompletionSource retry = new();
        WpfTestHost.Invoke(() =>
        {
            VaultDisableDialogViewModel viewModel = new(
                (_, _) => Task.FromException(new VaultDisableIncompleteException(new IOException())),
                () => retry.Task,
                WpfTestHost.Localizer);
            VaultDisableDialog dialog = new()
            {
                DataContext = viewModel,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10_000,
                Top = -10_000,
                ShowActivated = false,
            };

            bool closeLaterEnabled = true;
            bool openAfterClick = false;
            bool openAfterFailedRetry = false;
            Exception? failure = null;
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                Button closeLater = (Button)dialog.FindName("CloseRestoreLaterBtn");
                try
                {
                    await viewModel.DisableCommand.ExecuteAsync(Password.ToCharArray()).WaitAsync(CloseTimeout);
                    Task running = viewModel.RetryRestoreCommand.ExecuteAsync(null);
                    dialog.UpdateLayout();

                    closeLaterEnabled = closeLater.IsEnabled;
                    closeLater.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    openAfterClick = dialog.IsVisible;

                    retry.SetException(new VaultDisableIncompleteException(new IOException()));
                    await running.WaitAsync(CloseTimeout);
                    dialog.Close();
                    openAfterFailedRetry = dialog.IsVisible;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                // The way out while a retry is pending.
                closeLater.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            });

            dialog.ShowDialog();

            Assert.Null(failure);
            Assert.True(openAfterClick, "The dialog closed while the retry was running.");
            Assert.False(closeLaterEnabled, "Close and restore later is offered while the retry runs.");
            Assert.True(openAfterFailedRetry, "The close box passed the retry guard after a failed retry.");
        });
    }

    private static void AssertStaysOpenUntilTheWorkEnds(
        Func<(Window Dialog, Action Submit)> create,
        Action finishWork)
    {
        WpfTestHost.Invoke(() =>
        {
            (Window dialog, Action submit) = create();
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = -10_000;
            dialog.Top = -10_000;
            dialog.ShowActivated = false;

            bool openAfterCancel = false;
            bool openAfterClose = false;
            bool cancelEnabled = true;
            bool timedOut = false;
            DispatcherTimer watchdog = new() { Interval = CloseTimeout };
            watchdog.Tick += (_, _) =>
            {
                watchdog.Stop();
                timedOut = true;
                dialog.Close();
            };

            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                submit();
                dialog.UpdateLayout();

                Button cancel = (Button)dialog.FindName("CancelBtn");
                cancelEnabled = cancel.IsEnabled;
                cancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                openAfterCancel = dialog.IsVisible;
                if (openAfterCancel)
                {
                    dialog.Close();
                    openAfterClose = dialog.IsVisible;
                }

                watchdog.Start();
                finishWork();
            });

            bool? result = dialog.ShowDialog();
            watchdog.Stop();

            Assert.True(openAfterCancel, "Cancel closed the dialog while the work was running.");
            Assert.True(openAfterClose, "The dialog closed while the work was running.");
            Assert.False(cancelEnabled, "Cancel is offered while the work is running.");
            Assert.False(timedOut, "The dialog did not close once the work had ended.");
            Assert.True(result);
        });
    }
}
