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
/// The privileged save reads the remote stamp on the connection that writes, and refuses to write
/// over a file that changed. Read from source: reaching it needs an authenticated client against a
/// real server, and deleting the check leaves every behavioural test green.
/// </summary>
public sealed class RemoteFileEditorSudoPreWriteCheckSourceTests
{
    private const string UploadSignature = "internal static async Task<RemoteFileStamp?> UploadWithSudoAsync(";
    private const string SaveSignature = "private async Task<SaveOutcome> SaveSudoAsync(";
    private const string Connect = "await SshConnectionFactory.ConnectWithCancellationAsync(sshClient, ct)";

    [Fact]
    public void TheSudoWrite_ReadsTheStampThenRefusesAChangeBeforeItWrites()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.Sftp", "RemoteFileEditor.cs"),
            UploadSignature);

        string refused = SourceStatements.AssertStatementChain(
            logic,
            Connect,
            "if (checkStamp)",
            "if (RemoteFileConflictCheck.IsConflict(expected, current))",
            "throw new RemoteFileChangedException();");

        int stat = logic.IndexOf("PrivilegedFileCommands.BuildNoFollowStatBody(", StringComparison.Ordinal);
        int throwAt = logic.IndexOf("throw new RemoteFileChangedException();", StringComparison.Ordinal);
        int write = logic.IndexOf("PrivilegedFileTransfer.ExecuteAtomicWriteAsync(", StringComparison.Ordinal);
        Assert.True(stat >= 0 && stat < throwAt, "the stamp is read before the change is refused");
        Assert.True(throwAt < write, "the change is refused before anything is written");
        Assert.False(string.IsNullOrEmpty(refused));
    }

    [Fact]
    public void TheFirstSudoSave_AsksForTheCheckWheneverTheSessionRecordsAStamp()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.Sftp", "RemoteFileEditor.cs"),
            SaveSignature);

        Assert.Contains(
            "UploadSudoAndReportAsync(session, checkStamp: session.Baseline is not null, ct)",
            logic,
            StringComparison.Ordinal);
    }
}
