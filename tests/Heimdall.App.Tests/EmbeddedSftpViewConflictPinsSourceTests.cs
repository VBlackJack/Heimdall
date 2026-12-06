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
/// Details of the conflict handling in the SFTP view that no test can reach without a desktop: the
/// safe default of the question, the cap on a reload download, and the road a reload takes. Read
/// from source.
/// </summary>
public sealed class EmbeddedSftpViewConflictPinsSourceTests
{
    [Fact]
    public void TheAnswerIndexes_AreOverwriteFirstAndReloadSecond()
    {
        Assert.Equal(0, ConstantOf("EditConflictOverwriteIndex"));
        Assert.Equal(1, ConstantOf("EditConflictReloadIndex"));
    }

    [Fact]
    public void TheQuestion_OffersOverwriteThenReload_AndEnterIsNeverOverwrite()
    {
        string raw = File.ReadAllText(ViewPath());
        string method = Flatten(ViewSource.HandlerBody(
            raw,
            "private async Task<RemoteEditConflictChoice> ResolveEditConflictAsync("));

        // Whitespace is removed on both sides, so the statements are compared as written, not as laid out.
        string asked = Flatten("Task<int?> pending = await Dispatcher.InvokeAsync(() => dialogService.ShowChoiceAsync("
            + "L(\"SftpEditConflictTitle\"), LF(\"SftpEditConflictMessage\", fileName), "
            + "[L(\"SftpEditConflictOverwrite\"), L(\"SftpEditConflictReload\")], "
            + "EditConflictReloadIndex, L(\"BtnCancel\")), System.Windows.Threading.DispatcherPriority.Normal, ct);");
        string mapped = Flatten("case EditConflictOverwriteIndex: return RemoteEditConflictChoice.Overwrite; "
            + "case EditConflictReloadIndex: return RemoteEditConflictChoice.Reload;");

        SourceStatements.AssertStatementChain(method, "try", "try", asked);
        SourceStatements.AssertStatementChain(method, "try", "switch(picked)", mapped);
    }

    [Fact]
    public void TheInlineReloadDownload_IsCappedLikeTheFirstOpen()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
        string reload = SourceStatements.Method(logic, "private async Task<InlineReload?> ReloadInlineDocumentAsync(");

        SourceStatements.AssertStatementChain(
            reload,
            "try",
            "try",
            "browser.TransferProgress += EnforceInlineEditDownloadLimit;",
            "await browser.DownloadFileAsync(remotePath, localPath, overwrite: true, downloadCancellation.Token);");
        SourceStatements.AssertStatementChain(
            reload,
            "try",
            "try",
            "finally",
            "browser.TransferProgress -= EnforceInlineEditDownloadLimit;");
        SourceStatements.AssertStatementChain(
            reload,
            "try",
            "catch (OperationCanceledException) when (Volatile.Read(ref downloadExceededSizeLimit) != 0)",
            "ShowInlineEditFileTooLarge(fileName);");
    }

    [Fact]
    public void AReloadOfAPlainEdit_TakesTheRoadOfTheFirstOpen()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
        string reload = SourceStatements.Method(logic, "private async Task ReloadEditedFileAsync(");
        string first = SourceStatements.Method(logic, "private async Task EditFileExternalAsync(");
        string open = SourceStatements.Method(logic, "private async Task<bool> OpenInExternalEditorAsync(");

        SourceStatements.AssertStatementChain(
            reload,
            "try",
            "if (!isSudo)",
            "if (!await OpenInExternalEditorAsync(remotePath, fileName))");
        Assert.DoesNotContain("editor.EditFileAsync(", reload, StringComparison.Ordinal);
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(first, "_ = await OpenInExternalEditorAsync(file.FullPath, file.Name);"),
            "the first open goes through the shared open");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(open, "if (_externalEditorRejectionKey is { } rejectionKey)"),
            "the shared open refuses a shell as the editor");
        SourceStatements.AssertStatementChain(
            open,
            "try",
            "catch (Exception ex) when (_sshParams is not null && EmbeddedSftpViewModel.IsPermissionDenied(ex))",
            "await _viewModel.RequireSudoAsync(");
    }

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    private static int ConstantOf(string name)
        => (int)(typeof(Heimdall.App.Views.EmbeddedSftpView)
            .GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            ?? throw new InvalidOperationException(name)).GetRawConstantValue()!;

    private static string ViewPath()
        => Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
}
