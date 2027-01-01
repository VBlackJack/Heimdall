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


using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Heimdall.App.Controls;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;

namespace Heimdall.App.UiTests.Dialogs;

/// <summary>
/// The lock panel of a dialog on a laid-out window: the password box takes the focus, the window
/// keeps its size, and the focus goes back where it was on unlock. Logical focus is read, on a
/// window that is never activated and stays off screen.
/// </summary>
[Collection(DesktopUiCollection.Name)]
[Trait("Category", "RequiresDesktop")]
public sealed class WorkspaceLockPanelFocusTests
{
    [StaFact]
    public void LockAndUnlock_MoveTheFocusToThePasswordAndBack_AtTheSameHeight()
    {
        WpfTestHost.ResetLocale();
        WpfTestHost.Invoke(() =>
        {
            GatewayDialogViewModel viewModel = new() { Localizer = WpfTestHost.Localizer };
            GatewayDialog dialog = new()
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10_000,
                Top = -10_000,
                ShowActivated = false,
                ShowInTaskbar = false,
                DataContext = viewModel
            };
            FakeLockSource source = new();
            dialog.LockPanel.Attach(dialog.GatewayForm, source);

            try
            {
                dialog.Show();
                Pump();
                TextBox host = (TextBox)dialog.FindName("TxtHost");
                FocusManager.SetFocusedElement(dialog, host);
                double height = dialog.ActualHeight;

                source.IsWorkspaceLocked = true;
                Pump();

                PasswordBox password = (PasswordBox)dialog.LockPanel.FindName("PasswordBox");
                Assert.Same(password, FocusManager.GetFocusedElement(dialog));
                Assert.Equal(height, dialog.ActualHeight);

                source.IsWorkspaceLocked = false;
                Pump();

                Assert.Same(host, FocusManager.GetFocusedElement(dialog));
                Assert.Equal(height, dialog.ActualHeight);
            }
            finally
            {
                viewModel.IsDirty = false;
                dialog.Close();
            }
        });
    }

    private static void Pump()
        => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private sealed class FakeLockSource : INotifyPropertyChanged
    {
        private bool _isWorkspaceLocked;

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool IsWorkspaceLocked
        {
            get => _isWorkspaceLocked;
            set
            {
                _isWorkspaceLocked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWorkspaceLocked)));
            }
        }

        public VaultUnlockDialogViewModel? LockOverlayViewModel { get; set; }
    }
}
