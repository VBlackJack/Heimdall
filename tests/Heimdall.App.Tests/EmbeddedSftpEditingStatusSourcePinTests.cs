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
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The editing status of the SFTP view is shown once the editor is open, not before the question
/// "Edit as root?" is answered. Read from source: the view cannot be driven without a desktop.
/// </summary>
public sealed class EmbeddedSftpEditingStatusSourcePinTests
{
    private const string EditingExternal = "UpdateStatus(LF(\"SftpStatusEditing\", name));";
    private const string EditingInline = "UpdateStatus(LF(\"SftpStatusEditing\", file.Name));";
    private const string LoadingInline = "UpdateStatus(L(\"SftpStatusLoading\"));";
    private const string PermissionDeniedCatch =
        "catch (Exception ex) when (_sshParams is not null && EmbeddedSftpViewModel.IsPermissionDenied(ex))";
    private const string SudoEditRun = "await _privilegedActs.RunEditOpenAsync(";

    private static string Open() => Body("private async Task<bool> OpenInExternalEditorAsync(");

    private static string Edit() => Body("private async Task EditFileCoreAsync(");

    private static string Body(string signature)
        => ViewSource.HandlerBody(File.ReadAllText(ViewPath()), signature);

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    [Fact]
    public void TheExternalOpen_ShowsEditingRightBeforeReturningTrue()
    {
        string fromEditing = SourceStatements.AssertStatementChain(Open(), "try", EditingExternal);

        Assert.StartsWith(Flatten(EditingExternal + "return true;"), Flatten(fromEditing), StringComparison.Ordinal);
    }

    [Fact]
    public void TheExternalOpen_ShowsEditingAfterTheSudoFallbackToo()
    {
        string open = Open();

        string fromEditing = SourceStatements.AssertStatementChain(open, "try", EditingExternal);
        string fromSudoRun = SourceStatements.AssertStatementChain(open, "try", PermissionDeniedCatch, SudoEditRun);

        Assert.True(
            fromSudoRun.Length > fromEditing.Length,
            "the editing status is shown before the sudo editor is opened.");
    }

    [Fact]
    public void TheInlineOpen_ShowsLoadingFirstAndNotEditing()
    {
        string edit = Edit();

        string fromTry = SourceStatements.AssertStatementChain(edit, "try");
        SourceStatements.AssertStatementChain(edit, "try", LoadingInline);

        Assert.StartsWith(Flatten("try{" + LoadingInline), Flatten(fromTry), StringComparison.Ordinal);
    }

    [Fact]
    public void TheInlineSudoBranch_ShowsEditingAfterTheExternalEditorIsOpen()
    {
        string edit = Edit();

        string fromEditing = SourceStatements.AssertStatementChain(
            edit,
            "try",
            PermissionDeniedCatch,
            "if (_editor is not null)",
            EditingInline);
        string fromSudoRun = SourceStatements.AssertStatementChain(
            edit,
            "try",
            PermissionDeniedCatch,
            "if (_editor is not null)",
            SudoEditRun);

        Assert.StartsWith(
            Flatten(EditingInline + "CleanupEditTempDir(tempPath);return;"),
            Flatten(fromEditing),
            StringComparison.Ordinal);
        Assert.True(
            fromSudoRun.Length > fromEditing.Length,
            "the editing status is shown before the sudo editor is opened.");
    }

    private static string ViewPath()
        => Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
}
