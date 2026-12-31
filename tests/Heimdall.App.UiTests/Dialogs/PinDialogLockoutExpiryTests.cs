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
using System.Windows.Input;
using System.Windows.Threading;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;
using Heimdall.Core.Security;

namespace Heimdall.App.UiTests.Dialogs;

/// <summary>
/// The startup PIN window reopens by itself when the lockout expires: the box and the button are
/// disabled by it, so nothing the user can do would make the view-model read the clock again.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class PinDialogLockoutExpiryTests
{
    private static readonly TimeSpan UnlockTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(50);

    [StaFact]
    public void AnExpiredLockout_ReopensThePinBox_AndGivesItTheFocus()
    {
        WpfTestHost.Invoke(() =>
        {
            PinManager pinManager = new(maxAttempts: 1, lockoutDuration: TimeSpan.FromMinutes(5));
            pinManager.RegisterFailure();
            PinDialogViewModel viewModel = new(pinManager, WpfTestHost.Localizer, "hash", "salt");
            PinDialog dialog = new()
            {
                DataContext = viewModel,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10_000,
                Top = -10_000,
                ShowActivated = false,
            };

            try
            {
                dialog.Show();
                PasswordBox pinBox = (PasswordBox)dialog.FindName("PinBox");
                Assert.True(viewModel.IsLockedOut);
                Assert.False(pinBox.IsEnabled);

                // Expire the lockout without waiting five minutes for it.
                pinManager.RestoreLockoutState(failureCount: 1, lockoutUntilUtc: DateTime.UtcNow.AddMinutes(-1));

                PumpUntil(() => !viewModel.IsLockedOut && ReferenceEquals(FocusManager.GetFocusedElement(dialog), pinBox));

                Assert.False(viewModel.IsLockedOut, "The PIN window is still locked after the lockout expired.");
                Assert.True(pinBox.IsEnabled);
                Assert.Same(pinBox, FocusManager.GetFocusedElement(dialog));
            }
            finally
            {
                dialog.Close();
            }
        });
    }

    private static void PumpUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + UnlockTimeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            DispatcherFrame frame = new();
            DispatcherTimer timer = new() { Interval = PumpInterval };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }
}
