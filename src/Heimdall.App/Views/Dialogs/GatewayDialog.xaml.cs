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
using Heimdall.App.Services;
using Heimdall.App.Theming;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace Heimdall.App.Views.Dialogs;

/// <summary>
/// SSH gateway add/edit dialog. Code-behind is limited to PasswordBox handling,
/// file browse, and DialogResult assignment.
/// </summary>
public partial class GatewayDialog : Window
{
    private bool _suppressCredentialDirtyTracking;

    public GatewayDialog()
    {
        InitializeComponent();
        WindowThemeHelper.ApplyCurrentTheme(this);
        Loaded += InitializeDiagnostics;
        Closed += (_, _) => (DataContext as GatewayDialogViewModel)?.CloseDiagnostics();

        Loaded += (_, _) =>
        {
            if (DataContext is GatewayDialogViewModel { Localizer: not null } vm)
            {
                vm.EnsureDialogTitle();
                CancelBtn.Content = vm.Localizer["BtnCancel"];
                SaveBtn.Content = vm.Localizer["BtnSave"];
                System.Windows.Automation.AutomationProperties.SetName(CancelBtn, vm.Localizer["BtnCancel"]);
                System.Windows.Automation.AutomationProperties.SetName(SaveBtn, vm.Localizer["BtnSave"]);

                // Form labels
                LblName.Text = vm.Localizer["GatewayDialogLabelName"];
                LblHost.Text = vm.Localizer["GatewayDialogLabelHost"];
                LblPort.Text = vm.Localizer["GatewayDialogLabelPort"];
                LblUsername.Text = vm.Localizer["GatewayDialogLabelUsername"];
                LblKeyPath.Text = vm.Localizer["GatewayDialogLabelKeyPath"];
                LblAgentKey.Text = vm.Localizer["GatewayDialogLabelAgentKey"];
                vm.RebuildSshAgentKeyChoices();
                // LblPassword is bound to GatewayPasswordLabel on the ViewModel.
                LblKeyPassphrase.Text = vm.Localizer["GatewayDialogLabelPassphrase"];
                LblParentGateway.Text = vm.Localizer["GatewayDialogLabelParentGateway"];
                LblHostKeyFingerprint.Text = vm.Localizer["GatewayDialogLabelHostKeyFingerprint"];
                LblHostKeyFingerprintHint.Text = vm.Localizer["GatewayHostKeyFingerprintHint"];
                BtnBrowse.Content = vm.Localizer["GatewayDialogBtnBrowse"];
                BtnBrowse.ToolTip = vm.Localizer["TooltipBrowse"];
                System.Windows.Automation.AutomationProperties.SetName(BtnBrowse, vm.Localizer["GatewayDialogBtnBrowse"]);

                // Input field accessibility
                System.Windows.Automation.AutomationProperties.SetName(TxtName, vm.Localizer["GatewayDialogLabelName"]);
                System.Windows.Automation.AutomationProperties.SetName(TxtHost, vm.Localizer["GatewayDialogLabelHost"]);
                System.Windows.Automation.AutomationProperties.SetName(TxtPort, vm.Localizer["GatewayDialogLabelPort"]);
                System.Windows.Automation.AutomationProperties.SetName(TxtUsername, vm.Localizer["GatewayDialogLabelUsername"]);
                System.Windows.Automation.AutomationProperties.SetName(TxtKeyPath, vm.Localizer["GatewayDialogLabelKeyPath"]);
                System.Windows.Automation.AutomationProperties.SetName(CmbAgentKey, vm.Localizer["GatewayDialogLabelAgentKey"]);
                System.Windows.Automation.AutomationProperties.SetName(PasswordBox, vm.GatewayPasswordLabel);
                System.Windows.Automation.AutomationProperties.SetName(KeyPassphraseBox, vm.Localizer["GatewayDialogLabelPassphrase"]);
                System.Windows.Automation.AutomationProperties.SetName(CmbParentGateway, vm.Localizer["GatewayDialogLabelParentGateway"]);
                System.Windows.Automation.AutomationProperties.SetName(TxtHostKeyFingerprint, vm.Localizer["GatewayDialogLabelHostKeyFingerprint"]);

                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(GatewayDialogViewModel.GatewayPasswordLabel))
                        System.Windows.Automation.AutomationProperties.SetName(PasswordBox, vm.GatewayPasswordLabel);
                    if (e.PropertyName == nameof(GatewayDialogViewModel.HasKeyPath) && !vm.HasKeyPath)
                        ClearKeyPassphraseInput();
                };
            }

            TxtName.Focus();
        };
    }

    private async void InitializeDiagnostics(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GatewayDialogViewModel vm || vm.DiagnosticsReady) return;
        try
        {
            IServiceProvider? services = (Application.Current as App)?.Services;
            if (services is null) return;
            IConfigManager config = services.GetRequiredService<IConfigManager>();
            AppSettings settings = await config.LoadSettingsAsync();
            GatewayDiagnosticService.Configure(
                vm,
                settings,
                services.GetRequiredService<IHostKeyTrustService>(),
                services.GetService<Heimdall.Core.Localization.LocalizationManager>());
            await LoadAgentKeysAsync(vm, settings.SshAgentPreference).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Gateway diagnostic initialization failed: {ex.GetType().Name}");
            vm.DiagnosticStatus = vm.Localizer?["GatewayDiagnosticUnavailable"] ?? "GatewayDiagnosticUnavailable";
        }
    }

    private async void OnRefreshAgentKeysClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GatewayDialogViewModel vm) return;
        var preference = SshAgentPreference.AutoOpenSshFirst;
        try
        {
            var config = (Application.Current as App)?.Services?.GetService<IConfigManager>();
            if (config is not null)
            {
                var settings = await config.LoadSettingsAsync().ConfigureAwait(true);
                preference = settings.SshAgentPreference;
            }

            await LoadAgentKeysAsync(vm, preference).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Gateway agent key refresh failed: {ex.GetType().Name}");
        }
    }

    private static async Task LoadAgentKeysAsync(GatewayDialogViewModel vm, SshAgentPreference preference)
    {
        var keys = await Task.Run(() =>
            SshAgentInspector.ListLoadedKeys(SshAgentRegistry.CreateDefault(preference))).ConfigureAwait(true);
        vm.SetLoadedAgentKeys(keys);
    }

    private void OnTestRouteClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GatewayDialogViewModel vm || !vm.TestGatewayRouteCommand.CanExecute(null)) return;
        vm.Password = PasswordBox.Password;
        vm.KeyPassphrase = vm.HasKeyPath ? KeyPassphraseBox.Password : "";
        vm.SshProxyPassword = vm.HasSshProxy ? ProxyPasswordBox.Password : "";
        vm.TestGatewayRouteCommand.Execute(null);
    }

    private void OnCopyDiagnosticClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is GatewayDialogViewModel vm) vm.CopyDiagnosticReport(new WpfClipboardService());
    }

    private void OnCredentialPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressCredentialDirtyTracking
            && DataContext is GatewayDialogViewModel vm)
        {
            vm.IsDirty = true;
            vm.InvalidateDiagnosticResult();
        }
    }

    private void ClearCredentialInputs()
    {
        RunWithoutCredentialDirtyTracking(() =>
        {
            PasswordBox.Clear();
            KeyPassphraseBox.Clear();
            ProxyPasswordBox.Clear();
        });
    }

    private void OnClearStoredCredentialClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string boxName }
            && FindName(boxName) is System.Windows.Controls.PasswordBox box)
        {
            RunWithoutCredentialDirtyTracking(box.Clear);
        }
    }

    private void ClearKeyPassphraseInput()
        => RunWithoutCredentialDirtyTracking(KeyPassphraseBox.Clear);

    private void RunWithoutCredentialDirtyTracking(Action action)
    {
        bool wasSuppressed = _suppressCredentialDirtyTracking;
        _suppressCredentialDirtyTracking = true;
        try
        {
            action();
        }
        finally
        {
            _suppressCredentialDirtyTracking = wasSuppressed;
        }
    }

    internal SshGatewayDto? SavedGateway { get; private set; }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        // Covered by the lock panel: nothing is saved behind it, typed password or not.
        if (LockPanel.IsLocked || DataContext is not GatewayDialogViewModel vm)
        {
            return;
        }

        // Transfer PasswordBox value (WPF PasswordBox cannot be databound)
        vm.Password = PasswordBox.Password;
        vm.KeyPassphrase = vm.HasKeyPath ? KeyPassphraseBox.Password : "";
        vm.SshProxyPassword = vm.HasSshProxy ? ProxyPasswordBox.Password : "";

        // Save is the default button, so Enter reaches here with the focus still in a box. The
        // port is pushed again here, and text it could not convert blocks the save instead of
        // leaving the previous port to be stored.
        System.Windows.Data.BindingExpression? portBinding =
            TxtPort.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty);
        portBinding?.UpdateSource();
        TxtKeyPath.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();

        vm.ValidateCommand.Execute(null);
        if (portBinding?.HasError == true)
        {
            vm.ReportUnreadablePort();
        }

        if (vm.ValidationError is not null)
        {
            return;
        }

        // Built while the dialog is still open, so that a locked vault leaves the form as it is.
        SavedGateway = vm.TryBuildForSave();
        if (SavedGateway is not null)
        {
            DialogResult = true;

            // Clear password from UI memory (CWE-316)
            ClearCredentialInputs();
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Skip dirty check when the user clicked Save (DialogResult == true)
        if (DialogResult == true)
        {
            ClearCredentialInputs();
            return;
        }

        if (DataContext is not GatewayDialogViewModel { IsDirty: true } vm)
        {
            ClearCredentialInputs();
            return;
        }

        var title = vm.Localizer?["DialogUnsavedWarningTitle"] ?? "Unsaved Changes";
        var message = vm.Localizer?["DialogUnsavedWarning"]
            ?? "You have unsaved changes. Discard them and close?";
        var yes = vm.Localizer?["BtnYes"] ?? "Yes";
        var no = vm.Localizer?["BtnNo"] ?? "No";

        var discard = MessageDialog.ShowDestructiveConfirm(this, title, message, yes, no);
        if (!discard)
        {
            e.Cancel = true;
            return;
        }

        ClearCredentialInputs();
    }

    private void OnBrowseKeyClick(object sender, RoutedEventArgs e)
    {
        var localizer = (DataContext as GatewayDialogViewModel)?.Localizer;
        var dialog = new OpenFileDialog
        {
            Title = localizer?["GatewayDialogSelectSshKey"] ?? "Select SSH Key",
            Filter = localizer?["ServerDialogBrowseKeyFilter"] ?? "PPK Files (*.ppk)|*.ppk|PEM Files (*.pem)|*.pem|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true && DataContext is GatewayDialogViewModel vm)
        {
            vm.KeyPath = dialog.FileName;
        }
    }

    private void OnBrowseCertificateClick(object sender, RoutedEventArgs e)
    {
        var localizer = (DataContext as GatewayDialogViewModel)?.Localizer;
        var dialog = new OpenFileDialog
        {
            Title = localizer?["GatewayDialogSelectSshCertificate"] ?? "Select SSH User Certificate",
            Filter = localizer?["TreeCtxDeploySshKeyPubFilter"] ?? "SSH Public Keys (*.pub)|*.pub|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true && DataContext is GatewayDialogViewModel vm)
        {
            vm.SshCertificatePath = dialog.FileName;
        }
    }
}
