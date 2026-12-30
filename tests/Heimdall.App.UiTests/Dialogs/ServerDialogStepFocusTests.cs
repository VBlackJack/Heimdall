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
using System.Windows.Input;
using System.Windows.Threading;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;
using Heimdall.Core.Configuration;

namespace Heimdall.App.UiTests.Dialogs;

/// <summary>
/// The focus follows the step the Add Session dialog shows. After a protocol card was picked no
/// field had it, and what the user typed was lost. Logical focus is read, on a window that is never
/// activated and stays off screen.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class ServerDialogStepFocusTests
{
    private static readonly TimeSpan FocusTimeout = TimeSpan.FromSeconds(10);

    [StaFact]
    public void ChoosingAProtocol_FocusesTheDisplayName()
        => RunOnDialog(new ServerDialogViewModel(), (dialog, viewModel) =>
        {
            AssertFocus(dialog, dialog.ProtocolCard_Rdp);

            viewModel.SelectProtocolCommand.Execute("SSH");

            AssertFocus(dialog, dialog.DlgSrv_DisplayNameBox);
        });

    [StaFact]
    public void GoingBackToTheProtocols_FocusesTheFirstCard()
        => RunOnDialog(new ServerDialogViewModel(), (dialog, viewModel) =>
        {
            AssertFocus(dialog, dialog.ProtocolCard_Rdp);
            viewModel.SelectProtocolCommand.Execute("SSH");
            AssertFocus(dialog, dialog.DlgSrv_DisplayNameBox);

            viewModel.BackToProtocolSelectorCommand.Execute(null);

            AssertFocus(dialog, dialog.ProtocolCard_Rdp);
        });

    [StaFact]
    public void ChoosingAgainFromAnotherTab_FocusesTheDisplayName()
        => RunOnDialog(new ServerDialogViewModel(), (dialog, viewModel) =>
        {
            AssertFocus(dialog, dialog.ProtocolCard_Rdp);
            viewModel.SelectProtocolCommand.Execute("SSH");
            AssertFocus(dialog, dialog.DlgSrv_DisplayNameBox);
            dialog.MainTabControl.SelectedItem = dialog.DlgSrv_TabOptions;
            dialog.UpdateLayout();
            viewModel.BackToProtocolSelectorCommand.Execute(null);
            AssertFocus(dialog, dialog.ProtocolCard_Rdp);

            viewModel.SelectProtocolCommand.Execute("RDP");

            AssertFocus(dialog, dialog.DlgSrv_DisplayNameBox);
        });

    /// <summary>Saving an ad hoc connection opens in add mode with the form already shown.</summary>
    [StaFact]
    public void OpeningOnTheFormInAddMode_FocusesTheDisplayName()
        => RunOnDialog(
            new ServerDialogViewModel { IsProtocolSelected = true },
            (dialog, _) => AssertFocus(dialog, dialog.DlgSrv_DisplayNameBox));

    [StaFact]
    public void OpeningInEditMode_FocusesTheDisplayName()
        => RunOnDialog(
            new ServerDialogViewModel { IsEditMode = true, IsProtocolSelected = true },
            (dialog, _) => AssertFocus(dialog, dialog.DlgSrv_DisplayNameBox));

    private static void AssertFocus(ServerDialog dialog, IInputElement expected)
    {
        // The dialog reads its settings before it places the focus, and defers the placement.
        DateTime deadline = DateTime.UtcNow + FocusTimeout;
        while (!ReferenceEquals(expected, FocusManager.GetFocusedElement(dialog)) && DateTime.UtcNow < deadline)
        {
            Pump();
        }

        IInputElement? focused = FocusManager.GetFocusedElement(dialog);
        Assert.True(
            ReferenceEquals(expected, focused),
            $"Expected the focus on {(expected as FrameworkElement)?.Name}, found "
            + $"'{(focused as FrameworkElement)?.Name}' ({focused?.GetType().Name ?? "nothing"}).");
    }

    private static void Pump()
    {
        DispatcherFrame frame = new();
        _ = Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        Thread.Sleep(10);
    }

    private static void RunOnDialog(
        ServerDialogViewModel viewModel,
        Action<ServerDialog, ServerDialogViewModel> assertions)
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-dialog-focus", Guid.NewGuid().ToString("N"));
        ConfigManager config = new(root);
        Task.Run(config.InitializeAsync).GetAwaiter().GetResult();
        WpfTestHost.ResetLocale();

        try
        {
            WpfTestHost.Invoke(() =>
            {
                ServerDialog dialog = new(WpfTestHost.Localizer, config)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10_000,
                    Top = -10_000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    DataContext = viewModel
                };

                try
                {
                    dialog.Show();
                    assertions(dialog, viewModel);
                }
                finally
                {
                    // A dirty dialog asks before closing, and nobody is there to answer.
                    viewModel.IsDirty = false;
                    dialog.Close();
                }
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
