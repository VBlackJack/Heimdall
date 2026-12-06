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

namespace Heimdall.App.Tests;

/// <summary>
/// Both privileged connections of the editor (the read at open, the write at save) probe the login
/// shell before they send a command line through it. Read from source: reaching either needs an
/// authenticated client against a real server.
/// </summary>
public sealed class RemoteFileEditorLoginShellProbeSourceTests
{
    private const string Probe = "await EnsureLoginShellSupportedAsync(sshClient, ct)";
    private const string Connect = "await SshConnectionFactory.ConnectWithCancellationAsync(sshClient, ct)";

    [Fact]
    public void TheSudoRead_ProbesRightAfterItsConnectAndBeforeAnyCommand()
    {
        string logic = SourceStatements.Method(EditorLogic(), "private async Task EditFileSudoCoreAsync(");

        string probed = SourceStatements.AssertStatementChain(logic, "try", Connect, Probe);

        Assert.True(
            probed.IndexOf("PrivilegedFileTransfer.ExecuteCommandAsync(", StringComparison.Ordinal) > Probe.Length,
            "a command is sent before the probe");
    }

    [Fact]
    public void TheSudoSave_ProbesRightAfterItsConnectAndBeforeAnyCommand()
    {
        string logic = SourceStatements.Method(EditorLogic(), "internal static async Task<RemoteFileStamp?> UploadWithSudoAsync(");

        string probed = SourceStatements.AssertStatementChain(logic, Connect, Probe);

        Assert.True(
            probed.IndexOf("PrivilegedFileTransfer.Execute", StringComparison.Ordinal) > Probe.Length,
            "a command is sent before the probe");
    }

    private static string EditorLogic()
        => SourceStatements.Logic("src", "Heimdall.Sftp", "RemoteFileEditor.cs");
}
