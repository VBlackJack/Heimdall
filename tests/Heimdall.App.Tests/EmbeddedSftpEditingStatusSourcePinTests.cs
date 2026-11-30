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
    private const string ReadyInline = "UpdateStatus(L(\"SftpStatusReady\"));";
    private const string SudoEditRun =
        "await _privilegedActs.RunEditOpenAsync(file.FullPath, () => sudoEditor.EditFileSudoAsync("
        + "file.FullPath, sudoParams, CreateSudoSaveAuthorizer(file.FullPath, editScope)));";

    private static string Open() => Flatten(Body("private async Task<bool> OpenInExternalEditorAsync("));

    private static string Edit() => Flatten(Body("private async Task EditFileCoreAsync("));

    private static string Show() => Flatten(Body("internal bool ShowInlineEditor("));

    private static string Dismiss() => Flatten(Body("private void DismissInlineEditor("));

    private static string Body(string signature)
        => ViewSource.HandlerBody(File.ReadAllText(ViewPath()), signature);

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    [Fact]
    public void TheExternalOpen_ShowsEditingRightBeforeReturningTrue()
    {
        SourceStatements.AssertStatementChain(Open(), "try", Flatten(EditingExternal + "return true;"));
    }

    [Fact]
    public void TheInlineOpen_ShowsLoadingFirstAndNotEditing()
    {
        SourceStatements.AssertStatementChain(Edit(), Flatten("try{" + LoadingInline));
    }

    [Fact]
    public void TheInlineSudoBranch_ShowsEditingAfterTheExternalEditorIsOpen()
    {
        SourceStatements.AssertStatementChain(
            Edit(),
            "try",
            Flatten(PermissionDeniedCatch),
            Flatten("if (_editor is not null)"),
            Flatten(SudoEditRun + EditingInline + "CleanupEditTempDir(tempPath); return;"));
    }

    [Fact]
    public void ShowingTheInlineEditor_RestoresTheReadyStatus()
    {
        SourceStatements.AssertStatementChain(Show(), Flatten(ReadyInline));
    }

    [Fact]
    public void DismissingTheInlineEditor_RestoresTheReadyStatusUnlessTheViewIsDisposed()
    {
        SourceStatements.AssertStatementChain(Dismiss(), Flatten("if (!_disposed)"), Flatten(ReadyInline));
    }

    private static string ViewPath()
        => Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
}
