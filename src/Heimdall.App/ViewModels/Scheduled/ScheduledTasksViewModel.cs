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
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Security.Vault;

namespace Heimdall.App.ViewModels.Scheduled;

/// <summary>
/// View-model backing the Scheduled tab: list of persisted
/// <see cref="ScheduledTaskDto"/> entries + add/edit/delete commands +
/// ownership of the <see cref="TaskSchedulerService"/> background timer
/// that fires tasks when they become due.
/// </summary>
/// <remarks>
/// Composition: instantiated inside <see cref="MainViewModel"/>'s
/// constructor (<see cref="MainViewModel.Scheduled"/>) - no DI
/// registration. Creates its own
/// <see cref="TaskSchedulerService"/> instance in the constructor
/// (configured with <c>TasksProvider</c>, <c>TaskDueCallback</c> and
/// <c>PersistCallback</c>), populates <see cref="Tasks"/> from settings
/// via <see cref="Load"/>, and disposes the scheduler via
/// <see cref="Dispose"/> (called from <see cref="MainViewModel.Dispose"/>
/// and <c>App.OnExit</c> through the <c>StopScheduler</c> shim).
/// </remarks>
public sealed partial class ScheduledTasksViewModel : ObservableObject, IDisposable
{
    private const string FailedTaskSeparator = ", ";

    private readonly MainViewModel _main;
    private readonly LocalizationManager _localizer;
    private readonly IDialogService _dialogService;
    private readonly IConfigManager _configManager;
    private readonly TaskSchedulerService _taskScheduler;
    private readonly List<ScheduledTaskDto> _pendingRowRefreshes = [];

    // Tasks that came due behind a locked workspace, by identifier: Load replaces the objects.
    private readonly List<string> _deferredTaskIds = [];
    private bool _resumingDeferredTasks;
    private Task<bool> _lastScheduledConnect = Task.FromResult(false);
    private bool _started;
    private bool _disposed;

    /// <summary>
    /// Creates a new scheduled tasks VM and instantiates its owned
    /// <see cref="TaskSchedulerService"/> with the callbacks wired up.
    /// The scheduler is not started until <see cref="Load"/> is invoked
    /// from <see cref="MainViewModel.LoadAsync"/>.
    /// </summary>
    public ScheduledTasksViewModel(
        MainViewModel main,
        LocalizationManager localizer,
        IDialogService dialogService,
        IConfigManager configManager,
        IUiDispatcher uiDispatcher)
    {
        _main = main;
        _localizer = localizer;
        _dialogService = dialogService;
        _configManager = configManager;

        _taskScheduler = new TaskSchedulerService(uiDispatcher)
        {
            TasksProvider = () => Tasks.ToList(),
            TaskDueCallback = async task =>
            {
                _pendingRowRefreshes.Add(task);
                await OnTaskDueAsync(task);
            },
            PersistCallback = PersistAfterRunAsync
        };
    }

    // ── Observable state ─────────────────────────────────────────────

    /// <summary>Persisted scheduled-task entries - bound by the Scheduled tab DataGrid.</summary>
    [ObservableProperty]
    private ObservableCollection<ScheduledTaskDto> _tasks = new();

    /// <summary>Row currently selected in the Scheduled tab DataGrid.</summary>
    [ObservableProperty]
    private ScheduledTaskDto? _selectedTask;

    /// <summary>True when there are no scheduled tasks.</summary>
    public bool HasNoTasks => Tasks.Count == 0;

    /// <summary>
    /// Generated partial: refreshes the <see cref="HasNoTasks"/>
    /// notification whenever the task collection is replaced.
    /// </summary>
    partial void OnTasksChanged(ObservableCollection<ScheduledTaskDto> value)
    {
        OnPropertyChanged(nameof(HasNoTasks));
    }

    // ── Commands ─────────────────────────────────────────────────────

    /// <summary>
    /// Opens the scheduled-task dialog in Add mode, saves on OK, and
    /// surfaces the result in the shell status bar.
    /// </summary>
    [RelayCommand]
    private async Task AddTaskAsync(CancellationToken cancellationToken)
    {
        var vm = new ScheduledTaskDialogViewModel
        {
            DialogTitle = _localizer["ScheduledTaskDialogTitleAdd"]
        };

        await PopulateServersAsync(vm);

        var result = await _dialogService.ShowScheduledTaskDialogAsync(vm);
        if (result is null)
        {
            return;
        }

        TaskSchedulerService.ComputeNextRun(result.Task, DateTime.Now);
        Tasks.Add(result.Task);
        OnPropertyChanged(nameof(HasNoTasks));
        await SaveAsync();
        _main.StatusText = _localizer.Format("StatusScheduledTaskAdded", result.Task.ServerName);
    }

    /// <summary>
    /// Opens the scheduled-task dialog in Edit mode for
    /// <see cref="SelectedTask"/>, replaces the task in place on OK,
    /// saves, and surfaces the result in the shell status bar.
    /// </summary>
    [RelayCommand]
    private async Task EditTaskAsync(CancellationToken cancellationToken)
    {
        if (SelectedTask is null)
        {
            return;
        }

        var vm = ScheduledTaskDialogViewModel.FromDto(SelectedTask);
        vm.DialogTitle = _localizer["ScheduledTaskDialogTitleEdit"];
        await PopulateServersAsync(vm);
        vm.SelectServerById(SelectedTask.ServerId);

        var result = await _dialogService.ShowScheduledTaskDialogAsync(vm);
        if (result is null)
        {
            return;
        }

        // Replace the existing task in the collection
        var index = Tasks.IndexOf(SelectedTask);
        if (index >= 0)
        {
            TaskSchedulerService.ComputeNextRun(result.Task, DateTime.Now);
            Tasks[index] = result.Task;
            SelectedTask = result.Task;
        }

        await SaveAsync();
        _main.StatusText = _localizer.Format("StatusScheduledTaskUpdated", result.Task.ServerName);
    }

    /// <summary>
    /// Confirms and deletes the <see cref="SelectedTask"/>, persists the
    /// change, and surfaces the result in the shell status bar.
    /// </summary>
    [RelayCommand]
    private async Task DeleteTaskAsync(CancellationToken cancellationToken)
    {
        if (SelectedTask is null)
        {
            return;
        }

        var taskName = SelectedTask.ServerName;
        var confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["ConfirmDeleteScheduledTaskTitle"],
            _localizer.Format("ConfirmDeleteScheduledTaskMessage", taskName),
            "danger");

        if (!confirmed)
        {
            return;
        }

        Tasks.Remove(SelectedTask);
        OnPropertyChanged(nameof(HasNoTasks));
        await SaveAsync();
        _main.StatusText = _localizer.Format("StatusScheduledTaskDeleted", taskName);
    }

    /// <summary>
    /// Toggles the enabled state of <paramref name="task"/>, advances a missing or elapsed
    /// <see cref="ScheduledTaskDto.NextRun"/> when re-enabling, persists the change, and
    /// refreshes the grid row.
    /// </summary>
    [RelayCommand]
    private async Task SetTaskEnabledAsync(ScheduledTaskDto? task)
    {
        if (task is null)
        {
            return;
        }

        ApplyEnabled(task, !task.Enabled, DateTime.Now);
        await SaveAsync();
        RefreshTaskRows([task]);
    }

    /// <summary>
    /// Sets <see cref="ScheduledTaskDto.Enabled"/> and recomputes
    /// <see cref="ScheduledTaskDto.NextRun"/> only when the task is enabled and its next run
    /// is missing or not later than <paramref name="now"/>, so a re-enabled task skips to its
    /// next slot instead of catching up.
    /// </summary>
    internal static bool ApplyEnabled(ScheduledTaskDto task, bool enabled, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(task);

        bool changed = task.Enabled != enabled;

        // NextRun first, Enabled last: a scheduler tick between the two statements must never
        // see an enabled task that still carries a stale slot.
        if (enabled && (task.NextRun is null || task.NextRun <= now))
        {
            TaskSchedulerService.ComputeNextRun(task, now);
            changed = true;
        }

        task.Enabled = enabled;

        return changed;
    }

    // ── Public lifecycle ─────────────────────────────────────────────

    /// <summary>
    /// Populates <see cref="Tasks"/> from the given settings snapshot,
    /// recomputes <c>NextRun</c> for any enabled task that lacks it
    /// (migration path for legacy entries), and starts the scheduler
    /// timer on the first call. Subsequent calls (tab switches, config
    /// reloads) re-populate the list but do not re-start the already
    /// running timer.
    /// </summary>
    public void Load(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Tasks = new ObservableCollection<ScheduledTaskDto>(settings.ScheduledTasks);

        // Compute NextRun for any tasks that lack it (e.g., migrated from old format)
        var now = DateTime.Now;
        foreach (var task in Tasks)
        {
            if (task.NextRun is null && task.Enabled)
            {
                TaskSchedulerService.ComputeNextRun(task, now);
            }
        }

        if (!_started)
        {
            _taskScheduler.Start();
            _started = true;
        }
    }

    // ── Private helpers ──────────────────────────────────────────────

    /// <summary>
    /// Populates the server-options list on the given dialog VM from the
    /// current server inventory (loaded fresh from disk to pick up any
    /// external edits).
    /// </summary>
    private async Task PopulateServersAsync(ScheduledTaskDialogViewModel vm)
    {
        var servers = await _main.ServerList.ProfileLookup.GetAllAsync();
        var options = servers
            .OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(s => new ServerOption(
                s.Id,
                s.DisplayName,
                $"{s.DisplayName} ({s.ConnectionType})",
                s.ConnectionType ?? "SSH"))
            .ToList();

        vm.AvailableServers = new ObservableCollection<ServerOption>(options);
    }

    /// <summary>
    /// Persists the current <see cref="Tasks"/> collection back to
    /// <see cref="AppSettings.ScheduledTasks"/>.
    /// </summary>
    private Task SaveAsync() => PersistTasksAsync(_configManager, [.. Tasks]);

    /// <summary>
    /// Persists updated run timestamps after the scheduler triggers tasks and refreshes the
    /// affected rows in the grid while keeping the current selection intact.
    /// </summary>
    private async Task PersistAfterRunAsync()
    {
        await SaveAsync();

        if (_pendingRowRefreshes.Count == 0)
        {
            return;
        }

        ScheduledTaskDto[] ran = [.. _pendingRowRefreshes];
        _pendingRowRefreshes.Clear();
        RefreshTaskRows(ran);
    }

    private void RefreshTaskRows(IEnumerable<ScheduledTaskDto> tasks)
    {
        ScheduledTaskDto? selected = SelectedTask;
        foreach (ScheduledTaskDto task in tasks)
        {
            int index = Tasks.IndexOf(task);
            if (index >= 0)
            {
                Tasks[index] = task;
            }
        }

        if (selected is not null && Tasks.Contains(selected))
        {
            SelectedTask = selected;
        }
    }

    /// <summary>
    /// Writes the task list and nothing else. A whole-object save of a snapshot loaded a moment
    /// earlier would put back whatever another writer removed in between, such as a revoked
    /// RDP certificate.
    /// </summary>
    internal static Task PersistTasksAsync(IConfigManager configManager, IReadOnlyList<ScheduledTaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(tasks);

        List<ScheduledTaskDto> snapshot = [.. tasks];
        return configManager.MergeSettingAsync(settings => settings.ScheduledTasks = snapshot);
    }

    /// <summary>
    /// Called by <see cref="TaskSchedulerService"/> when a scheduled
    /// task is due. Resolves the target server (by Id first, then by
    /// display-name fallback) and triggers the standard connection flow.
    /// </summary>
    private async Task OnTaskDueAsync(ScheduledTaskDto task)
    {
        // Behind a locked workspace the saved secrets cannot be read: the task waits for the
        // unlock, as a reconnect does.
        if (VaultReconnectPolicy.ShouldDeferReconnect(_main.IsWorkspaceLocked))
        {
            DeferWhileLocked(task);
            return;
        }

        FileLogger.Info(
            $"Executing scheduled {LogIdentity.ScheduledTask(task.Id, task.ServerId)} (type={task.ConnectionType}).");

        _main.StatusText = _localizer.Format(
            "StatusScheduledTaskTriggered", task.ServerName, task.ConnectionType);

        // The rule lives in ScheduledTaskServerResolver, where it can be run by a test. It used
        // to fall back to the first profile with a matching DISPLAY NAME whenever the identifier
        // failed to resolve - and display names are not unique, so a task whose profile had been
        // deleted or re-identified opened a session on a different machine, unattended.
        // AllServers, not Servers: the latter is the sidebar's FILTERED view, and a task asks a
        // question about the inventory, not about what the user is currently looking at. Reading
        // the filtered view meant a filter could hide the profile a task names - after which the
        // name rule found a different profile of that name among the visible ones and connected
        // to it, which is the outcome the rule exists to prevent.
        var server = ScheduledTaskServerResolver.Resolve(
            task.ServerId,
            task.ServerName,
            _main.ServerList.AllServers,
            s => s.Id,
            s => s.DisplayName,
            out ScheduledTaskResolution resolution);

        // The tree lists the shared sessions of the loaded sources, so the identifier and the name
        // rules above already reach them. A task that runs before the tree is loaded, or names a
        // session of a source reloaded since, still finds it by identifier through the lookup.
        if (server is null
            && !string.IsNullOrEmpty(task.ServerId)
            && await _main.ServerList.FindSharedServerItemAsync(task.ServerId) is { } shared)
        {
            server = shared;
        }

        if (server is null)
        {
            // The reason comes from the resolver rather than being guessed here. There are three
            // ways to answer nothing and they need three different sentences: the first version of
            // this line told every user their profile had been deleted, including the ones whose
            // two same-named profiles were both still in the inventory.
            string diagnosis = resolution switch
            {
                ScheduledTaskResolution.IdentifierNotFound =>
                    "no profile carries that identifier - it was deleted or re-identified, and "
                    + "another profile of the same name is NOT assumed to be its replacement",
                ScheduledTaskResolution.NameAmbiguous =>
                    "this task records no profile identifier and several profiles carry that "
                    + "name, so which one it means cannot be established",
                _ =>
                    "this task records no profile identifier and no profile carries that name",
            };

            FileLogger.Warn(
                $"Scheduled {LogIdentity.ScheduledTask(task.Id, task.ServerId)} connected nothing: "
                + $"{diagnosis}. Re-point the task at the profile you mean.");
            _main.StatusText = _localizer.Format("ErrorScheduledTaskServerNotFound", task.ServerName);
            return;
        }

        _ = RunScheduledConnectAsync(task, server);
    }

    private void DeferWhileLocked(ScheduledTaskDto task)
    {
        if (!_deferredTaskIds.Contains(task.Id))
        {
            _deferredTaskIds.Add(task.Id);
            FileLogger.Info(
                $"Scheduled {LogIdentity.ScheduledTask(task.Id, task.ServerId)} deferred: vault workspace locked.");
        }
    }

    /// <summary>
    /// Runs, one after the other so that Windows Hello asks once at a time, the tasks that came due
    /// while the workspace was locked. A task disabled or deleted meanwhile is dropped.
    /// </summary>
    internal async Task ResumeTasksDeferredWhileLockedAsync()
    {
        if (_resumingDeferredTasks)
        {
            return;
        }

        _resumingDeferredTasks = true;
        try
        {
            int ran = 0;
            List<string> failed = [];
            while (_deferredTaskIds.Count > 0
                && !VaultReconnectPolicy.ShouldDeferReconnect(_main.IsWorkspaceLocked))
            {
                string id = _deferredTaskIds[0];
                _deferredTaskIds.RemoveAt(0);
                if (Tasks.FirstOrDefault(t => t.Id == id) is { Enabled: true } task)
                {
                    if (!await RunDeferredTaskAsync(task))
                    {
                        failed.Add(task.ServerName);
                    }

                    ran++;
                }
            }

            if (ran > 0 && failed.Count == 0)
            {
                _main.StatusText = _localizer.FormatCount(
                    ran,
                    "StatusScheduledTasksResumedOne",
                    "StatusScheduledTasksResumed",
                    ran);
            }
            else if (ran > 1)
            {
                // Each task's lines overwrite those of the one before, so the failures are named
                // again at the end. A task that ran alone keeps its own line, which says why.
                _main.StatusText = _localizer.Format(
                    "StatusScheduledTasksResumedWithFailures",
                    ran,
                    string.Join(FailedTaskSeparator, failed));
            }
        }
        finally
        {
            _resumingDeferredTasks = false;
        }
    }

    // True when the task's connection went through.
    private async Task<bool> RunDeferredTaskAsync(ScheduledTaskDto task)
    {
        try
        {
            // The scheduler stamped the due time; the list must say when the task really ran.
            task.LastRun = DateTime.Now;
            RefreshTaskRows([task]);

            _lastScheduledConnect = Task.FromResult(false);
            await OnTaskDueAsync(task);
            Task<bool> connect = _lastScheduledConnect;

            await SaveAsync();
            return await connect;
        }
        catch (Exception ex)
        {
            FileLogger.Error(
                $"Scheduled {LogIdentity.ScheduledTask(task.Id, task.ServerId)} could not run after the unlock",
                ex);
            _main.StatusText = _localizer.Format("ErrorScheduledTaskFailed", ex.Message);
            return false;
        }
    }

    private Task RunScheduledConnectAsync(ScheduledTaskDto task, ServerItemViewModel server)
        => _lastScheduledConnect = ConnectScheduledTaskAsync(task, server);

    private async Task<bool> ConnectScheduledTaskAsync(ScheduledTaskDto task, ServerItemViewModel server)
    {
        try
        {
            // Nobody may be in front of the screen: a failed tab and a status line, never a modal.
            return await _main.ServerList.ConnectAlongsideAsync(server, ConnectFailureReport.FailedTabOnly);
        }
        catch (Exception ex)
        {
            FileLogger.Error(
                $"Scheduled {LogIdentity.ScheduledTask(task.Id, task.ServerId)} connection failed", ex);
            _main.StatusText = _localizer.Format("ErrorScheduledTaskFailed", ex.Message);
            return false;
        }
    }

    // ── IDisposable ──────────────────────────────────────────────────

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _taskScheduler.Stop();
        _taskScheduler.Dispose();
    }
}
