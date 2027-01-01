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

using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// Native OpenSSH and external PuTTY cannot be given a password: neither the editor nor the vault
/// lookup may behave as if they were.
/// </summary>
public sealed class SshModeStoredPasswordTests
{
    [Theory]
    [InlineData("OpenSsh", "", "x", false, "ServerDialogSshAuthHintPasswordNotSent")]
    [InlineData("External", "", "x", false, "ServerDialogSshAuthHintPasswordNotSent")]
    [InlineData("OpenSsh", @"C:\keys\id", "", false, "ServerDialogSshAuthHintKeyNotSent")]
    [InlineData("External", "", "", true, "ServerDialogSshAuthHintCredentialProviderNotSent")]
    public void SshAuthHint_FollowsTheModeAndIsRaisedWhenItChanges(
        string mode,
        string keyPath,
        string password,
        bool vault,
        string expectedKey)
    {
        ServerDialogViewModel vm = new()
        {
            ConnectionType = "SSH",
            SshKeyPath = keyPath,
            SshPassword = password,
            Settings = new AppSettings { UseExternalCredentialProvider = vault }
        };
        List<string> raised = [];
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");

        vm.SshMode = mode;

        Assert.Contains(nameof(ServerDialogViewModel.SshAuthHint), raised);
        Assert.Equal(expectedKey, vm.SshAuthHint);
    }

    // The SSH and SFTP credential cards are one: a protocol switch must refresh the hint.
    [Fact]
    public void SshAuthHint_IsRaisedAndFollowsTheProtocolWhenItChanges()
    {
        ServerDialogViewModel vm = new()
        {
            ConnectionType = "SSH",
            SshPassword = "x",
            SshMode = "External",
        };
        List<string> raised = [];
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");

        vm.ConnectionType = "SFTP";

        Assert.Contains(nameof(ServerDialogViewModel.SshAuthHint), raised);
        Assert.Equal("ServerDialogSshAuthHintPassword", vm.SshAuthHint);
    }

    [Theory]
    [InlineData("OpenSsh")]
    [InlineData("External")]
    public void GetCredentialTarget_SshModeThatTakesNoPassword_MakesThePasswordOptional(string mode)
    {
        ServerProfileDto dto = new()
        {
            ConnectionType = "SSH",
            SshMode = mode,
            SshPasswordEncrypted = null
        };

        var target = ServerListViewModel.GetCredentialTarget(dto);

        Assert.NotNull(target);
        Assert.True(target!.Value.PasswordOptional);
    }
}
