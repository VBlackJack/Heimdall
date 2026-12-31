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
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// The SFTP pane beside a session signs in with the password the vault found for the session.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    [Theory]
    [InlineData(null, "sealed-by-vault")]
    [InlineData("sealed-saved", "sealed-saved")]
    public async Task SftpCompanion_UsesTheSavedPasswordElseTheOneOfTheConnection(string? saved, string expected)
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto inventory = harness.CreateServer("SSH");
        inventory.SshPasswordEncrypted = saved;
        await harness.Main.ReloadConfigurationAsync(CompanionSettings());
        harness.Main.Session.CompanionProfileSource = _ => inventory;
        ServerProfileDto connectionCopy = inventory.CloneFaithfully();
        connectionCopy.SshPasswordEncrypted = saved ?? "sealed-by-vault";
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ControlledProtocolHandler sftp = harness.GetHandler("SFTP");
        ssh.Result.SetResult(SuccessWithTerminalSession());

        await harness.RunPipelineAsync(connectionCopy, "vault-companion").WaitAsync(TestTimeout);
        await sftp.Started.Task.WaitAsync(TestTimeout);

        Assert.Equal(expected, sftp.LastServer!.SshPasswordEncrypted);
        Assert.Equal(saved, inventory.SshPasswordEncrypted);
        sftp.Result.SetResult(Refused());
    }
}
