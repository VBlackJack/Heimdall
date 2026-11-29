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
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The profile editor says, while the signing confirmation is on, that the profile being edited
/// signs without it. The warning follows the backend choice and agent forwarding, and is never an edit.
/// </summary>
public sealed class ServerDialogAgentConfirmCoverageTests
{
    private static ServerDialogViewModel Dialog(bool confirmOn, string sshMode = "Embedded", bool forwarding = false)
    {
        ServerProfileDto dto = new()
        {
            Id = "coverage-test",
            DisplayName = "Coverage",
            ConnectionType = "SSH",
            RemoteServer = "ssh.example.com",
            SshMode = sshMode,
            SshAgentForwarding = forwarding
        };
        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(dto);
        vm.Settings = new AppSettings { SshConfirmAgentSigning = confirmOn };
        return vm;
    }

    [Theory]
    [InlineData(false, "Embedded", false, false)]
    [InlineData(true, "Embedded", false, false)]
    [InlineData(true, "OpenSsh", false, true)]
    [InlineData(true, "External", false, true)]
    [InlineData(true, "Embedded", true, true)]
    [InlineData(false, "OpenSsh", true, false)]
    public void Warning_FollowsTheSettingTheModeAndForwarding(
        bool confirmOn,
        string sshMode,
        bool forwarding,
        bool expected)
    {
        ServerDialogViewModel vm = Dialog(confirmOn, sshMode, forwarding);

        Assert.Equal(expected, vm.ShowAgentConfirmCoverageWarning);
    }

    [Fact]
    public void Warning_IsRaisedWhenTheModeTheForwardingOrTheSettingsChange()
    {
        ServerDialogViewModel vm = Dialog(confirmOn: true);
        Assert.False(vm.ShowAgentConfirmCoverageWarning);
        List<string?> raised = [];
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.SshMode = "OpenSsh";
        Assert.True(vm.ShowAgentConfirmCoverageWarning);
        Assert.Equal(1, raised.Count(name => name == nameof(ServerDialogViewModel.ShowAgentConfirmCoverageWarning)));

        vm.SshMode = "Embedded";
        vm.SshAgentForwarding = true;
        Assert.True(vm.ShowAgentConfirmCoverageWarning);

        vm.Settings = new AppSettings { SshConfirmAgentSigning = false };
        Assert.False(vm.ShowAgentConfirmCoverageWarning);
    }

    [Fact]
    public async Task WarningText_IsWrittenOnlyWhileTheWarningApplies()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        ServerDialogViewModel vm = Dialog(confirmOn: true);
        vm.Localizer = localizer;
        Assert.Equal("", vm.AgentConfirmCoverageWarningText);

        vm.SshMode = "OpenSsh";
        Assert.StartsWith("Signing confirmation does not apply", vm.AgentConfirmCoverageWarningText, StringComparison.Ordinal);

        vm.SshMode = "Embedded";
        Assert.Equal("", vm.AgentConfirmCoverageWarningText);
    }

    [Fact]
    public void AssigningSettings_DoesNotDirtyTheProfile()
    {
        ServerDialogViewModel vm = Dialog(confirmOn: false, sshMode: "OpenSsh");
        Assert.False(vm.IsDirty);

        vm.Settings = new AppSettings { SshConfirmAgentSigning = true };

        Assert.True(vm.ShowAgentConfirmCoverageWarning);
        Assert.False(vm.IsDirty);
    }
}
