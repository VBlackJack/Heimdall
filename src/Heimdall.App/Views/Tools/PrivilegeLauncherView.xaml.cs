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
using System.Windows.Media;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Microsoft.Win32;

namespace Heimdall.App.Views.Tools;

/// <summary>
/// Tool view for launching processes under elevated security contexts
/// (Administrator, SYSTEM, TrustedInstaller).
/// </summary>
public partial class PrivilegeLauncherView : UserControl, IToolView
{
    private LocalizationManager? _localizer;
    private bool _disposed;

    /// <summary>Privilege level items bound to the ComboBox.</summary>
    private readonly record struct PrivilegeLevelItem(PrivilegeLevel Level, string DisplayName);

    private Button? _taskManagerButton;
    private LocalizedText? _status;

    /// <summary>Quick-launch shortcut definition.</summary>
    private readonly record struct QuickLaunchEntry(string Label, string ExePath);

    public PrivilegeLauncherView()
    {
        InitializeComponent();
    }

    public void Initialize(ToolContext? context, LocalizationManager? localizer)
    {
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        _localizer = localizer;
        if (_localizer is not null) _localizer.LocaleChanged += OnLocaleChanged;
        ApplyLocalization();
        PopulateQuickLaunchButtons();

        // Show warning if not elevated
        if (!PrivilegeLauncher.IsCurrentProcessElevated())
        {
            WarningPanel.Visibility = Visibility.Visible;
        }

        // Pre-fill executable path from context argument
        if (!string.IsNullOrEmpty(context?.Argument))
            TxtExecutablePath.Text = context.Argument;

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            TxtExecutablePath.Focus();
        });
    }

    private void ApplyLocalization()
    {
        HeaderTitle.Text = L("ToolPrivLaunchTitle");
        LblExecutable.Text = L("ToolPrivLaunchLblExecutable");
        BtnBrowse.Content = L("ToolPrivLaunchBtnBrowse");
        LblPrivilegeLevel.Text = L("ToolPrivLaunchLblPrivilegeLevel");
        LblArguments.Text = L("ToolPrivLaunchLblArguments");
        BtnLaunch.Content = L("ToolPrivLaunchBtnLaunch");

        // Accessibility
        System.Windows.Automation.AutomationProperties.SetName(TxtExecutablePath, L("ToolPrivLaunchLblExecutable"));
        System.Windows.Automation.AutomationProperties.SetName(BtnBrowse, L("ToolPrivLaunchBtnBrowse"));
        System.Windows.Automation.AutomationProperties.SetName(CmbPrivilegeLevel, L("ToolPrivLaunchLblPrivilegeLevel"));
        System.Windows.Automation.AutomationProperties.SetName(TxtArguments, L("ToolPrivLaunchLblArguments"));
        System.Windows.Automation.AutomationProperties.SetName(BtnLaunch, L("ToolPrivLaunchBtnLaunch"));
        System.Windows.Automation.AutomationProperties.SetName(BtnHelp, L("ToolHelpTooltip"));
        System.Windows.Automation.AutomationProperties.SetName(BtnCloseHelp, L("BtnClose"));

        BtnHelp.ToolTip = L("ToolHelpTooltip");

        TxtWarning.Text = L("ToolPrivLaunchWarningNotElevated");
        PopulatePrivilegeLevels();

        // Quick launch shortcuts: only the translated one has a text to write again.
        LblQuickLaunch.Text = L("ToolPrivLaunchLblQuickLaunch");
        RenameTaskManagerButton();
    }

    /// <summary>
    /// Fills the level list with localized names. The chosen level is kept: it is found again by
    /// its value, never by its position, so that no other level is ever launched with.
    /// </summary>
    private void PopulatePrivilegeLevels()
    {
        PrivilegeLevel chosen = CmbPrivilegeLevel.SelectedItem is PrivilegeLevelItem current
            ? current.Level
            : PrivilegeLevel.CurrentUserElevated;

        List<PrivilegeLevelItem> levels =
        [
            new(PrivilegeLevel.CurrentUserElevated, L("ToolPrivLaunchLevelElevated")),
            new(PrivilegeLevel.System, L("ToolPrivLaunchLevelSystem")),
            new(PrivilegeLevel.TrustedInstaller, L("ToolPrivLaunchLevelTrustedInstaller")),
        ];

        CmbPrivilegeLevel.DisplayMemberPath = "DisplayName";
        CmbPrivilegeLevel.ItemsSource = levels;
        CmbPrivilegeLevel.SelectedIndex = levels.FindIndex(item => item.Level == chosen);
    }

    private void RenameTaskManagerButton()
    {
        if (_taskManagerButton is null) return;

        var label = L("ToolPrivLaunchQuickTaskManager");
        _taskManagerButton.Content = label;
        System.Windows.Automation.AutomationProperties.SetName(_taskManagerButton, label);
    }

    private void PopulateQuickLaunchButtons()
    {
        QuickLaunchPanel.Children.Clear();

        var sys32 = Environment.SystemDirectory; // C:\Windows\System32
        var taskManagerPath = Path.Combine(sys32, "Taskmgr.exe");
        var shortcuts = new List<QuickLaunchEntry>
        {
            new("CMD", Path.Combine(sys32, "cmd.exe")),
            new("PowerShell", Path.Combine(sys32, "WindowsPowerShell", "v1.0", "powershell.exe")),
            new("Regedit", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe")),
            new(L("ToolPrivLaunchQuickTaskManager"), taskManagerPath),
            new("Explorer", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")),
        };

        // pwsh.exe (PowerShell 7+) - search PATH and common install locations
        var pwshPath = FindInPath("pwsh.exe")
            ?? FindInProgramFiles("PowerShell", "pwsh.exe");
        if (pwshPath is not null)
            shortcuts.Insert(2, new("pwsh", pwshPath));

        var tabIndex = 10;
        foreach (var shortcut in shortcuts)
        {
            if (!File.Exists(shortcut.ExePath)) continue;

            var btn = new Button
            {
                Content = shortcut.Label,
                Tag = shortcut.ExePath,
                Style = (Style)FindResource("SecondaryButtonStyle"),
                Padding = (Thickness)FindResource("PaddingButtonPrimary"),
                Margin = (Thickness)FindResource("MarginButtonGroup"),
                TabIndex = tabIndex++
            };
            System.Windows.Automation.AutomationProperties.SetName(btn, shortcut.Label);
            btn.Click += OnQuickLaunchClick;
            QuickLaunchPanel.Children.Add(btn);
            if (shortcut.ExePath == taskManagerPath)
            {
                _taskManagerButton = btn;
            }
        }
    }

    private void OnQuickLaunchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            TxtExecutablePath.Text = path;
    }

    private static string? FindInPath(string fileName)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVar)) return null;

        foreach (var dir in pathVar.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private const int FallbackSearchMaxDepth = 1;

    private static string? FindInProgramFiles(string subDir, string fileName)
    {
        string?[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        ];

        foreach (var root in roots)
        {
            var match = FindUnder(root, subDir, fileName);
            if (match is not null) return match;
        }
        return null;
    }

    /// <summary>
    /// Looks for <paramref name="fileName"/> in <c>root/subDir</c> and one folder below it
    /// (e.g. PowerShell/7/pwsh.exe). Inaccessible folders are skipped instead of abandoning the root.
    /// </summary>
    internal static string? FindUnder(string? root, string subDir, string fileName)
    {
        if (string.IsNullOrEmpty(root)) return null;
        var dir = Path.Combine(root, subDir);
        if (!Directory.Exists(dir)) return null;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = FallbackSearchMaxDepth,
            IgnoreInaccessible = true
        };

        try
        {
            foreach (var match in Directory.EnumerateFiles(dir, fileName, options))
                return match;
        }
        catch (IOException) { }
        return null;
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = L("ToolPrivLaunchBrowseTitle"),
            Filter = L("ToolPrivLaunchBrowseFilter"),
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
            TxtExecutablePath.Text = dialog.FileName;
    }

    /// <summary>
    /// Returns the localized user-facing failure message for a launch result.
    /// <see cref="PrivilegeLaunchResult.ErrorMessage"/> is an English diagnostic for logs
    /// and is never surfaced directly in the UI.
    /// </summary>
    internal static string DescribeFailure(PrivilegeLaunchResult result, Func<string, string> localize)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(localize);

        return result.RefusedByPolicy
            ? localize("ToolPrivLaunchStatusForbiddenByPolicy")
            : localize("ToolPrivLaunchStatusFailed");
    }

    private static Task<PrivilegeLaunchResult> RunLaunchOnDedicatedThreadAsync(
        string exePath,
        string? args,
        PrivilegeLevel level)
    {
        // Use a dedicated thread rather than Task.Run: if RevertToSelf fails during
        // SYSTEM/TrustedInstaller impersonation, a thread-pool thread would remain tainted.
        TaskCompletionSource<PrivilegeLaunchResult> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                tcs.TrySetResult(PrivilegeLauncher.Launch(exePath, args, level));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "PrivilegeLauncher"
        };
        thread.Start();
        return tcs.Task;
    }

    private async void OnLaunchClick(object sender, RoutedEventArgs e)
    {
        if (_disposed)
            return;

        var exePath = TxtExecutablePath.Text.Trim();
        if (string.IsNullOrEmpty(exePath))
        {
            ShowStatus(isError: true, () => L("ToolPrivLaunchErrorNoPath"));
            return;
        }

        if (CmbPrivilegeLevel.SelectedItem is not PrivilegeLevelItem selected)
            return;

        var args = TxtArguments.Text.Trim();
        BtnLaunch.IsEnabled = false;
        try
        {
            var result = await RunLaunchOnDedicatedThreadAsync(
                exePath,
                string.IsNullOrEmpty(args) ? null : args,
                selected.Level);

            if (_disposed)
                return;

            if (result.Success)
            {
                var processId = result.ProcessId;
                ShowStatus(
                    isError: false,
                    () => string.Format(L("ToolPrivLaunchStatusSuccess"), processId));
            }
            else
            {
                if (!result.RefusedByPolicy && !string.IsNullOrWhiteSpace(result.ErrorMessage))
                {
                    FileLogger.Warn($"PrivilegeLauncherView: launch failed: {result.ErrorMessage}");
                }

                ShowStatus(isError: true, () => DescribeFailure(result, L));
            }
        }
        catch (Exception ex)
        {
            FileLogger.Warn("PrivilegeLauncherView: unexpected error during privileged launch", ex);
            if (!_disposed)
            {
                ShowStatus(isError: true, () => L("ToolPrivLaunchStatusFailed"));
            }
        }
        finally
        {
            if (!_disposed)
            {
                BtnLaunch.IsEnabled = true;
            }
        }
    }

    private void ShowStatus(bool isError, Func<string> render)
    {
        _status = new LocalizedText(render);
        StatusPanel.Visibility = Visibility.Visible;

        var surface = TryFindResource("SurfaceBrush") as Brush ?? Brushes.Transparent;
        var border = TryFindResource(isError ? "ErrorBrush" : "SuccessBrush") as Brush ?? Brushes.Gray;
        var text = TryFindResource(isError ? "ErrorTextBrush" : "SuccessTextBrush") as Brush ?? Brushes.White;

        StatusPanel.Background = surface;
        StatusPanel.BorderBrush = border;
        TxtStatusIcon.Text = isError ? "\uEA39" : "\uE73E"; // ErrorBadge : CheckMark
        TxtStatusIcon.Foreground = text;
        TxtStatus.Text = _status.Value;
        TxtStatus.Foreground = text;
    }

    private void OnLocaleChanged(string _)
    {
        ApplyLocalization();
        if (_status is not null)
        {
            TxtStatus.Text = _status.Value;
        }

        if (HelpPanel.Visibility == Visibility.Visible)
        {
            TxtHelpContent.Text = L("ToolHelpPRIVLAUNCH").Replace("\\n", "\n");
        }
    }

    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        if (HelpPanel.Visibility == Visibility.Visible)
        {
            HelpPanel.Visibility = Visibility.Collapsed;
            return;
        }
        TxtHelpContent.Text = L("ToolHelpPRIVLAUNCH").Replace("\\n", "\n");
        HelpPanel.Visibility = Visibility.Visible;
    }

    private void OnCloseHelpClick(object sender, RoutedEventArgs e)
    {
        HelpPanel.Visibility = Visibility.Collapsed;
    }

    private string L(string key) => _localizer?[key] ?? key;

    public void Dispose()
    {
        _disposed = true;
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        GC.SuppressFinalize(this);
    }
}
