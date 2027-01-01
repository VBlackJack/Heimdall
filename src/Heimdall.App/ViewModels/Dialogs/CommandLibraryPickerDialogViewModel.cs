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

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels.CommandLibrary;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Microsoft.Extensions.DependencyInjection;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Services;
using CommandTemplate = TwinShell.Core.Models.CommandTemplate;
using TemplateParameter = TwinShell.Core.Models.TemplateParameter;

namespace Heimdall.App.ViewModels.Dialogs;

public partial class CommandLibraryPickerDialogViewModel : ObservableObject
{
    private readonly LocalizationManager _localizer;
    private readonly IServiceScopeFactory _scopeFactory;
    private AutoPrefillContext? _prefillContext;
    private string? _preselectedActionId;
    private IReadOnlyDictionary<string, string>? _existingValues;

    public ObservableCollection<CommandLibraryPickerItem> Actions { get; } = [];
    public ObservableCollection<TemplateParameterInputViewModel> Parameters { get; } = [];
    private readonly ICollectionView _actionsView;

    public ICollectionView ActionsView => _actionsView;

    public CommandLibraryPickerDialogViewModel(LocalizationManager localizer, IServiceScopeFactory scopeFactory)
    {
        _localizer = localizer;
        _scopeFactory = scopeFactory;
        _actionsView = CollectionViewSource.GetDefaultView(Actions);
    }

    public string? PlatformFilter
    {
        get => _platformFilter;
        set
        {
            SetProperty(ref _platformFilter, value);
            _actionsView.Refresh();
            OnPropertyChanged(nameof(IsNoResultsVisible));
        }
    }

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    private string? _platformFilter;

    [ObservableProperty]
    private CommandLibraryPickerItem? _selectedAction;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string _generatedCommand = string.Empty;

    public string DialogTitle => _localizer["DialogTitleCommandLibraryPicker"];

    // ICollectionView.IsEmpty answers this without walking the filtered view, which the
    // enumerate-and-count form did on every keystroke and every filter change.
    public bool IsNoResultsVisible =>
        !IsLoading
        && ActionsView is not null
        && ActionsView.IsEmpty
        && (!string.IsNullOrWhiteSpace(SearchText) || PlatformFilter is not null);

    public string? ResultActionId { get; private set; }

    public Dictionary<string, string>? ResultParams { get; private set; }

    public string? ResultActionTitle { get; private set; }

    public event Action? CloseRequested;

    /// <summary>
    /// The operating system the profile being edited declares for its far end. Post-connect runs
    /// over SSH, so an undeclared far end keeps the Linux template; a declared Windows one - SSH
    /// into Windows OpenSSH - picks and previews the Windows template instead.
    /// </summary>
    public RemoteOs RemoteOs { get; init; } = RemoteOs.Auto;

    /// <summary>True when the Windows template is the one this picker links and previews.</summary>
    public bool UsesWindowsTemplate =>
        RemoteOsResolver.Resolve(RemoteOs, PostConnectConnectionType) == RemoteOs.Windows;

    /// <summary>Post-connect steps run only over SSH terminals.</summary>
    private const string PostConnectConnectionType = "SSH";

    public bool CanConfirm =>
        SelectedAction is not null
        && HasActiveTemplate(SelectedAction)
        && Parameters.All(parameter => !parameter.Required || !string.IsNullOrWhiteSpace(parameter.Value));

    public Task InitializeAsync(AutoPrefillContext? prefillContext = null)
    {
        _prefillContext = prefillContext;
        _preselectedActionId = null;
        _existingValues = null;
        ResultActionId = null;
        ResultActionTitle = null;
        ResultParams = null;
        return LoadAsync();
    }

    public Task InitializeForChangeAsync(
        AutoPrefillContext prefillContext,
        string existingActionId,
        IReadOnlyDictionary<string, string> existingValues)
    {
        ArgumentNullException.ThrowIfNull(prefillContext);
        ArgumentException.ThrowIfNullOrWhiteSpace(existingActionId);
        ArgumentNullException.ThrowIfNull(existingValues);

        _prefillContext = prefillContext;
        _preselectedActionId = existingActionId;
        _existingValues = existingValues;
        ResultActionId = null;
        ResultActionTitle = null;
        ResultParams = null;
        return LoadAsync();
    }

    partial void OnSearchTextChanged(string value)
    {
        _actionsView.Refresh();
        OnPropertyChanged(nameof(IsNoResultsVisible));
    }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsNoResultsVisible));

    partial void OnSelectedActionChanged(CommandLibraryPickerItem? value)
    {
        foreach (var parameter in Parameters)
        {
            parameter.PropertyChanged -= OnParameterPropertyChanged;
        }

        Parameters.Clear();
        ErrorMessage = null;

        if (value is null)
        {
            GeneratedCommand = string.Empty;
            OnPropertyChanged(nameof(CanConfirm));
            ConfirmCommand.NotifyCanExecuteChanged();
            return;
        }

        if (!HasActiveTemplate(value))
        {
            GeneratedCommand = string.Empty;
            ErrorMessage = UsesWindowsTemplate
                ? _localizer["LabelCommandLibraryPickerNoWindowsTemplate"]
                : _localizer["LabelCommandLibraryPickerNoLinuxTemplate"];
            OnPropertyChanged(nameof(CanConfirm));
            ConfirmCommand.NotifyCanExecuteChanged();
            return;
        }

        foreach (var parameter in ActiveParameters(value))
        {
            var vm = new TemplateParameterInputViewModel(parameter);
            vm.PropertyChanged += OnParameterPropertyChanged;
            Parameters.Add(vm);
        }

        ApplyParameterValues(value);
        RegeneratePreview();

        OnPropertyChanged(nameof(CanConfirm));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            if (scope.ServiceProvider.GetService<CommandLibraryState>() is { IsUnavailable: true })
            {
                ErrorMessage = _localizer[CommandLibraryState.UnavailableMessageKey];
                return;
            }

            var actionService = scope.ServiceProvider.GetRequiredService<IActionService>();

            // No ConfigureAwait(false) here: everything below this await mutates the
            // dispatcher-owned Actions collection and the ListCollectionView built over
            // it, so the continuation has to resume on the thread that created them.
            // ActionService already applies ConfigureAwait(false) internally, which means
            // the caller's await is the only thing that can bring the flow back.
            var stored = await actionService.GetAllActionsAsync();

            // The picker shows the operator's language. What it hands back is the action id
            // and the template, whose command pattern no translation touches.
            var items = ActionLocalizer.LocalizeAll(stored, _localizer.CurrentLocale)
                .Select(action => new CommandLibraryPickerItem
                {
                    ActionId = action.Id,
                    Title = action.Title,
                    Category = CommandPresentationResolver.ResolveCategoryLabel(action.Category, key => _localizer[key]),
                    CategoryKey = action.Category,
                    HasLinuxTemplate = action.LinuxCommandTemplate is not null,
                    HasWindowsTemplate = action.WindowsCommandTemplate is not null,
                    LinuxParameters = action.LinuxCommandTemplate?.Parameters?.ToList() ?? [],
                    LinuxTemplate = action.LinuxCommandTemplate,
                    WindowsParameters = action.WindowsCommandTemplate?.Parameters?.ToList() ?? [],
                    WindowsTemplate = action.WindowsCommandTemplate,
                    Presentation = CommandPresentationResolver.Resolve(action, key => _localizer[key]),
                    PlatformBadge = ResolvePlatformBadge(
                        action.WindowsCommandTemplate is not null,
                        action.LinuxCommandTemplate is not null)
                })
                .OrderBy(item => item.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Actions.Clear();
            foreach (var item in items)
            {
                Actions.Add(item);
            }

            _actionsView.Filter = FilterAction;
            _actionsView.Refresh();

            if (!string.IsNullOrWhiteSpace(_preselectedActionId))
            {
                var preselected = Actions.FirstOrDefault(item =>
                    string.Equals(item.ActionId, _preselectedActionId, StringComparison.Ordinal));
                if (preselected is not null)
                {
                    SelectedAction = preselected;
                }
                else
                {
                    ErrorMessage = _localizer["ErrorCommandLibraryPickerActionMissing"];
                }
            }

            ConfirmCommand.NotifyCanExecuteChanged();
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsNoResultsVisible));
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (SelectedAction is null)
        {
            return;
        }

        var missing = Parameters.FirstOrDefault(parameter =>
            parameter.Required && string.IsNullOrWhiteSpace(parameter.Value));
        if (missing is not null)
        {
            ErrorMessage = _localizer.Format("ErrorCommandLibraryPickerRequiredParam", missing.Label);
            OnPropertyChanged(nameof(CanConfirm));
            return;
        }

        ResultActionId = SelectedAction.ActionId;
        ResultActionTitle = SelectedAction.Title;
        ResultParams = Parameters
            .Where(parameter => !string.IsNullOrWhiteSpace(parameter.Value))
            .ToDictionary(parameter => parameter.Name, parameter => parameter.Value, StringComparer.Ordinal);
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        ResultActionId = null;
        ResultActionTitle = null;
        ResultParams = null;
        CloseRequested?.Invoke();
    }

    private string ResolvePlatformBadge(bool hasWindows, bool hasLinux)
    {
        if (hasWindows && hasLinux)
        {
            return _localizer["ToolCmdLibPlatformLabelBoth"];
        }

        return hasLinux
            ? _localizer["ToolCmdLibPlatformLabelLin"]
            : _localizer["ToolCmdLibPlatformLabelWin"];
    }

    private bool FilterAction(object item)
    {
        if (item is not CommandLibraryPickerItem action)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SearchText)
            && action.Title.IndexOf(SearchText, StringComparison.OrdinalIgnoreCase) < 0
            && action.Category.IndexOf(SearchText, StringComparison.OrdinalIgnoreCase) < 0
            && action.CategoryKey.IndexOf(SearchText, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        return PlatformFilter switch
        {
            "Linux" => action.HasLinuxTemplate,
            "Windows" => action.HasWindowsTemplate,
            "Both" => action.HasLinuxTemplate && action.HasWindowsTemplate,
            _ => true
        };
    }

    private void OnParameterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.Equals(e.PropertyName, nameof(TemplateParameterInputViewModel.Value), StringComparison.Ordinal))
        {
            return;
        }

        ErrorMessage = null;
        RegeneratePreview();
        OnPropertyChanged(nameof(CanConfirm));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private void RegeneratePreview()
    {
        var template = SelectedAction is null ? null : ActiveTemplate(SelectedAction);
        if (template is null)
        {
            GeneratedCommand = string.Empty;
            return;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var parameter in Parameters)
        {
            values[parameter.Name] = parameter.Value;
        }

        using var scope = _scopeFactory.CreateScope();
        var generator = scope.ServiceProvider.GetRequiredService<ICommandGeneratorService>();
        try
        {
            if (generator.ValidateParameters(template, values, out var errors) && errors.Count == 0)
            {
                GeneratedCommand = generator.GenerateCommand(template, values);
            }
            else
            {
                GeneratedCommand = template.CommandPattern;
            }
        }
        catch (Exception ex)
        {
            FileLogger.Warn("[CommandLibraryPicker] preview generate failed", ex);
            GeneratedCommand = template.CommandPattern;
        }
    }

    private bool HasActiveTemplate(CommandLibraryPickerItem action)
        => UsesWindowsTemplate ? action.HasWindowsTemplate : action.HasLinuxTemplate;

    private CommandTemplate? ActiveTemplate(CommandLibraryPickerItem action)
        => UsesWindowsTemplate ? action.WindowsTemplate : action.LinuxTemplate;

    private IReadOnlyList<TemplateParameter> ActiveParameters(CommandLibraryPickerItem action)
        => UsesWindowsTemplate ? action.WindowsParameters : action.LinuxParameters;

    private void ApplyParameterValues(CommandLibraryPickerItem action)
    {
        if (_existingValues is not null)
        {
            foreach (var parameter in Parameters)
            {
                if (_existingValues.TryGetValue(parameter.Name, out var existing))
                {
                    parameter.Value = existing ?? string.Empty;
                }
            }
        }

        if (_prefillContext is null)
        {
            return;
        }

        var prefills = PostConnectParameterAutoPrefiller.Prefill(
            ActiveParameters(action),
            _prefillContext,
            _existingValues);

        foreach (var parameter in Parameters)
        {
            if (_existingValues?.ContainsKey(parameter.Name) == true)
            {
                continue;
            }

            if (prefills.TryGetValue(parameter.Name, out var prefilled)
                && !string.IsNullOrEmpty(prefilled))
            {
                parameter.ApplyPrefilledValue(prefilled);
            }
        }
    }
}

public sealed record CommandLibraryPickerResult(
    string ActionId,
    string ActionTitle,
    Dictionary<string, string> Parameters);
