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

using System.Diagnostics;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Codecs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.App.ViewModels;

public partial class ServerListViewModel
{
    public bool ShouldOpenBulkContextMenu(ServerItemViewModel? target) =>
        IsWithinMultiSelection(target);

    /// <summary>
    /// Reports whether a plain press on a row must leave the selection untouched until the button
    /// comes back up.
    /// </summary>
    /// <param name="target">The session under the pointer, or null for a non-session row.</param>
    /// <returns><see langword="true"/> when the press must not narrow the selection.</returns>
    public bool ShouldDeferSingleSelection(ServerItemViewModel? target) =>
        IsWithinMultiSelection(target);

    /// <summary>
    /// Resolves the sessions a drag started on <paramref name="source"/> carries.
    /// </summary>
    /// <param name="source">The session the pointer went down on.</param>
    /// <returns>The whole selection when the drag starts inside it, otherwise the source alone.</returns>
    public IReadOnlyList<ServerItemViewModel> ResolveDragSelection(ServerItemViewModel source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return IsWithinMultiSelection(source)
            ? SelectedItems.ToList()
            : [source];
    }

    /// <summary>
    /// The one question behind three gestures: does this row belong to a selection of more than one
    /// session?
    /// </summary>
    /// <remarks>
    /// The right-click menu, the deferred left press and the drag payload all turn on it, and they
    /// have to agree: a gesture that lands inside a multi-selection acts on the whole of it, so
    /// none of the three may shrink the selection before the other two have read it.
    /// </remarks>
    private bool IsWithinMultiSelection(ServerItemViewModel? target) =>
        target is not null
        && SelectionCount > 1
        && SelectedItems.Contains(target);

    public BulkSelectionContext? CreateBulkSelectionContext()
    {
        if (SelectionCount <= 1)
        {
            return null;
        }

        var snapshot = SelectedItems.ToList();
        return snapshot.Count <= 1
            ? null
            : new BulkSelectionContext(snapshot, SelectedServer);
    }

    public IReadOnlyList<GroupTarget> GetBulkGroupTargets(
        IReadOnlyList<ServerItemViewModel> selectedItems,
        bool includeNoGroup)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);

        var targets = new List<GroupTarget>();
        var seenGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (includeNoGroup)
        {
            targets.Add(new GroupTarget(
                string.Empty,
                _localizer["TreeNodeNoGroup"],
                IsVirtualGroup: true));
            seenGroups.Add(string.Empty);
        }

        // One pass over every folder. This used to iterate the distinct projects of the selection
        // and union their folders, so a bulk move offered a different set of folders depending on
        // what happened to be selected, with nothing on screen explaining the difference. Project
        // is gone and that narrowing goes with it.
        foreach (var group in GetGroupTargets(includeNoGroup: false))
        {
            var normalizedGroup = NormalizeGroupForPersistence(group.GroupName) ?? string.Empty;
            if (!seenGroups.Add(normalizedGroup))
            {
                continue;
            }

            targets.Add(group);
        }

        return targets;
    }

    public bool IsBulkMoveTargetEnabled(
        IReadOnlyList<ServerItemViewModel> selectedItems,
        string? targetGroup)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);

        var normalizedTarget = NormalizeGroupForPersistence(targetGroup);
        return selectedItems.Any(item => !string.Equals(
            NormalizeGroupForPersistence(item.Group),
            normalizedTarget,
            StringComparison.OrdinalIgnoreCase));
    }

    public bool IsBulkMoveProjectTargetEnabled(
        IReadOnlyList<ServerItemViewModel> selectedItems,
        string? targetProjectId)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);

        var normalizedTarget = NormalizeProjectForSelection(targetProjectId);
        return selectedItems.Any(item => !string.Equals(
            NormalizeProjectForSelection(item.ProjectId),
            normalizedTarget,
            StringComparison.Ordinal));
    }

    public int GetBulkConnectTargetCount(IReadOnlyList<ServerItemViewModel> selectedItems)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);

        return NormalizeSelection(selectedItems)
            .Count(item => !IsToolEntry(item) && !_connectingServerIds.Contains(item.Id));
    }

    public int GetBulkUsernameTargetCount(IReadOnlyList<ServerItemViewModel> selectedItems)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);

        return NormalizeSelection(selectedItems)
            .Count(item => SupportsBulkUsername(item.ConnectionType));
    }

    public int GetBulkPasswordTargetCount(IReadOnlyList<ServerItemViewModel> selectedItems)
    {
        ArgumentNullException.ThrowIfNull(selectedItems);

        return NormalizeSelection(selectedItems)
            .Count(CanBulkEditPasswordTarget);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private async Task DeleteSelectedAsync(CancellationToken cancellationToken)
    {
        var selectedItems = SelectedItems.ToList();
        if (selectedItems.Count <= 1)
        {
            return;
        }

        if (!EnsureNoSharedRows(selectedItems))
        {
            return;
        }

        var message = BuildBulkDeleteConfirmationMessage(selectedItems);
        var confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["DialogTitleDeleteSelectedItems"],
            message,
            "danger",
            _localizer["BtnDelete"],
            _localizer["BtnCancel"]);

        if (!confirmed)
        {
            return;
        }

        await DeleteServersCoreAsync(selectedItems, cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanMoveSelectedToGroup))]
    private async Task MoveSelectedToGroupAsync(BulkMoveToGroupRequest? request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return;
        }

        var selectedItems = SelectedItems.ToList();
        if (selectedItems.Count <= 1)
        {
            return;
        }

        if (!EnsureNoSharedRows(selectedItems))
        {
            return;
        }

        await MoveServersToGroupCoreAsync(selectedItems, request.GroupName, cancellationToken);
    }

    /// <summary>
    /// Moves an explicit set of sessions to one folder through the same single transaction the
    /// bulk menu uses, and reports how many of them actually changed folder.
    /// </summary>
    /// <param name="servers">The sessions to move; those already in the target are left alone.</param>
    /// <param name="targetGroup">Destination folder path, null or whitespace for the root.</param>
    /// <param name="cancellationToken">Cancels before the mutation is built.</param>
    /// <returns>The number of sessions moved, or zero when nothing was written.</returns>
    public async Task<int> MoveServersToGroupAsync(
        IReadOnlyList<ServerItemViewModel> servers,
        string? targetGroup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(servers);
        if (!EnsureNoSharedRows(servers))
        {
            return 0;
        }

        if (IsSharedFolderKey(targetGroup))
        {
            ReportSharedFolderReadOnly();
            return 0;
        }

        // Counted here from the same predicate the core filters on, rather than from the size of
        // the request: dragging eight rows into the folder three of them already sit in moves five.
        var normalizedTarget = NormalizeGroupForPersistence(targetGroup);
        int candidateCount = NormalizeSelection(servers)
            .Count(server => IsGroupMoveCandidate(server, normalizedTarget));
        if (candidateCount == 0)
        {
            return 0;
        }

        bool moved = await MoveServersToGroupCoreAsync(servers, targetGroup, cancellationToken);
        return moved ? candidateCount : 0;
    }

    /// <summary>
    /// Whether moving <paramref name="server"/> to a folder would change anything.
    /// </summary>
    private static bool IsGroupMoveCandidate(ServerItemViewModel server, string? normalizedTarget) =>
        !string.Equals(
            NormalizeGroupForPersistence(server.Group),
            normalizedTarget,
            StringComparison.OrdinalIgnoreCase);

    [RelayCommand(CanExecute = nameof(CanMoveSelectedToProject))]
    private async Task MoveSelectedToProjectAsync(BulkMoveToProjectRequest? request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return;
        }

        var selectedItems = SelectedItems.ToList();
        if (selectedItems.Count <= 1)
        {
            return;
        }

        if (!EnsureNoSharedRows(selectedItems))
        {
            return;
        }

        var movedCount = await MoveServersToProjectCoreAsync(selectedItems, request.ProjectId, cancellationToken);
        if (movedCount <= 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(request.ProjectId))
        {
            StatusMessageRequested?.Invoke(
                _localizer.FormatCount(movedCount, "StatusBulkMovedToNoProjectOne", "StatusBulkMovedToNoProject", movedCount));
            return;
        }

        var targetProjectName = _projectTargets
            .FirstOrDefault(project => string.Equals(project.Id, request.ProjectId, StringComparison.Ordinal))
            ?.Name ?? request.ProjectId;

        StatusMessageRequested?.Invoke(
            _localizer.FormatCount(
                movedCount,
                "StatusBulkMovedToProjectOne",
                "StatusBulkMovedToProject",
                movedCount,
                targetProjectName));
    }

    [RelayCommand(CanExecute = nameof(CanDuplicateSelected))]
    private async Task DuplicateSelectedAsync(CancellationToken cancellationToken)
    {
        var selectedItems = SelectedItems.ToList();
        if (selectedItems.Count <= 1)
        {
            return;
        }

        if (!EnsureNoSharedRows(selectedItems))
        {
            return;
        }

        var clones = await DuplicateServersCoreAsync(selectedItems, cancellationToken);
        if (clones.Count == 0)
        {
            return;
        }

        StatusMessageRequested?.Invoke(
            _localizer.FormatCount(clones.Count, "StatusBulkDuplicatedOne", "StatusBulkDuplicated", clones.Count));
    }

    [RelayCommand(CanExecute = nameof(CanBulkEditPort))]
    private async Task BulkEditPortAsync(
        IReadOnlyList<ServerItemViewModel>? selection,
        CancellationToken cancellationToken)
    {
        var selectedItems = NormalizeSelection(selection ?? SelectedItems.ToList());
        if (selectedItems.Count <= 1)
        {
            return;
        }

        if (!EnsureNoSharedRows(selectedItems))
        {
            return;
        }

        var distinctPorts = selectedItems
            .Select(GetEditablePort)
            .Distinct()
            .Take(2)
            .ToList();
        int? initialPort = distinctPorts.Count == 1 ? distinctPorts[0] : null;

        var result = await _dialogService.ShowBulkEditPortAsync(
            selectedItems.Count,
            initialPort,
            cancellationToken);

        if (result is null)
        {
            return;
        }

        await EditPortServersCoreAsync(selectedItems, result.Value, cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanBulkEditUsername))]
    private async Task BulkEditUsernameAsync(
        IReadOnlyList<ServerItemViewModel>? selection,
        CancellationToken cancellationToken)
    {
        var selectedItems = NormalizeSelection(selection ?? SelectedItems.ToList());
        if (selectedItems.Count <= 1)
        {
            return;
        }

        if (!EnsureNoSharedRows(selectedItems))
        {
            return;
        }

        var eligibleItems = selectedItems
            .Where(server => SupportsBulkUsername(server.ConnectionType))
            .ToList();
        if (eligibleItems.Count == 0)
        {
            Core.Logging.FileLogger.Info(
                $"BulkEditUsernameAsync skipped {selectedItems.Count} ineligible item(s).");
            return;
        }

        var distinctUsernames = eligibleItems
            .Select(server => server.Username ?? string.Empty)
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .ToList();
        var initialUsername = distinctUsernames.Count == 1 ? distinctUsernames[0] : null;

        var result = await _dialogService.ShowBulkEditUsernameAsync(
            eligibleItems.Count,
            initialUsername,
            cancellationToken);

        if (result is null)
        {
            return;
        }

        await EditUsernameServersCoreAsync(selectedItems, result, cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanBulkEditPassword))]
    private async Task BulkEditPasswordAsync(
        IReadOnlyList<ServerItemViewModel>? selection,
        CancellationToken cancellationToken)
    {
        var selectedItems = NormalizeSelection(selection ?? SelectedItems.ToList());
        if (selectedItems.Count <= 1)
        {
            return;
        }

        if (!EnsureNoSharedRows(selectedItems))
        {
            return;
        }

        int eligibleCount = selectedItems.Count(CanBulkEditPasswordTarget);
        int skippedWinRmUsernameCount = selectedItems.Count(server =>
            string.Equals(server.ConnectionType, "WINRM", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(server.Username));
        if (eligibleCount == 0)
        {
            Core.Logging.FileLogger.Info(
                $"BulkEditPasswordAsync skipped {selectedItems.Count} ineligible item(s).");
            if (skippedWinRmUsernameCount > 0)
            {
                StatusMessageRequested?.Invoke(DescribeWinRmPasswordSkips(skippedWinRmUsernameCount));
            }

            return;
        }

        var result = await _dialogService.ShowBulkEditPasswordAsync(
            eligibleCount,
            cancellationToken);

        if (result is null)
        {
            return;
        }

        await EditPasswordServersCoreAsync(selectedItems, result, cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanBulkEditGateway))]
    private async Task BulkEditGatewayAsync(
        IReadOnlyList<ServerItemViewModel>? selection,
        CancellationToken cancellationToken)
    {
        var selectedItems = NormalizeSelection(selection ?? SelectedItems.ToList());
        if (selectedItems.Count <= 1)
        {
            return;
        }

        if (!EnsureNoSharedRows(selectedItems))
        {
            return;
        }

        AppSettings settings = await _configManager.LoadSettingsAsync();
        cancellationToken.ThrowIfCancellationRequested();
        SshGatewayDto[] canonicalGateways = settings.SshGateways
            .Where(gateway => !string.IsNullOrWhiteSpace(gateway.Id))
            .GroupBy(gateway => gateway.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .ToArray();
        GatewayOption[] gatewayOptions = BuildGatewayOptions(canonicalGateways)
            .OrderBy(option => option.DisplayText, DisplayNameOrdering.Comparer)
            .ToArray();

        ServerBulkEditGatewayResult? result = await _dialogService.ShowBulkEditGatewayAsync(
            selectedItems.Count,
            gatewayOptions,
            cancellationToken);
        if (result is null)
        {
            return;
        }

        string[] selectedIds = selectedItems
            .Select(server => server.Id)
            .ToArray();
        await UpdateGatewayAssignmentsAsync(selectedIds, result, cancellationToken);
    }

    [RelayCommand]
    private async Task ConnectSelectedAsync(CancellationToken cancellationToken)
    {
        var selectedItems = SelectedItems.ToList();
        if (selectedItems.Count <= 1)
        {
            return;
        }

        var plan = await PrepareBulkConnectPlanAsync(selectedItems, cancellationToken);
        if (plan.Refused)
        {
            // The gate has already told the user why. Saying "nothing to connect" on top of that
            // would name the wrong reason.
            return;
        }

        if (plan.ConnectableCount <= 0)
        {
            StatusMessageRequested?.Invoke(ComposeNothingToConnectStatus(plan.Skips));
            return;
        }

        var confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["ConfirmConnectAllTitle"],
            ComposeConnectAllMessage(plan.ConnectableCount));
        if (!confirmed)
        {
            return;
        }

        await ConnectServersBulkCoreAsync(plan, cancellationToken);
    }

    private bool CanDeleteSelected() => SelectionCount > 1 && !SelectionHasShared;

    private bool CanMoveSelectedToGroup() => SelectionCount > 1 && !SelectionHasShared;

    private bool CanMoveSelectedToProject() => SelectionCount > 1 && !SelectionHasShared;

    private bool CanDuplicateSelected() => SelectionCount > 1 && !SelectionHasShared;

    private bool CanBulkEditPort() => SelectionCount > 1 && !SelectionHasShared;

    private bool CanBulkEditUsername() => SelectionCount > 1 && !SelectionHasShared;

    private bool CanBulkEditPassword() => SelectionCount > 1 && !SelectionHasShared;

    private bool CanBulkEditGateway() => SelectionCount > 1 && !SelectionHasShared;

    public async Task ConnectServersBulkCoreAsync(
        IReadOnlyList<ServerItemViewModel> serversToConnect,
        CancellationToken cancellationToken = default)
    {
        // The Windows Hello gate is applied inside plan preparation, which is the one place every
        // bulk connect passes through. The shared grace window prevents a second prompt if a recent
        // verification, from single-connect or another batch, already succeeded.
        var plan = await PrepareBulkConnectPlanAsync(serversToConnect, cancellationToken);
        await ConnectServersBulkCoreAsync(plan, cancellationToken);
    }

    private async Task<IReadOnlyList<ServerItemViewModel>> DuplicateServersCoreAsync(
        IReadOnlyList<ServerItemViewModel> serversToDuplicate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serversToDuplicate);
        cancellationToken.ThrowIfCancellationRequested();

        var selectedServers = NormalizeMutableSelection(serversToDuplicate);
        if (selectedServers.Count == 0)
        {
            return [];
        }

        var ids = selectedServers
            .Select(server => server.Id)
            .ToHashSet(StringComparer.Ordinal);
        var cloneIds = new List<string>(selectedServers.Count);

        await ExecutePersistedBulkMutationAsync(BuildPlan, cancellationToken);

        if (cloneIds.Count == 0)
        {
            return [];
        }

        var cloneViewModels = cloneIds
            .Select(id => _allServers.FirstOrDefault(server => string.Equals(server.Id, id, StringComparison.Ordinal)))
            .OfType<ServerItemViewModel>()
            .ToList();

        Core.Logging.FileLogger.Info(
            $"DuplicateServersCoreAsync duplicated {cloneViewModels.Count} item(s) in a single transaction.");

        return cloneViewModels;

        BulkMutationPlan? BuildPlan(List<ServerProfileDto> serverDtos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dtoMap = serverDtos
                .Where(dto => ids.Contains(dto.Id))
                .ToDictionary(dto => dto.Id, StringComparer.Ordinal);

            if (dtoMap.Count != ids.Count)
            {
                Core.Logging.FileLogger.Warn(
                    $"DuplicateServersCoreAsync aborted because {ids.Count - dtoMap.Count} selected DTO(s) were missing.");
                return null;
            }

            var existingNames = _allServers
                .Select(server => server.DisplayName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var clones = new List<ServerProfileDto>(selectedServers.Count);
            foreach (var server in selectedServers)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var sourceDto = dtoMap[server.Id];

                // A duplicate has to behave like what it was duplicated from. The JSON round-trip
                // this replaced did not: the presence flags are not serialized, so the copy came
                // back claiming fields the source never declared, which turned off the legacy SSH
                // credential mapping and skipped the legacy RDP resolution migration.
                ServerProfileDto clone = sourceDto.CloneFaithfully();

                clone.Id = Guid.NewGuid().ToString();
                clone.DisplayName = GenerateUniqueDisplayName(sourceDto.DisplayName, existingNames);
                clone.RdpPasswordEncrypted = null;
                clones.Add(clone);
                cloneIds.Add(clone.Id);
            }

            if (clones.Count == 0)
            {
                return null;
            }

            serverDtos.AddRange(clones);

            return new BulkMutationPlan(
                Array.Empty<ServerItemViewModel>(),
                Array.Empty<(ServerItemViewModel OldVm, ServerProfileDto NewDto)>(),
                clones,
                cloneIds.ToArray(),
                cloneIds[^1],
                cloneIds[^1],
                null,
                null);
        }
    }

    private async Task EditPortServersCoreAsync(
        IReadOnlyList<ServerItemViewModel> sources,
        int newPort,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        cancellationToken.ThrowIfCancellationRequested();

        var selectedServers = NormalizeMutableSelection(sources);
        if (selectedServers.Count == 0)
        {
            return;
        }

        var dirtyServers = selectedServers
            .Where(server => GetEditablePort(server) != newPort)
            .ToList();

        if (dirtyServers.Count == 0)
        {
            StatusMessageRequested?.Invoke(_localizer["StatusBulkPortNoOp"]);
            return;
        }

        var selectedIds = selectedServers
            .Select(server => server.Id)
            .ToArray();
        var primarySelectionId = SelectedServer is not null
            && selectedServers.Any(server => string.Equals(server.Id, SelectedServer.Id, StringComparison.Ordinal))
                ? SelectedServer.Id
                : selectedServers[^1].Id;
        var ids = dirtyServers
            .Select(server => server.Id)
            .ToHashSet(StringComparer.Ordinal);
        var updatedCount = 0;

        await ExecutePersistedBulkMutationAsync(BuildPlan, cancellationToken);

        if (updatedCount > 0)
        {
            Core.Logging.FileLogger.Info(
                $"EditPortServersCoreAsync updated port to {newPort} for {updatedCount} item(s) in a single transaction.");
        }

        BulkMutationPlan? BuildPlan(List<ServerProfileDto> serverDtos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dtoMap = serverDtos
                .Where(dto => ids.Contains(dto.Id))
                .ToDictionary(dto => dto.Id, StringComparer.Ordinal);

            if (dtoMap.Count != ids.Count)
            {
                Core.Logging.FileLogger.Warn(
                    $"EditPortServersCoreAsync aborted because {ids.Count - dtoMap.Count} selected DTO(s) were missing.");
                return null;
            }

            foreach (var server in dirtyServers)
            {
                SetEditablePort(dtoMap[server.Id], newPort);
            }

            updatedCount = dirtyServers.Count;

            return new BulkMutationPlan(
                Array.Empty<ServerItemViewModel>(),
                dirtyServers
                    .Select(server => (OldVm: server, NewDto: dtoMap[server.Id]))
                    .ToArray(),
                Array.Empty<ServerProfileDto>(),
                selectedIds,
                primarySelectionId,
                null,
                _localizer.SelectCountKey(updatedCount, "StatusBulkPortUpdatedOne", "StatusBulkPortUpdated"),
                [updatedCount]);
        }
    }

    private async Task EditUsernameServersCoreAsync(
        IReadOnlyList<ServerItemViewModel> sources,
        string newUsername,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentException.ThrowIfNullOrEmpty(newUsername);
        cancellationToken.ThrowIfCancellationRequested();

        var selectedServers = NormalizeMutableSelection(sources);
        if (selectedServers.Count == 0)
        {
            return;
        }

        var eligibleServers = selectedServers
            .Where(server => SupportsBulkUsername(server.ConnectionType))
            .ToList();
        var skippedCount = selectedServers.Count - eligibleServers.Count;
        if (skippedCount > 0)
        {
            Core.Logging.FileLogger.Info(
                $"EditUsernameServersCoreAsync skipped {skippedCount} ineligible item(s).");
        }

        var dirtyServers = eligibleServers
            .Where(server => !string.Equals(server.Username, newUsername, StringComparison.Ordinal))
            .ToList();

        if (dirtyServers.Count == 0)
        {
            StatusMessageRequested?.Invoke(_localizer["StatusBulkUsernameNoOp"]);
            return;
        }

        var selectedIds = selectedServers
            .Select(server => server.Id)
            .ToArray();
        var primarySelectionId = SelectedServer is not null
            && selectedServers.Any(server => string.Equals(server.Id, SelectedServer.Id, StringComparison.Ordinal))
                ? SelectedServer.Id
                : selectedServers[^1].Id;
        var ids = dirtyServers
            .Select(server => server.Id)
            .ToHashSet(StringComparer.Ordinal);
        var updatedCount = 0;

        await ExecutePersistedBulkMutationAsync(BuildPlan, cancellationToken);

        if (updatedCount > 0)
        {
            Core.Logging.FileLogger.Info(
                $"EditUsernameServersCoreAsync updated username for {updatedCount} item(s) in a single transaction.");
        }

        BulkMutationPlan? BuildPlan(List<ServerProfileDto> serverDtos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dtoMap = serverDtos
                .Where(dto => ids.Contains(dto.Id))
                .ToDictionary(dto => dto.Id, StringComparer.Ordinal);

            if (dtoMap.Count != ids.Count)
            {
                Core.Logging.FileLogger.Warn(
                    $"EditUsernameServersCoreAsync aborted because {ids.Count - dtoMap.Count} selected DTO(s) were missing.");
                return null;
            }

            var updatedServers = new List<ServerItemViewModel>(dirtyServers.Count);
            foreach (var server in dirtyServers)
            {
                if (TrySetEditableUsername(dtoMap[server.Id], newUsername))
                {
                    updatedServers.Add(server);
                }
            }

            updatedCount = updatedServers.Count;

            return new BulkMutationPlan(
                Array.Empty<ServerItemViewModel>(),
                updatedServers
                    .Select(server => (OldVm: server, NewDto: dtoMap[server.Id]))
                    .ToArray(),
                Array.Empty<ServerProfileDto>(),
                selectedIds,
                primarySelectionId,
                null,
                _localizer.SelectCountKey(updatedCount, "StatusBulkUsernameUpdatedOne", "StatusBulkUsernameUpdated"),
                [updatedCount]);
        }
    }

    private async Task EditPasswordServersCoreAsync(
        IReadOnlyList<ServerItemViewModel> sources,
        string newPlaintextPassword,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentException.ThrowIfNullOrEmpty(newPlaintextPassword);
        cancellationToken.ThrowIfCancellationRequested();

        var selectedServers = NormalizeMutableSelection(sources);
        if (selectedServers.Count == 0)
        {
            return;
        }

        var eligibleServers = selectedServers
            .Where(server => SupportsBulkPassword(server.ConnectionType))
            .ToList();
        var skippedCount = selectedServers.Count - eligibleServers.Count;
        if (skippedCount > 0)
        {
            Core.Logging.FileLogger.Info(
                $"EditPasswordServersCoreAsync skipped {skippedCount} ineligible item(s).");
        }

        if (eligibleServers.Count == 0)
        {
            return;
        }

        var encryptedPassword = Core.Security.CredentialProtector.Protect(newPlaintextPassword);

        var selectedIds = selectedServers
            .Select(server => server.Id)
            .ToArray();
        var primarySelectionId = SelectedServer is not null
            && selectedServers.Any(server => string.Equals(server.Id, SelectedServer.Id, StringComparison.Ordinal))
                ? SelectedServer.Id
                : selectedServers[^1].Id;
        var ids = eligibleServers
            .Select(server => server.Id)
            .ToHashSet(StringComparer.Ordinal);
        var updatedCount = 0;
        int skippedWinRmUsernameCount = 0;

        await ExecutePersistedBulkMutationAsync(BuildPlan, cancellationToken);

        if (updatedCount > 0)
        {
            Core.Logging.FileLogger.Info(
                $"EditPasswordServersCoreAsync updated password for {updatedCount} item(s) in a single transaction.");
        }

        BulkMutationPlan? BuildPlan(List<ServerProfileDto> serverDtos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dtoMap = serverDtos
                .Where(dto => ids.Contains(dto.Id))
                .ToDictionary(dto => dto.Id, StringComparer.Ordinal);

            if (dtoMap.Count != ids.Count)
            {
                Core.Logging.FileLogger.Warn(
                    $"EditPasswordServersCoreAsync aborted because {ids.Count - dtoMap.Count} selected DTO(s) were missing.");
                return null;
            }

            var updatedServers = new List<ServerItemViewModel>(eligibleServers.Count);
            foreach (var server in eligibleServers)
            {
                ServerProfileDto dto = dtoMap[server.Id];
                if (string.Equals(dto.ConnectionType, "WINRM", StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrWhiteSpace(dto.WinRmUsername))
                {
                    skippedWinRmUsernameCount++;
                    continue;
                }

                if (TrySetEditablePassword(dto, encryptedPassword))
                {
                    updatedServers.Add(server);
                }
            }

            updatedCount = updatedServers.Count;

            return new BulkMutationPlan(
                Array.Empty<ServerItemViewModel>(),
                updatedServers
                    .Select(server => (OldVm: server, NewDto: dtoMap[server.Id]))
                    .ToArray(),
                Array.Empty<ServerProfileDto>(),
                selectedIds,
                primarySelectionId,
                null,
                skippedWinRmUsernameCount > 0
                    ? "StatusBulkPasswordUpdatedWithWinRmSkipped"
                    : _localizer.SelectCountKey(updatedCount, "StatusBulkPasswordUpdatedOne", "StatusBulkPasswordUpdated"),
                skippedWinRmUsernameCount > 0
                    ?
                    [
                        _localizer.FormatCount(
                            updatedCount,
                            "StatusBulkPasswordUpdatedOne",
                            "StatusBulkPasswordUpdated",
                            updatedCount),
                        DescribeWinRmPasswordSkips(skippedWinRmUsernameCount),
                    ]
                    : [updatedCount]);
        }
    }

    /// <summary>The sentence naming the WinRM profiles a bulk password edit left alone.</summary>
    private string DescribeWinRmPasswordSkips(int skipped) =>
        _localizer.FormatCount(skipped, "StatusBulkPasswordWinRmSkippedOne", "StatusBulkPasswordWinRmSkipped", skipped);

    private string BuildBulkDeleteConfirmationMessage(IReadOnlyList<ServerItemViewModel> selectedItems)
    {
        if (selectedItems.Count > 10)
        {
            return _localizer.FormatCount(
                selectedItems.Count,
                "ConfirmDeleteSelectedItemsOne",
                "ConfirmDeleteSelectedItems",
                selectedItems.Count);
        }

        var bulletList = string.Join(
            Environment.NewLine,
            selectedItems
                .Select(item => item.DisplayName)
                .OrderBy(name => name, DisplayNameOrdering.Comparer)
                .Select(name => $"- {name}"));

        return _localizer.FormatCount(
            selectedItems.Count,
            "ConfirmDeleteSelectedItemsWithListOne",
            "ConfirmDeleteSelectedItemsWithList",
            selectedItems.Count,
            bulletList);
    }

    public async Task<int> UpdateGatewayReferencesAsync(
        IReadOnlyCollection<string> serverIds,
        string? targetGatewayId,
        CancellationToken cancellationToken = default)
    {
        var choice = string.IsNullOrWhiteSpace(targetGatewayId)
            ? ServerBulkEditGatewayChoice.DirectConnection
            : ServerBulkEditGatewayChoice.UseGateway;
        return await UpdateGatewayAssignmentsAsync(
            serverIds,
            new ServerBulkEditGatewayResult(choice, targetGatewayId),
            cancellationToken);
    }

    private async Task<int> UpdateGatewayAssignmentsAsync(
        IReadOnlyCollection<string> serverIds,
        ServerBulkEditGatewayResult request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serverIds);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string[] ids = serverIds
            .Where(id => !string.IsNullOrWhiteSpace(id) && !SharedSessionIds.IsShared(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (ids.Length == 0)
        {
            return 0;
        }

        if (!Enum.IsDefined(request.Choice))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Choice, "Unsupported gateway choice.");
        }

        var vmMap = _allServers
            .Where(server => ids.Contains(server.Id, StringComparer.Ordinal))
            .ToDictionary(server => server.Id, StringComparer.Ordinal);
        if (vmMap.Count != ids.Length)
        {
            Core.Logging.FileLogger.Warn(
                $"UpdateGatewayReferencesAsync aborted because {ids.Length - vmMap.Count} selected VM(s) were missing.");
            return 0;
        }

        AppSettings? gatewaySettings = null;
        if (request.Choice is ServerBulkEditGatewayChoice.UseGateway
            or ServerBulkEditGatewayChoice.InheritFolderDefault)
        {
            gatewaySettings = await _configManager.LoadSettingsAsync();
            cancellationToken.ThrowIfCancellationRequested();
        }

        string? canonicalTargetGatewayId = null;
        if (request.Choice == ServerBulkEditGatewayChoice.UseGateway)
        {
            string? targetGatewayId = request.GatewayId;
            if (string.IsNullOrWhiteSpace(targetGatewayId))
            {
                Core.Logging.FileLogger.Warn(
                    $"UpdateGatewayReferencesAsync aborted {ids.Length} item(s) because the gateway choice contained no ID.");
                return 0;
            }

            SshGatewayDto? targetGateway = gatewaySettings!.SshGateways.LastOrDefault(
                gateway => !string.IsNullOrWhiteSpace(gateway.Id)
                           && string.Equals(gateway.Id, targetGatewayId, StringComparison.OrdinalIgnoreCase));
            if (targetGateway is null)
            {
                StatusMessageRequested?.Invoke(
                    _localizer.FormatCount(
                        ids.Length,
                        "StatusBulkGatewayMissingTargetOne",
                        "StatusBulkGatewayMissingTarget",
                        ids.Length,
                        targetGatewayId));
                Core.Logging.FileLogger.Warn(
                    $"UpdateGatewayReferencesAsync skipped {ids.Length} item(s) because {Core.Logging.LogIdentity.Gateway(targetGatewayId)} no longer exists.");
                return 0;
            }

            canonicalTargetGatewayId = targetGateway.Id;
        }

        string[] finalSelectionIds = SelectedItems
            .Select(server => server.Id)
            .ToArray();
        string? primarySelectionId = SelectedServer?.Id;
        var updatedCount = 0;
        var unsupportedCount = 0;
        int unsupportedWinRmHttpsCount = 0;

        await ExecutePersistedBulkMutationAsync(BuildPlan, cancellationToken);

        if (unsupportedCount > 0)
        {
            StatusMessageRequested?.Invoke(
                _localizer.FormatCount(
                    unsupportedCount,
                    "StatusBulkGatewayUnsupportedSkippedOne",
                    "StatusBulkGatewayUnsupportedSkipped",
                    unsupportedCount));
        }

        if (unsupportedWinRmHttpsCount > 0)
        {
            StatusMessageRequested?.Invoke(
                _localizer.FormatCount(
                    unsupportedWinRmHttpsCount,
                    "StatusBulkGatewayWinRmHttpsSkippedOne",
                    "StatusBulkGatewayWinRmHttpsSkipped",
                    unsupportedWinRmHttpsCount));
        }

        if (updatedCount > 0)
        {
            string targetLabel = request.Choice switch
            {
                ServerBulkEditGatewayChoice.UseGateway => Core.Logging.LogIdentity.Gateway(canonicalTargetGatewayId),
                ServerBulkEditGatewayChoice.DirectConnection => "direct connection",
                ServerBulkEditGatewayChoice.InheritFolderDefault => "folder default",
                _ => throw new UnreachableException()
            };
            Core.Logging.FileLogger.Info(
                $"UpdateGatewayReferencesAsync updated gateway reference to {targetLabel} for {updatedCount} item(s) in a single transaction.");
        }

        return updatedCount;

        BulkMutationPlan? BuildPlan(List<ServerProfileDto> serverDtos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dtoMap = serverDtos
                .Where(dto => ids.Contains(dto.Id, StringComparer.Ordinal))
                .ToDictionary(dto => dto.Id, StringComparer.Ordinal);

            if (dtoMap.Count != ids.Length)
            {
                Core.Logging.FileLogger.Warn(
                    $"UpdateGatewayReferencesAsync aborted because {ids.Length - dtoMap.Count} selected DTO(s) were missing.");
                return null;
            }

            var updates = new List<(ServerItemViewModel OldVm, ServerProfileDto NewDto)>(ids.Length);
            foreach (string id in ids)
            {
                ServerProfileDto dto = dtoMap[id];
                bool changed;
                if (request.Choice == ServerBulkEditGatewayChoice.DirectConnection)
                {
                    changed = dto.SshGatewayId is not null || !dto.UseDirectConnection;
                    dto.SshGatewayId = null;
                    dto.UseDirectConnection = true;
                }
                else if (request.Choice == ServerBulkEditGatewayChoice.InheritFolderDefault)
                {
                    if (IsWinRmHttps(dto) && HasInheritedGateway(dto))
                    {
                        unsupportedWinRmHttpsCount++;
                        continue;
                    }

                    changed = dto.SshGatewayId is not null || dto.UseDirectConnection;
                    dto.SshGatewayId = null;
                    dto.UseDirectConnection = false;
                }
                else if (!ProtocolCapabilities.SupportsSshGateway(dto.ConnectionType))
                {
                    unsupportedCount++;
                    continue;
                }
                else if (IsWinRmHttps(dto))
                {
                    unsupportedWinRmHttpsCount++;
                    continue;
                }
                else
                {
                    string targetGatewayId = canonicalTargetGatewayId
                        ?? throw new InvalidOperationException("The canonical gateway ID was not resolved.");
                    changed = !string.Equals(dto.SshGatewayId, targetGatewayId, StringComparison.Ordinal)
                              || dto.UseDirectConnection;
                    dto.SshGatewayId = targetGatewayId;
                    dto.UseDirectConnection = false;
                }

                if (changed)
                {
                    updates.Add((vmMap[id], dto));
                }
            }

            updatedCount = updates.Count;
            if (updatedCount == 0)
            {
                return null;
            }

            return new BulkMutationPlan(
                Array.Empty<ServerItemViewModel>(),
                updates,
                Array.Empty<ServerProfileDto>(),
                finalSelectionIds,
                primarySelectionId,
                null,
                null,
                null);
        }

        bool HasInheritedGateway(ServerProfileDto dto)
        {
            // The profile as the choice leaves it: no gateway of its own, not forced direct.
            ServerProfileDto inheriting = dto.CloneFaithfully();
            inheriting.SshGatewayId = null;
            inheriting.UseDirectConnection = false;
            return SshGatewayRoute.IsThroughGateway(inheriting, gatewaySettings?.GroupDefaults);
        }

        static bool IsWinRmHttps(ServerProfileDto dto)
        {
            return dto.WinRmUseSsl
                   && string.Equals(
                       dto.ConnectionType,
                       "WINRM",
                       StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task<bool> DeleteServersCoreAsync(
        IReadOnlyList<ServerItemViewModel> serversToDelete,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serversToDelete);
        cancellationToken.ThrowIfCancellationRequested();

        var servers = NormalizeMutableSelection(serversToDelete);
        if (servers.Count == 0)
        {
            return false;
        }

        var ids = servers
            .Select(server => server.Id)
            .ToHashSet(StringComparer.Ordinal);
        var deleted = false;

        await ExecutePersistedBulkMutationAsync(BuildPlan, cancellationToken);

        if (deleted)
        {
            // The history cannot bring a deleted entry back, so the bar must stop offering to
            // undo the change made before this one as if it were the last.
            ClearOrganizationUndo();
            Core.Logging.FileLogger.Info(
                $"DeleteServersCoreAsync deleted {ids.Count} item(s) in a single transaction.");
        }

        return deleted;

        BulkMutationPlan? BuildPlan(List<ServerProfileDto> serverDtos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dtoMatches = serverDtos
                .Where(dto => ids.Contains(dto.Id))
                .ToList();

            if (dtoMatches.Count != ids.Count)
            {
                Core.Logging.FileLogger.Warn(
                    $"DeleteServersCoreAsync aborted because {ids.Count - dtoMatches.Count} selected DTO(s) were missing.");
                return null;
            }

            serverDtos.RemoveAll(dto => ids.Contains(dto.Id));
            deleted = true;

            return new BulkMutationPlan(
                servers,
                Array.Empty<(ServerItemViewModel OldVm, ServerProfileDto NewDto)>(),
                Array.Empty<ServerProfileDto>(),
                Array.Empty<string>(),
                null,
                null,
                null,
                null);
        }
    }

    private async Task<int> MoveServersToProjectCoreAsync(
        IReadOnlyList<ServerItemViewModel> serversToMove,
        string? targetProjectId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serversToMove);
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedTarget = NormalizeProjectForPersistence(targetProjectId);
        var selectedServers = NormalizeMutableSelection(serversToMove);
        if (selectedServers.Count == 0)
        {
            return 0;
        }

        var moveCandidates = selectedServers
            .Where(server => !string.Equals(
                NormalizeProjectForSelection(server.ProjectId),
                NormalizeProjectForSelection(normalizedTarget),
                StringComparison.Ordinal))
            .ToList();

        if (moveCandidates.Count == 0)
        {
            return 0;
        }

        var selectedIds = selectedServers
            .Select(server => server.Id)
            .ToArray();
        var primarySelectionId = SelectedServer is not null && selectedServers.Contains(SelectedServer)
            ? SelectedServer.Id
            : selectedServers[^1].Id;
        var ids = moveCandidates
            .Select(server => server.Id)
            .ToHashSet(StringComparer.Ordinal);
        var movedCount = 0;

        await ExecutePersistedBulkMutationAsync(BuildPlan, cancellationToken);

        if (movedCount > 0)
        {
            Core.Logging.FileLogger.Info(
                $"MoveServersToProjectCoreAsync moved {moveCandidates.Count} item(s) to a project in a single transaction.");
        }

        return movedCount;

        BulkMutationPlan? BuildPlan(List<ServerProfileDto> serverDtos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dtoMap = serverDtos
                .Where(dto => ids.Contains(dto.Id))
                .ToDictionary(dto => dto.Id, StringComparer.Ordinal);

            if (dtoMap.Count != ids.Count)
            {
                Core.Logging.FileLogger.Warn(
                    $"MoveServersToProjectCoreAsync aborted because {ids.Count - dtoMap.Count} selected DTO(s) were missing.");
                return null;
            }

            foreach (var server in moveCandidates)
            {
                dtoMap[server.Id].ProjectId = normalizedTarget;
            }

            movedCount = moveCandidates.Count;

            return new BulkMutationPlan(
                Array.Empty<ServerItemViewModel>(),
                moveCandidates
                    .Select(server => (OldVm: server, NewDto: dtoMap[server.Id]))
                    .ToArray(),
                Array.Empty<ServerProfileDto>(),
                selectedIds,
                primarySelectionId,
                null,
                null,
                null);
        }
    }

    internal async Task<BulkConnectPlan> PrepareBulkConnectPlanAsync(
        IReadOnlyList<ServerItemViewModel> serversToConnect,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serversToConnect);
        cancellationToken.ThrowIfCancellationRequested();

        var selectedServers = NormalizeSelection(serversToConnect);
        var settings = await _configManager.LoadSettingsAsync();
        if (selectedServers.Count == 0)
        {
            return new BulkConnectPlan(settings, [], new BulkConnectSkipTally());
        }

        // The Windows Hello gate lives here, in the one method every bulk connect passes through,
        // rather than in each caller. It used to sit in the two public entry points, and the folder
        // context menu's "Connect all" reached this method without going through either: it called
        // plan preparation directly, so stored credentials were resolved below without the gate the
        // user had configured. Putting the gate immediately above the resolution it protects means
        // a caller cannot arrive here without passing it.
        if (!await EnsureWindowsHelloAsync(settings, cancellationToken))
        {
            return new BulkConnectPlan(settings, [], new BulkConnectSkipTally(), Refused: true);
        }

        var serverDtos = await _profileLookup.GetAllAsync();
        var dtoMap = serverDtos.ToDictionary(dto => dto.Id, StringComparer.Ordinal);
        var candidates = new List<BulkConnectCandidate>(selectedServers.Count);
        var admitted = new List<BulkConnectCandidate>(selectedServers.Count);
        BulkConnectSkipTally skips = new BulkConnectSkipTally();
        var credentialGuardMessageShown = false;

        foreach (var server in selectedServers)
        {
            if (IsToolEntry(server))
            {
                skips.Add(BulkConnectSkipReason.ToolEntry);
                Core.Logging.FileLogger.Info(
                    $"ConnectServersBulkCoreAsync skipped a tool entry.");
                continue;
            }

            if (_connectingServerIds.Contains(server.Id))
            {
                skips.Add(BulkConnectSkipReason.AlreadyConnecting);
                Core.Logging.FileLogger.Info(
                    $"ConnectServersBulkCoreAsync skipped already-connecting item {Core.Logging.LogIdentity.Profile(server.Id)}.");
                continue;
            }

            if (!dtoMap.TryGetValue(server.Id, out var serverDto))
            {
                skips.Add(BulkConnectSkipReason.ProfileMissing);
                Core.Logging.FileLogger.Warn(
                    $"ConnectServersBulkCoreAsync skipped missing DTO for {Core.Logging.LogIdentity.Profile(server.Id)}.");
                continue;
            }

            if (!await EnforceCredentialGuardAsync(
                    serverDto,
                    settings,
                    Heimdall.App.Services.RdpModeOverride.UseProfile,
                    cancellationToken,
                    showMessage: !credentialGuardMessageShown))
            {
                credentialGuardMessageShown = true;
                skips.Add(BulkConnectSkipReason.CredentialGuardRefused);
                continue;
            }

            Core.Configuration.GroupDefaultsDto.ApplyInherited(serverDto, settings.GroupDefaults);
            admitted.Add(new BulkConnectCandidate(server, serverDto));
        }

        // The vault lookups run after every guard, in selection order, one at a time (see
        // ResolveExternalCredentialsInOrderAsync for why not side by side).
        bool[] skippedForCredentials = await ResolveExternalCredentialsInOrderAsync(
            admitted, settings, cancellationToken);

        for (int index = 0; index < admitted.Count; index++)
        {
            if (skippedForCredentials[index])
            {
                skips.Add(BulkConnectSkipReason.ExternalCredentialsUnresolved);
                Core.Logging.FileLogger.Info(
                    $"ConnectServersBulkCoreAsync skipped {Core.Logging.LogIdentity.Profile(admitted[index].Server.Id)} because credentials could not be resolved silently.");
                continue;
            }

            candidates.Add(admitted[index]);
        }

        // One settings instance serves the whole batch. When it holds a shared session, it is a
        // copy carrying the shared gateways as well; the local candidates resolve exactly as
        // before, since only gateways were added and none of theirs can be shadowed.
        ServerProfileDto? sharedCandidate = candidates
            .Select(candidate => candidate.ServerDto)
            .FirstOrDefault(SharedSessionIds.IsSharedProfile);
        AppSettings planSettings = sharedCandidate is null
            ? settings
            : _profileLookup.EffectiveSettingsFor(sharedCandidate, settings);

        return new BulkConnectPlan(planSettings, candidates, skips);
    }

    /// <summary>
    /// Runs <see cref="TryResolveExternalCredentialsAsync"/> for every candidate, one after the
    /// other, and returns, in candidate order, whether each one is to be skipped.
    /// </summary>
    /// <remarks>
    /// One at a time on purpose. Run four at once, each KeePassXC unlock shares the processor and
    /// memory its key derivation was tuned to fill alone, so four slow unlocks each ran past the
    /// command timeout and all four servers were skipped where one after the other would have
    /// passed; with pass or gopass, three lookups waited behind the first one's passphrase prompt
    /// until they timed out.
    /// </remarks>
    private async Task<bool[]> ResolveExternalCredentialsInOrderAsync(
        IReadOnlyList<BulkConnectCandidate> candidates,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        var skipped = new bool[candidates.Count];
        for (int index = 0; index < candidates.Count; index++)
        {
            skipped[index] = await TryResolveExternalCredentialsAsync(
                candidates[index].ServerDto,
                settings,
                cancellationToken,
                skipOnFailure: true).ConfigureAwait(true);
        }

        return skipped;
    }

    internal async Task ConnectServersBulkCoreAsync(
        BulkConnectPlan plan,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

        // A refused plan carries no candidates, so this is belt and braces rather than the gate
        // itself. It is here so that a plan built by some future path cannot be executed without
        // anyone noticing it was refused.
        if (plan.Refused)
        {
            return;
        }

        if (plan.ConnectableCount <= 0)
        {
            StatusMessageRequested?.Invoke(ComposeNothingToConnectStatus(plan.Skips));
            return;
        }

        BulkConnectSkipTally skips = plan.Skips;
        var connectedCount = 0;
        var failedCount = 0;
        var cancelled = false;

        for (var i = 0; i < plan.Candidates.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var candidate = plan.Candidates[i];
            StatusMessageRequested?.Invoke(
                _localizer.Format(
                    "StatusConnectAllProgress",
                    i + 1,
                    plan.ConnectableCount,
                    candidate.Server.DisplayName));

            if (!_connectingServerIds.Add(candidate.Server.Id))
            {
                skips.Add(BulkConnectSkipReason.AlreadyConnecting);
                Core.Logging.FileLogger.Info(
                    $"ConnectServersBulkCoreAsync skipped already-connecting item {Core.Logging.LogIdentity.Profile(candidate.Server.Id)} at execution time.");
                continue;
            }

            try
            {
                if (IsToolConnectionType(candidate.ServerDto.ConnectionType))
                {
                    skips.Add(BulkConnectSkipReason.ToolEntry);
                    continue;
                }

                string sessionId = SessionIdCodec.Create(candidate.Server.Id);
                Core.Logging.FileLogger.Info(
                    $"ConnectServersBulkCoreAsync: {Core.Logging.LogIdentity.Profile(candidate.Server.Id)} type={candidate.ServerDto.ConnectionType} {Core.Logging.LogIdentity.Gateway(candidate.ServerDto.SshGatewayId)} {Core.Logging.LogIdentity.Session(sessionId)}");

                // Remembered passwords only: a batch asks nothing, one modal per session would be
                // a storm. The gate and the vault ran when the plan was prepared.
                SharedCredentialApplier.SharedCredentialPlan? sharedCredentials =
                    _sharedCredentials is not null && SharedSessionIds.IsSharedProfile(candidate.ServerDto)
                        ? await _sharedCredentials.ApplyAsync(candidate.ServerDto, plan.Settings, allowPrompt: false, cancellationToken)
                        : null;

                var outcome = await RunConnectionPipelineAsync(
                    candidate.ServerDto,
                    plan.Settings,
                    sessionId,
                    candidate.Server.Id,
                    candidate.Server,
                    cancellationToken);

                if (sharedCredentials is not null)
                {
                    await SettleSharedCredentialsAsync(sharedCredentials, outcome);
                }

                switch (outcome.Status)
                {
                    case BulkConnectOutcomeStatus.Success:
                        connectedCount++;
                        break;

                    case BulkConnectOutcomeStatus.PreflightFailed:
                    case BulkConnectOutcomeStatus.ConnectionFailed:
                    case BulkConnectOutcomeStatus.UnsupportedType:
                        failedCount++;
                        // Status, stage and numeric code only: the server's name and the error
                        // text can name the host, the gateway or the account.
                        Core.Logging.FileLogger.Warn(
                            $"ConnectServersBulkCoreAsync failed: status={outcome.Status} stage={outcome.Failure?.Stage} code={outcome.Failure?.Code}");
                        break;

                    case BulkConnectOutcomeStatus.Cancelled when cancellationToken.IsCancellationRequested:
                        cancelled = true;
                        break;

                    case BulkConnectOutcomeStatus.Declined:
                        if (IsExternalCommandTooLong(candidate.ServerDto))
                        {
                            // Refused before any question, with its own error: no choice was
                            // made, so it is a failure of this server.
                            failedCount++;
                            Core.Logging.FileLogger.Warn(
                                "ConnectServersBulkCoreAsync refused a server: external command too long.");
                            break;
                        }

                        // The user answered "do not run" for this server: skipped, not failed, and
                        // the rest of the run still goes ahead.
                        skips.Add(BulkConnectSkipReason.CancelledByUser);
                        break;

                    case BulkConnectOutcomeStatus.Cancelled:
                        // Only this server's attempt was abandoned (its tab closed or its Cancel
                        // pressed); the rest of the run still goes ahead.
                        skips.Add(BulkConnectSkipReason.CancelledByUser);
                        break;
                }
            }
            finally
            {
                _connectingServerIds.Remove(candidate.Server.Id);
            }

            if (cancelled)
            {
                break;
            }

            if (i < plan.Candidates.Count - 1)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
            }
        }

        BulkConnectTally tally = BulkConnectSummary.Describe(
            selected: plan.ConnectableCount + plan.SkippedCount,
            connected: connectedCount,
            failed: failedCount,
            skipped: skips.Total,
            cancelled: cancelled);

        var summary = _localizer.Format(
            "StatusBulkConnectSummary",
            tally.Connected,
            tally.Failed,
            tally.Skipped);

        // Says WHY servers were skipped rather than only how many. Counts by reason, never
        // names: this TextBlock has neither wrapping nor trimming and carries an automation
        // name on a polite live region.
        summary += BulkConnectSummary.DescribeSkips(skips, _localizer);

        // Without this, a run cancelled part way reported only what it managed to do and
        // the rest vanished from the arithmetic - three servers cancelled after the first
        // read as "connected 1, failed 0, skipped 0", which is false rather than terse.
        if (tally.NeedsCancellationNotice)
        {
            summary += " " + _localizer.FormatCount(
                tally.NotAttempted,
                "StatusBulkConnectCancelledSuffixOne",
                "StatusBulkConnectCancelledSuffix",
                tally.NotAttempted);
        }

        StatusMessageRequested?.Invoke(summary);
    }

    /// <summary>The message shown when a bulk connect finds nothing it can attempt.</summary>
    /// <param name="skips">Selected servers skipped before any attempt, by reason.</param>
    /// <summary>
    /// The connect-all confirmation, worded by the number of sessions it will open.
    /// </summary>
    internal string ComposeConnectAllMessage(int connectableCount) =>
        _localizer.FormatCount(
            connectableCount,
            "ConfirmConnectAllMessageOne",
            "ConfirmConnectAllMessage",
            connectableCount);

    internal string ComposeNothingToConnectStatus(BulkConnectSkipTally skips)
    {
        ArgumentNullException.ThrowIfNull(skips);

        int skippedCount = skips.Total;
        var key = BulkConnectSummary.NothingToConnectKey(skippedCount);
        return skippedCount > 0
            ? _localizer.FormatCount(skippedCount, "StatusBulkConnectNothingToConnectSkippedOne", key, skippedCount)
                + BulkConnectSummary.DescribeSkips(skips, _localizer)
            : _localizer[key];
    }
    private async Task<bool> MoveServersToGroupCoreAsync(
        IReadOnlyList<ServerItemViewModel> serversToMove,
        string? targetGroup,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serversToMove);
        cancellationToken.ThrowIfCancellationRequested();

        if (IsSharedFolderKey(targetGroup))
        {
            ReportSharedFolderReadOnly();
            return false;
        }

        var normalizedTarget = NormalizeGroupForPersistence(targetGroup);
        var selectedServers = NormalizeMutableSelection(serversToMove);
        if (selectedServers.Count == 0)
        {
            return false;
        }

        var moveCandidates = selectedServers
            .Where(server => IsGroupMoveCandidate(server, normalizedTarget))
            .ToList();

        if (moveCandidates.Count == 0)
        {
            return false;
        }

        var selectedIds = selectedServers
            .Select(server => server.Id)
            .ToArray();
        var primarySelectionId = SelectedServer is not null && selectedServers.Contains(SelectedServer)
            ? SelectedServer.Id
            : selectedServers[^1].Id;
        var ids = moveCandidates
            .Select(server => server.Id)
            .ToHashSet(StringComparer.Ordinal);
        var moved = false;

        await WithOrganizationUndoAsync(TreeOrganizationChange.Move, async () =>
        {
            await ExecutePersistedBulkMutationAsync(BuildPlan, cancellationToken);
            return moved;
        }, serverIds: ids.ToArray());

        if (moved)
        {
            Core.Logging.FileLogger.Info(
                $"MoveServersToGroupCoreAsync moved {moveCandidates.Count} item(s) to a group in a single transaction.");
        }

        return moved;

        BulkMutationPlan? BuildPlan(List<ServerProfileDto> serverDtos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dtoMap = serverDtos
                .Where(dto => ids.Contains(dto.Id))
                .ToDictionary(dto => dto.Id, StringComparer.Ordinal);

            if (dtoMap.Count != ids.Count)
            {
                Core.Logging.FileLogger.Warn(
                    $"MoveServersToGroupCoreAsync aborted because {ids.Count - dtoMap.Count} selected DTO(s) were missing.");
                return null;
            }

            foreach (var server in moveCandidates)
            {
                dtoMap[server.Id].Group = normalizedTarget;
            }

            moved = true;

            return new BulkMutationPlan(
                Array.Empty<ServerItemViewModel>(),
                moveCandidates
                    .Select(server => (OldVm: server, NewDto: dtoMap[server.Id]))
                    .ToArray(),
                Array.Empty<ServerProfileDto>(),
                selectedIds,
                primarySelectionId,
                null,
                null,
                null);
        }
    }

    private async Task ExecutePersistedBulkMutationAsync(
        Func<List<ServerProfileDto>, BulkMutationPlan?> buildPlan,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buildPlan);

        // Settings are loaded before the mutation is persisted: a failure here must abort while
        // nothing has been written, otherwise the servers land on disk and the view models are
        // never reconciled against them.
        AppSettings settings = await _configManager.LoadSettingsAsync();
        cancellationToken.ThrowIfCancellationRequested();

        BulkMutationPlan? plan = await _configManager.MutateServersAsync(dtos =>
            buildPlan(dtos));
        if (plan is null || plan.IsNoOp)
        {
            return;
        }

        _currentSettings = settings;
        var projectMap = BuildProjectMap(settings);
        var gateways = SessionGatewayContext.FromSettings(settings);

        foreach (var vm in plan.ToRemove)
        {
            _allServers.Remove(vm);
            _connectionSm.Remove(vm.Id);
        }

        foreach (var (oldVm, newDto) in plan.ToUpdate)
        {
            if (_allServers.IndexOf(oldVm) < 0)
            {
                continue;
            }

            oldVm.UpdateFromDto(
                newDto,
                ResolveProject(projectMap, newDto.ProjectId),
                gateways,
                _localizer);
        }

        foreach (var newDto in plan.ToAppend)
        {
            var newVm = ServerItemViewModel.FromDto(
                newDto,
                ResolveProject(projectMap, newDto.ProjectId),
                _connectionSm.GetState(newDto.Id).ToString(),
                gateways,
                _localizer);
            _allServers.Add(newVm);
        }

        RebuildHealthServerIndex();
        RefreshLookupCollections(settings);

        var anchorId = plan.FocusId ?? _selectionAnchor?.Id;
        if (plan.OrderOnly && plan.ToRemove.Count == 0 && plan.ToAppend.Count == 0)
        {
            // Rows only changed rank inside their own folder: keep the folder instances so the
            // tree rows are not regenerated and the scroll offset survives.
            ResortStableTreeProjection();
        }
        else
        {
            RebuildStableTreeProjection();
        }

        ApplyFilter(plan.FocusId);

        if (plan.FinalSelectionIds is not null)
        {
            var currentById = _allServers.ToDictionary(vm => vm.Id, StringComparer.Ordinal);
            var finalSelection = new List<ServerItemViewModel>(plan.FinalSelectionIds.Count);
            foreach (var id in plan.FinalSelectionIds)
            {
                if (currentById.TryGetValue(id, out var vm))
                {
                    finalSelection.Add(vm);
                }
            }

            ServerItemViewModel? primary = null;
            if (plan.PrimarySelectionId is not null)
            {
                currentById.TryGetValue(plan.PrimarySelectionId, out primary);
            }

            ServerItemViewModel? anchor = null;
            if (anchorId is not null)
            {
                anchor = finalSelection.FirstOrDefault(vm => string.Equals(vm.Id, anchorId, StringComparison.Ordinal));
            }

            anchor ??= primary;
            ApplySelection(finalSelection, primary, anchor, updateSelectedServer: true);
        }

        if (plan.ToRemove.Count > 0 || plan.ToAppend.Count > 0)
        {
            OnPropertyChanged(nameof(Servers));
            OnPropertyChanged(nameof(IsEmpty));
        }

        if (plan.StatusKey is null)
        {
            return;
        }

        var message = plan.StatusArgs is { Length: > 0 }
            ? _localizer.Format(plan.StatusKey, plan.StatusArgs)
            : _localizer[plan.StatusKey];
        StatusMessageRequested?.Invoke(message);
    }

    private static int GetEditablePort(ServerItemViewModel server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.EffectivePort;
    }

    private static void SetEditablePort(ServerProfileDto dto, int port)
    {
        ArgumentNullException.ThrowIfNull(dto);

        switch (dto.ConnectionType?.ToUpperInvariant())
        {
            case "SSH":
            case "SFTP":
                dto.SshPort = port;
                dto.RemotePort = port;
                break;

            case "FTP":
                dto.FtpPort = port;
                dto.RemotePort = port;
                break;

            case "WINRM":
                dto.WinRmPort = port;
                break;

            case "VNC":
                dto.VncPort = port;
                dto.RemotePort = port;
                break;

            case "TELNET":
                dto.TelnetPort = port;
                dto.RemotePort = port;
                break;

            case "WEB":
                dto.WebPort = port;
                dto.RemotePort = port;
                break;

            default:
                dto.RemotePort = port;
                break;
        }
    }

    internal static bool TrySetEditableUsername(ServerProfileDto dto, string username)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentException.ThrowIfNullOrEmpty(username);

        switch (dto.ConnectionType?.ToUpperInvariant())
        {
            case "SSH":
            case "SFTP":
                dto.SshUsername = username;
                return true;

            case "FTP":
                dto.FtpUsername = username;
                return true;

            case "WINRM":
                // The identity mode is left alone: a username without a password is not a
                // credential, and forcing Credential mode broke working CurrentUser profiles.
                dto.WinRmUsername = username;
                return true;

            case "RDP":
                dto.RdpUsername = username;
                return true;

            default:
                return false;
        }
    }

    internal static bool TrySetEditablePassword(ServerProfileDto dto, string encryptedPassword)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentException.ThrowIfNullOrEmpty(encryptedPassword);

        switch (dto.ConnectionType?.ToUpperInvariant())
        {
            case "SSH":
            case "SFTP":
                dto.SshPasswordEncrypted = encryptedPassword;
                return true;

            case "FTP":
                dto.FtpPasswordEncrypted = encryptedPassword;
                return true;

            case "WINRM":
                if (string.IsNullOrWhiteSpace(dto.WinRmUsername))
                {
                    return false;
                }

                dto.WinRmPasswordEncrypted = encryptedPassword;
                dto.WinRmIdentityMode = Core.Configuration.WinRmIdentityMode.Credential;
                return true;

            case "VNC":
                dto.VncPassword = encryptedPassword;
                return true;

            case "RDP":
                dto.RdpPasswordEncrypted = encryptedPassword;
                return true;

            default:
                return false;
        }
    }

    private static bool SupportsBulkUsername(string? connectionType)
    {
        return connectionType?.ToUpperInvariant() is
            "RDP" or "SSH" or "SFTP" or "FTP" or "WINRM";
    }

    private static bool SupportsBulkPassword(string? connectionType)
    {
        return connectionType?.ToUpperInvariant() is
            "RDP" or "SSH" or "SFTP" or "FTP" or "WINRM" or "VNC";
    }

    private static bool CanBulkEditPasswordTarget(ServerItemViewModel server)
    {
        return SupportsBulkPassword(server.ConnectionType)
            && (!string.Equals(server.ConnectionType, "WINRM", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(server.Username));
    }

    private static string? NormalizeProjectForPersistence(string? projectId)
    {
        return string.IsNullOrWhiteSpace(projectId) ? null : projectId;
    }

    private static string NormalizeProjectForSelection(string? projectId)
    {
        return NormalizeProjectForPersistence(projectId) ?? string.Empty;
    }

    private string GenerateUniqueDisplayName(string sourceDisplayName, HashSet<string> existingNames)
    {
        ArgumentNullException.ThrowIfNull(existingNames);

        var baseName = sourceDisplayName + _localizer["ServerDuplicateSuffix"];
        if (existingNames.Add(baseName))
        {
            return baseName;
        }

        for (var duplicateNumber = 2; ; duplicateNumber++)
        {
            var candidate = $"{baseName} {duplicateNumber}";
            if (existingNames.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static bool IsToolEntry(ServerItemViewModel server)
    {
        return IsToolConnectionType(server.ConnectionType);
    }

    private static bool IsToolConnectionType(string? connectionType)
    {
        return ConnectionTypeCatalog.IsToolConnectionType(connectionType);
    }

    private sealed record BulkMutationPlan(
        IReadOnlyList<ServerItemViewModel> ToRemove,
        IReadOnlyList<(ServerItemViewModel OldVm, ServerProfileDto NewDto)> ToUpdate,
        IReadOnlyList<ServerProfileDto> ToAppend,
        IReadOnlyList<string>? FinalSelectionIds,
        string? PrimarySelectionId,
        string? FocusId,
        string? StatusKey,
        object[]? StatusArgs,
        bool OrderOnly = false)
    {
        public bool IsNoOp => ToRemove.Count == 0
                           && ToUpdate.Count == 0
                           && ToAppend.Count == 0;
    }

    internal sealed record BulkConnectPlan(
        AppSettings Settings,
        IReadOnlyList<BulkConnectCandidate> Candidates,
        BulkConnectSkipTally Skips,
        bool Refused = false)
    {
        public int ConnectableCount => Candidates.Count;

        /// <summary>How many were skipped, summed from the reasons rather than counted apart.</summary>
        public int SkippedCount => Skips.Total;
    }

    internal sealed record BulkConnectCandidate(
        ServerItemViewModel Server,
        ServerProfileDto ServerDto);
}

public sealed record BulkSelectionContext(
    IReadOnlyList<ServerItemViewModel> Items,
    ServerItemViewModel? Primary);

public sealed record BulkMoveToProjectRequest(string? ProjectId);

public sealed record BulkMoveToGroupRequest(string? GroupName);
