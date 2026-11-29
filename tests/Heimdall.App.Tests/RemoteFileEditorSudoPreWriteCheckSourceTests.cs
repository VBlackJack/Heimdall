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

using Heimdall.App.Tests.Views.EmbeddedRdp;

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

        // The check is a step of the block the connection opens, and it refuses a change from inside.
        string check = SourceStatements.AssertStatementChain(logic, Connect, "if (checkStamp)");
        SourceStatements.AssertStatementChain(
            check,
            "if (RemoteFileConflictCheck.IsConflict(expected, current))",
            "throw new RemoteFileChangedException();");

        // Inside the check, the stamp is read first; after the check, the write follows.
        string insideCheck = BlockText(check);
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                insideCheck,
                "PrivilegedCommandResult before = await PrivilegedFileTransfer.ExecuteCommandAsync("),
            "the stamp is read inside the check");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                AfterStatement(insideCheck, "PrivilegedCommandResult before = await PrivilegedFileTransfer.ExecuteCommandAsync("),
                "if (RemoteFileConflictCheck.IsConflict(expected, current))"),
            "the change is judged after the stamp was read");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                "{" + check[(check.IndexOf(insideCheck, StringComparison.Ordinal) + insideCheck.Length)..],
                "await using var fileStream"),
            "the write comes after the check");
    }

    /// <summary>The text of the first block of <paramref name="scope"/>, braces included.</summary>
    private static string BlockText(string scope)
    {
        int start = scope.IndexOf('{');
        int depth = 0;
        for (int index = start; index < scope.Length; index++)
        {
            depth += scope[index] == '{' ? 1 : scope[index] == '}' ? -1 : 0;
            if (depth == 0)
            {
                return scope[start..(index + 1)];
            }
        }

        throw new InvalidOperationException("The block is not closed.");
    }

    /// <summary>The block text with everything up to the end of the named statement removed.</summary>
    private static string AfterStatement(string block, string statement)
    {
        int at = block.IndexOf(statement, StringComparison.Ordinal);
        Assert.True(at >= 0, "the statement is missing");
        return "{" + block[(block.IndexOf(';', at) + 1)..];
    }

    [Fact]
    public void TheFirstSudoSave_AsksForTheCheckWheneverTheSessionRecordsAStamp()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.Sftp", "RemoteFileEditor.cs"),
            SaveSignature);

        SourceStatements.AssertStatementChain(
            logic,
            "try",
            "stamp = await UploadSudoAndReportAsync(session, checkStamp: session.Baseline is not null, ct)");
    }
}
