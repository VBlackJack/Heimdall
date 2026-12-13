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
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Configuration;
using Heimdall.Core.SessionDiagnostics;

namespace Heimdall.App.Tests;

public sealed class SessionTabViewModelTests
{
    [Fact]
    public void HasFailureDetails_IsFalse_WhenFailureDetailsIsNull()
    {
        var vm = new SessionTabViewModel();

        Assert.Null(vm.FailureDetails);
        Assert.False(vm.HasFailureDetails);
    }

    [Fact]
    public void SettingFailureDetails_RaisesPropertyChanged_AndSetsHasFailureDetails()
    {
        var vm = new SessionTabViewModel();
        List<string> changes = [];
        vm.PropertyChanged += (_, args) => RecordChange(args, changes);

        vm.FailureDetails = new SessionDiagnostic(
            SessionFailureStage.SshAuth,
            "ErrorSshAuthRejected",
            7,
            "Access denied");

        Assert.True(vm.HasFailureDetails);
        Assert.Contains(nameof(SessionTabViewModel.FailureDetails), changes);
        Assert.Contains(nameof(SessionTabViewModel.HasFailureDetails), changes);
    }

    [Fact]
    public void ClearingFailureDetails_ResetsHasFailureDetails()
    {
        var vm = new SessionTabViewModel
        {
            FailureDetails = new SessionDiagnostic(
                SessionFailureStage.SshGateway,
                "ErrorConnectionFailed",
                null,
                "Tunnel failed")
        };

        List<string> changes = [];
        vm.PropertyChanged += (_, args) => RecordChange(args, changes);

        vm.FailureDetails = null;

        Assert.Null(vm.FailureDetails);
        Assert.False(vm.HasFailureDetails);
        Assert.Contains(nameof(SessionTabViewModel.FailureDetails), changes);
        Assert.Contains(nameof(SessionTabViewModel.HasFailureDetails), changes);
    }

    [Fact]
    public void MarkAsAdHoc_SetsFlagAndSnapshot()
    {
        var vm = new SessionTabViewModel();
        var dto = new ServerProfileDto
        {
            Id = "adhoc-rdp-10.0.0.5",
            DisplayName = "RDP to 10.0.0.5",
            RemoteServer = "10.0.0.5",
            ConnectionType = "RDP"
        };

        Assert.False(vm.IsAdHoc);
        Assert.Null(vm.AdHocProfileSnapshot);
        Assert.Throws<ArgumentNullException>(() => vm.MarkAsAdHoc(null!));

        vm.MarkAsAdHoc(dto);

        Assert.True(vm.IsAdHoc);
        Assert.Same(dto, vm.AdHocProfileSnapshot);
    }

    [Fact]
    public void ProfileLookupServerId_UsesPrimaryPaneFallbackRule()
    {
        SessionTabViewModel vm = new SessionTabViewModel
        {
            ServerId = "server-1",
            OriginalServerId = ""
        };

        Assert.Equal("server-1", vm.ProfileLookupServerId);

        vm.OriginalServerId = "profile-1";

        Assert.Equal("profile-1", vm.ProfileLookupServerId);
    }

    [Fact]
    public void TunnelsPanelManualOverride_DefaultsToNullAndRaisesPropertyChanged()
    {
        var vm = new SessionTabViewModel();
        List<string> changes = [];
        vm.PropertyChanged += (_, args) => RecordChange(args, changes);

        Assert.Null(vm.TunnelsPanelManualOverride);

        vm.TunnelsPanelManualOverride = true;

        Assert.True(vm.TunnelsPanelManualOverride);
        Assert.Contains(nameof(SessionTabViewModel.TunnelsPanelManualOverride), changes);
    }

    [Fact]
    public void TunnelBadgeState_DefaultsToHiddenAndRaisesPropertyChanged()
    {
        var vm = new SessionTabViewModel();
        List<string> changes = [];
        vm.PropertyChanged += (_, args) => RecordChange(args, changes);

        Assert.Equal(TunnelBadgeState.Hidden, vm.TunnelBadgeState);

        vm.TunnelBadgeState = TunnelBadgeState.Healthy;

        Assert.Equal(TunnelBadgeState.Healthy, vm.TunnelBadgeState);
        Assert.Contains(nameof(SessionTabViewModel.TunnelBadgeState), changes);
    }

    [Fact]
    public void DisplayTitle_AppendsRdpOverrideSuffix()
    {
        var vm = new SessionTabViewModel
        {
            Title = "Prod RDP"
        };

        Assert.Equal("Prod RDP", vm.DisplayTitle);

        vm.RdpModeOverride = RdpModeOverride.ForceEmbedded;
        vm.RdpModeOverrideSuffix = "(forced embedded)";

        Assert.Equal("Prod RDP (forced embedded)", vm.DisplayTitle);
        Assert.Equal("Prod RDP (forced embedded)", vm.HeaderToolTip);
    }

    [Fact]
    public void CancelPostConnectCommand_IgnoresDisposedCancellationSourceRace()
    {
        SessionTabViewModel vm = new();
        Action cancelAction = static () => throw new ObjectDisposedException("CancellationTokenSource");
        vm.SetPostConnectState(true, "1/2", "Running", cancelAction);

        Exception? exception = Record.Exception(() => vm.CancelPostConnectCommand.Execute(null));

        Assert.True(vm.CancelPostConnectCommand.CanExecute(null));
        Assert.Null(exception);
    }

    [Fact]
    public void DisplayTitle_CustomTitle_OverridesTitleAndSuffix()
    {
        var vm = new SessionTabViewModel
        {
            Title = "Prod RDP",
            RdpModeOverride = RdpModeOverride.ForceEmbedded,
            RdpModeOverrideSuffix = "(forced embedded)"
        };

        Assert.Equal("Prod RDP (forced embedded)", vm.DisplayTitle);

        vm.CustomTitle = "My DB";

        Assert.Equal("My DB", vm.DisplayTitle);
        Assert.Equal("My DB", vm.HeaderToolTip);
    }

    [Fact]
    public void DisplayTitle_BlankCustomTitle_FallsBackToAutoTitle()
    {
        var vm = new SessionTabViewModel { Title = "Auto" };

        vm.CustomTitle = "   ";

        Assert.Equal("Auto", vm.DisplayTitle);
    }

    [Fact]
    public void CustomTitle_SetThenCleared_RestoresAutoTitle()
    {
        var vm = new SessionTabViewModel { Title = "Auto" };

        vm.CustomTitle = "Custom";
        Assert.Equal("Custom", vm.DisplayTitle);

        vm.CustomTitle = null;
        Assert.Equal("Auto", vm.DisplayTitle);
    }

    [Fact]
    public void CustomTitle_Change_RaisesDisplayTitleNotification()
    {
        var vm = new SessionTabViewModel { Title = "Auto" };
        List<string> changes = [];
        vm.PropertyChanged += (_, args) => RecordChange(args, changes);

        vm.CustomTitle = "Custom";

        Assert.Contains(nameof(SessionTabViewModel.CustomTitle), changes);
        Assert.Contains(nameof(SessionTabViewModel.DisplayTitle), changes);
    }

    [Fact]
    public void IsPinned_DefaultsFalse_AndRaisesPropertyChanged()
    {
        var vm = new SessionTabViewModel();
        List<string> changes = [];
        vm.PropertyChanged += (_, args) => RecordChange(args, changes);

        Assert.False(vm.IsPinned);

        vm.IsPinned = true;

        Assert.True(vm.IsPinned);
        Assert.Contains(nameof(SessionTabViewModel.IsPinned), changes);
    }

    private static void RecordChange(PropertyChangedEventArgs args, ICollection<string> changes)
    {
        if (!string.IsNullOrWhiteSpace(args.PropertyName))
        {
            changes.Add(args.PropertyName);
        }
    }

    [Fact]
    public void PrimaryPaneStatusWrittenDirectly_RaisesTheTabStatusChange()
    {
        var vm = new SessionTabViewModel();
        var pane = new Heimdall.Core.Models.SessionPaneModel { Status = "Connected" };
        vm.SetRootContent(pane);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        // A host bound to its pane writes the pane, not the tab.
        pane.Status = "Disconnected";

        Assert.Contains(nameof(SessionTabViewModel.Status), changed);
        Assert.Equal("Disconnected", vm.Status);
    }

    [Fact]
    public void APaneNoLongerPrimary_NoLongerRaisesTheTabStatusChange()
    {
        var vm = new SessionTabViewModel();
        var old = new Heimdall.Core.Models.SessionPaneModel();
        vm.SetRootContent(old);
        vm.SetRootContent(new Heimdall.Core.Models.SessionPaneModel());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        old.Status = "Disconnected";

        Assert.DoesNotContain(nameof(SessionTabViewModel.Status), changed);
    }

    [Fact]
    public void PrimaryPaneHostPlacedDirectly_RaisesTheTabHostChange()
    {
        var vm = new SessionTabViewModel();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        // The initial root is watched too, not only a root assigned later.
        vm.PrimaryPane.HostControl = new object();

        Assert.Contains(nameof(SessionTabViewModel.HostControl), changed);
    }

    [Fact]
    public void HasEditableProfileFor_RejectsAdHocPrimaryPaneAndAllowsSavedSecondaryPane()
    {
        var primaryPane = new Heimdall.Core.Models.SessionPaneModel
        {
            ServerId = $"{AdHocProfileIds.Prefix}12345"
        };
        var secondaryPane = new Heimdall.Core.Models.SessionPaneModel
        {
            ServerId = "saved-server-1"
        };
        var vm = new SessionTabViewModel();
        vm.SetRootContent(new Heimdall.Core.Models.SplitContainerModel
        {
            First = primaryPane,
            Second = secondaryPane
        });

        Assert.False(vm.HasEditableProfileFor(primaryPane));
        Assert.True(vm.HasEditableProfileFor(secondaryPane));
    }
}
