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

using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// Details of the release of an edit session that no test can reach without a desktop or a real
/// server: the question that is closed when its save is cancelled, the notice of an old editor
/// window, and the privileged stat that decides a save. Read from source.
/// </summary>
public sealed class RemoteFileEditorReleaseSourceTests
{
    [Fact]
    public void TheConflictQuestion_IsClosedWhenItsTokenIsCancelled()
    {
        string method = Flatten(SourceStatements.Method(
            ViewLogic(),
            "private async Task<RemoteEditConflictChoice> ResolveEditConflictAsync("));

        SourceStatements.AssertStatementChain(
            method,
            "try",
            "try",
            Flatten("using IDisposable choiceScope = dialogService.BeginCancellableChoice(ct);"));
    }

    [Fact]
    public void TheFileView_CarriesTheOldWindowNoticeIntoTheEditingStatusOfTheReopen()
    {
        string logic = ViewLogic();
        string init = SourceStatements.Method(logic, "public void InitializeSession(");
        string handler = Flatten(SourceStatements.Method(logic, "private void OnEditorPreviousCopyStillOpen("));

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(init, "_editor.PreviousCopyStillOpen += OnEditorPreviousCopyStillOpen;"),
            "the editor's notice reaches the view");
        SourceStatements.AssertStatementChain(
            handler,
            Flatten("if (Volatile.Read(ref _externalOpensInFlight) > 0)"),
            Flatten("while (!ReferenceEquals(Interlocked.CompareExchange(ref _keptNoticeForOpen, joined, waiting), waiting));"));
    }

    [Fact]
    public void ThePrivilegedSave_ReadsItsStampThroughTheHelperThatRefusesAFailedStat()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.Sftp", "RemoteFileEditor.cs"),
            "internal static async Task<RemoteFileStamp?> UploadWithSudoAsync(");

        SourceStatements.AssertStatementChain(
            logic,
            "await SshConnectionFactory.ConnectWithCancellationAsync(sshClient, ct)",
            "if (checkStamp)",
            "RemoteFileStamp? current = ParseSudoStatBeforeWrite(before);");
    }

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    private static string ViewLogic()
        => SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
}
