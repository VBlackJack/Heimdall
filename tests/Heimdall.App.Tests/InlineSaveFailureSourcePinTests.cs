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
/// Where the inline save handler and the reload report their failures, read from source: the
/// handler needs a desktop to run, so what can be pinned is that every failure is reported through
/// the reporter as a step of its catch block, and that the catch returns.
/// </summary>
/// <remarks>
/// Every anchor goes through <see cref="ViewSource.IsStatementOfTheMethodBody"/>, so a call folded
/// behind a term that is false by construction does not satisfy it. Whitespace is normalised to a
/// single space, never removed, so an anchor reads as the statement is written.
/// </remarks>
public sealed class InlineSaveFailureSourcePinTests
{
    private const string HandlerSignature = "editorView.SaveRequested += async (_, savedContent) =>";

    private const string ReloadSignature = "private async Task<InlineReload?> ReloadInlineDocumentAsync(";

    private const string WhenFilteredCatch =
        "catch (Exception uploadEx) when (_sshParams is not null && (EmbeddedSftpViewModel.IsPermissionDenied(uploadEx) || EmbeddedSftpViewModel.IsReplacementOnlyRootCanMake(uploadEx))) {";

    [Fact]
    public void TheLocalWriteFailure_IsReportedAndTheSaveReturnsFalse()
    {
        SourceStatements.AssertStatementChain(
            Handler(),
            "try",
            "catch (Exception localWriteEx) {",
            "ReportInlineSaveFailure(localWriteEx); return false;");
    }

    [Fact]
    public void TheRefusalToRunAsRoot_IsReportedAndTheSaveReturnsFalse()
    {
        SourceStatements.AssertStatementChain(
            Handler(),
            "try",
            WhenFilteredCatch,
            "catch (Exception notRunEx) {",
            "ReportInlineSaveFailure(notRunEx); return false;");
    }

    [Fact]
    public void TheSudoUploadFailure_IsReportedAndTheSaveReturnsFalse()
    {
        SourceStatements.AssertStatementChain(
            Handler(),
            "try",
            WhenFilteredCatch,
            "catch (Exception sudoEx) {",
            "ReportInlineSaveFailure(sudoEx); return false;");
    }

    [Fact]
    public void EveryOtherUploadFailure_IsReportedAndTheSaveReturnsFalse()
    {
        SourceStatements.AssertStatementChain(
            Handler(),
            "try",
            "catch (Exception uploadEx) {",
            "ReportInlineSaveFailure(uploadEx); return false;");
    }

    [Fact]
    public void TheHandler_NoLongerReportsOnTheStatusLineAlone()
    {
        // The handler ends where the close handler starts.
        string handler = Handler().Split("editorView.CloseRequested += () =>")[0];

        Assert.DoesNotContain("ShowError(", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("DescribeTransferError(", handler, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLocalReport_ReachesTheEditorAndTheStatusLine()
    {
        string local = ViewSource.HandlerBody(Logic(), "void ReportInlineSaveFailure(Exception failure)");

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                local,
                "InlineSaveFailureReporter.Report(_viewModel, editorView.ReportSaveFailure, remotePath, failure);"),
            "the local report hands the failure to the reporter with the editor's own report");
    }

    [Fact]
    public void AFailedReload_IsReportedToTheEditorByTheHandlerAndByTheReload()
    {
        SourceStatements.AssertStatementChain(
            Handler(),
            "try",
            "try { RemoteFileStamp? current",
            "if (RemoteFileConflictCheck.IsConflict(inlineBaseline, current)) {",
            "if (choice == RemoteEditConflictChoice.Reload) {",
            "InlineReload? reloaded = await ReloadInlineDocumentAsync( operationsBrowser, remotePath, localPath, file.Name, "
                + "inlineEditorCancellation, editorView.ReportSaveFailure);");

        SourceStatements.AssertStatementChain(
            Reload(),
            "catch (Exception ex) {",
            "if (!_disposed && !ct.IsCancellationRequested) {",
            "InlineSaveFailureReporter.Report(_viewModel, editorReport, remotePath, ex);");
    }

    [Fact]
    public void ARefusedReloadForSize_IsReportedToTheEditorOnBothRoads()
    {
        string reload = Reload();

        SourceStatements.AssertStatementChain(
            reload,
            "try",
            "catch (OperationCanceledException) when (Volatile.Read(ref downloadExceededSizeLimit) != 0) {",
            "ShowInlineEditFileTooLarge(fileName); editorReport(");
        SourceStatements.AssertStatementChain(
            reload,
            "try",
            "if (new FileInfo(localPath).Length > MaxInlineEditFileBytes) {",
            "ShowInlineEditFileTooLarge(fileName); editorReport(");
    }

    private static string Logic()
        => Regex.Replace(
            SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs"),
            @"\s+",
            " ");

    private static string Handler() => ViewSource.HandlerBody(Logic(), HandlerSignature);

    private static string Reload() => ViewSource.HandlerBody(Logic(), ReloadSignature);
}
