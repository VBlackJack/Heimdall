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
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using Heimdall.App.Controls;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

// What the lock panel of a modal dialog does to the form under it, on windows that are never shown.
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class WorkspaceLockPanelTests
{
    private const string Typed = "TypedBeforeTheLock";

    [Fact]
    public void Lock_CoversTheForm_AndUnlockGivesItBackUnchanged()
    {
        RunWithApplication(() =>
        {
            ServerDialog dialog = new() { DataContext = new ServerDialogViewModel() };
            FakeLockSource source = new();
            (WorkspaceLockPanel panel, FrameworkElement form) = Attach(dialog, "DlgSrv_Form", source);
            PasswordBox password = (PasswordBox)dialog.FindName("RdpPasswordBox");
            TextBox name = (TextBox)dialog.FindName("DlgSrv_DisplayNameBox");
            password.Password = Typed;
            name.Text = Typed;
            ComboBox combo = (ComboBox)dialog.FindName("DlgSrv_RdpColorDepthCombo");
            combo.IsDropDownOpen = true;

            source.IsWorkspaceLocked = true;
            Pump();

            Assert.True(panel.IsLocked);
            Assert.Equal(Visibility.Visible, panel.Visibility);
            Assert.Equal(Visibility.Hidden, form.Visibility);
            Assert.False(form.IsEnabled);
            Assert.False(combo.IsDropDownOpen);

            // Disabled buttons are what makes Enter, Escape and the access keys do nothing.
            Assert.False(((Button)dialog.FindName("DlgSrv_SaveBtn")).IsEnabled);
            Assert.False(((Button)dialog.FindName("DlgSrv_CancelBtn")).IsEnabled);

            source.IsWorkspaceLocked = false;

            Assert.False(panel.IsLocked);
            Assert.Equal(Visibility.Collapsed, panel.Visibility);
            Assert.Equal(Visibility.Visible, form.Visibility);
            Assert.True(form.IsEnabled);
            Assert.Equal(Typed, password.Password);
            Assert.Equal(Typed, name.Text);
        });
    }

    [Fact]
    public void ADialogOpenedWhileLocked_IsCovered()
    {
        RunWithApplication(() =>
        {
            GatewayDialog dialog = new() { DataContext = new GatewayDialogViewModel() };

            (WorkspaceLockPanel panel, FrameworkElement form) =
                Attach(dialog, "GatewayForm", new FakeLockSource { IsWorkspaceLocked = true });

            Assert.True(panel.IsLocked);
            Assert.Equal(Visibility.Hidden, form.Visibility);
        });
    }

    [Fact]
    public void Lock_CoversTheBulkPasswordDialog()
    {
        RunWithApplication(() =>
        {
            ServerBulkEditPasswordDialog dialog = new()
            {
                DataContext = new ServerBulkEditPasswordViewModel(new LocalizationManager(), 2)
            };

            (WorkspaceLockPanel panel, FrameworkElement form) =
                Attach(dialog, "BulkPwd_Form", new FakeLockSource { IsWorkspaceLocked = true });

            Assert.True(panel.IsLocked);
            Assert.Equal(Visibility.Visible, panel.Visibility);
            Assert.Equal(Visibility.Hidden, form.Visibility);
            Assert.False(form.IsEnabled);
        });
    }

    // One unlock view model per lock: a second window must not double the attempts.
    [Fact]
    public void TwoWindows_ShareTheUnlockViewModel_AndUncoverTogether()
    {
        RunWithApplication(() =>
        {
            FakeLockSource source = new()
            {
                LockOverlayViewModel = new VaultUnlockDialogViewModel(
                    _ => Task.CompletedTask,
                    new PinManager(),
                    new LocalizationManager(),
                    migrationInProgress: false),
                IsWorkspaceLocked = true
            };
            ServerDialog server = new() { DataContext = new ServerDialogViewModel() };
            GatewayDialog gateway = new() { DataContext = new GatewayDialogViewModel() };
            (WorkspaceLockPanel first, _) = Attach(server, "DlgSrv_Form", source);
            (WorkspaceLockPanel second, _) = Attach(gateway, "GatewayForm", source);

            Assert.Same(source.LockOverlayViewModel, ((FrameworkElement)first.FindName("Card")).DataContext);
            Assert.Same(source.LockOverlayViewModel, ((FrameworkElement)second.FindName("Card")).DataContext);

            source.IsWorkspaceLocked = false;

            Assert.False(first.IsLocked);
            Assert.False(second.IsLocked);
        });
    }

    // The dialogs are never shown, so a save that went through would throw on DialogResult.
    [Fact]
    public void SaveWhileLocked_LeavesEveryDialogAsItIs()
    {
        RunWithApplication(() =>
        {
            FakeLockSource source = new() { IsWorkspaceLocked = true };
            ServerDialogViewModel serverViewModel = new() { IsEditMode = true, IsProtocolSelected = true };
            ServerDialog server = new() { DataContext = serverViewModel };
            Attach(server, "DlgSrv_Form", source);
            GatewayDialogViewModel gatewayViewModel = new()
            {
                Name = "Gateway",
                Host = "gateway.example.test",
                User = "user"
            };
            GatewayDialog gateway = new() { DataContext = gatewayViewModel };
            Attach(gateway, "GatewayForm", source);
            ServerBulkEditPasswordViewModel bulkViewModel = new(new LocalizationManager(), 2);
            ServerBulkEditPasswordDialog bulk = new() { DataContext = bulkViewModel };
            Attach(bulk, "BulkPwd_Form", source);
            ((PasswordBox)bulk.FindName("PasswordInput")).Password = Typed;
            ((PasswordBox)bulk.FindName("ConfirmPasswordInput")).Password = Typed;
            Assert.True(bulkViewModel.IsApplyEnabled);

            Click((Button)server.FindName("DlgSrv_SaveBtn"));
            Click((Button)gateway.FindName("SaveBtn"));
            Click(DefaultButton((FrameworkElement)bulk.FindName("BulkPwd_Form")));

            Assert.Null(server.SavedProfile);
            Assert.Null(serverViewModel.ValidationError);
            Assert.Null(gateway.SavedGateway);
        });
    }

    private static Button DefaultButton(DependencyObject root)
        => Descendants(root).OfType<Button>().Single(button => button.IsDefault);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        => LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
            .SelectMany(child => Descendants(child).Prepend(child));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static (WorkspaceLockPanel Panel, FrameworkElement Form) Attach(
        Window dialog, string formName, FakeLockSource source)
    {
        WorkspaceLockPanel panel = (WorkspaceLockPanel)dialog.FindName("LockPanel");
        FrameworkElement form = (FrameworkElement)dialog.FindName(formName);
        panel.Attach(form, source);

        // A binding set before the first frame is resolved at DataBind priority.
        Pump();
        return (panel, form);
    }

    private static void Pump()
        => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
            () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

    private static void RunWithApplication(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                Assert.Null(Application.Current);
                App application = new();
                application.InitializeComponent();
                try
                {
                    action();
                }
                finally
                {
                    application.Shutdown();
                    ResetApplicationSingleton();
                }
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static void ResetApplicationSingleton()
    {
        System.Reflection.BindingFlags flags =
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        typeof(Application).GetField("_appInstance", flags)!.SetValue(null, null);
        typeof(Application).GetField("_appCreatedInThisAppDomain", flags)!.SetValue(null, false);
        typeof(Application).GetField("_isShuttingDown", flags)!.SetValue(null, false);
    }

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
