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

namespace Heimdall.App.Tests;

/// <summary>
/// Where the inline save handler and the reload report their failures, read from source: the
/// handler needs a desktop to run, so what can be pinned is that every failure goes through the
/// reporter and returns.
/// </summary>
public sealed class InlineSaveFailureSourcePinTests
{
    private const string HandlerStart = "editorView.SaveRequested += async (_, savedContent) =>";

    private const string HandlerEnd = "editorView.CloseRequested += () =>";

    [Fact]
    public void EveryFailureOfTheInlineSave_GoesThroughTheReporter_AndReturnsFalse()
    {
        string handler = SaveHandler();

        // The four sites: the local write, the refusal to run as root, the sudo upload, the rest.
        foreach (string variable in new[] { "localWriteEx", "notRunEx", "sudoEx", "uploadEx" })
        {
            Assert.Single(
                Regex.Matches(handler, @"ReportInlineSaveFailure\(" + variable + @"\);\s*return false;"));
        }

        Assert.Equal(4, Regex.Matches(handler, @"ReportInlineSaveFailure\(").Count);

        // The old route, status line only, is gone from the handler.
        Assert.DoesNotContain("ShowError(", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("DescribeTransferError(", handler, StringComparison.Ordinal);

        SourceStatements.AssertStatementChain(
            handler,
            "try",
            "catch (Exception localWriteEx)",
            "ReportInlineSaveFailure(localWriteEx);");
    }

    [Fact]
    public void TheReportOfTheView_ReachesTheEditorAndTheStatusLine()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");

        Assert.Contains(
            "InlineSaveFailureReporter.Report(_viewModel, editorView.ReportSaveFailure, remotePath, failure);",
            Regex.Replace(logic, @"\s+", " "),
            StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedReload_IsShownInTheEditor_NotOnlyOnTheStatusLine()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
        string reload = SourceStatements.Method(logic, "private async Task<InlineReload?> ReloadInlineDocumentAsync(");

        SourceStatements.AssertStatementChain(
            reload,
            "catch (Exception ex)",
            "if (!_disposed && !ct.IsCancellationRequested)",
            "InlineSaveFailureReporter.Report(_viewModel, editorReport, remotePath, ex);");

        // Both ways a reload can be refused for size say so in the editor as well.
        Assert.Equal(2, Regex.Matches(reload, @"editorReport\(LF\(").Count);

        string handler = SaveHandler();
        Assert.Matches(@"ReloadInlineDocumentAsync\([^;]*editorView\.ReportSaveFailure\);", handler);
    }

    private static string SaveHandler()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
        int start = logic.IndexOf(HandlerStart, StringComparison.Ordinal);
        Assert.True(start >= 0, "the save handler was not found");
        int end = logic.IndexOf(HandlerEnd, start, StringComparison.Ordinal);
        Assert.True(end > start, "the end of the save handler was not found");
        return logic[start..end];
    }
}
