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

using Heimdall.App.ViewModels.Settings;

namespace Heimdall.App.ViewModels;

/// <summary>
/// The background reachability probes switch and the organisation veto on it.
/// </summary>
/// <remarks>
/// The panel holds the user's own choice, so the veto never rewrites what is saved: lifting the
/// policy later gives the user back the value they picked. The veto only decides what the box
/// shows and whether it can be edited.
/// </remarks>
public partial class SettingsViewModel
{
    /// <summary>Whether the organisation forbids the background probes.</summary>
    public bool IsSessionHealthMonitorForbidden => _sessionHealthMonitorPolicy.IsForbidden;

    /// <summary>Whether the box can be changed: false under the veto.</summary>
    public bool IsSessionHealthMonitorEditable => !IsSessionHealthMonitorForbidden;

    /// <summary>
    /// What the box shows: off under the veto, whatever the user chose, and a write is then ignored.
    /// </summary>
    public bool SessionHealthMonitorSwitch
    {
        get => !IsSessionHealthMonitorForbidden && SessionHealthMonitorEnabled;
        set
        {
            if (!IsSessionHealthMonitorForbidden)
            {
                SessionHealthMonitorEnabled = value;
            }
        }
    }

    /// <summary>The line that says the probes are turned off by the organisation; empty otherwise.</summary>
    public string SessionHealthMonitorPolicyText => IsSessionHealthMonitorForbidden
        ? _localizer["SettingsSessionHealthMonitorSetByPolicy"]
        : string.Empty;

    /// <summary>
    /// Whether the veto takes this setting away from the panel's markers, resets and imports.
    /// </summary>
    private bool IsPinnedByProbePolicy(string setting)
        => setting == nameof(SessionHealthMonitorEnabled) && IsSessionHealthMonitorForbidden;

    /// <summary>
    /// The choice a reset or an import leaves pending: under the veto, the one already there, so
    /// lifting the policy gives the user's own choice back.
    /// </summary>
    private bool ProbeChoiceKept(bool wanted)
        => IsSessionHealthMonitorForbidden ? SessionHealthMonitorEnabled : wanted;

    /// <summary>The changes of an import without the one the veto will not let happen.</summary>
    private IReadOnlyList<SettingsTransferChange> WithoutPinnedProbeChange(IReadOnlyList<SettingsTransferChange> changes)
        => [.. changes.Where(change => !IsPinnedByProbePolicy(change.Key))];
}
