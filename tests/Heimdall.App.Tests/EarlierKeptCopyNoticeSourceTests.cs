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
using System.Text.Json;
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The wiring of the earlier-copy notice in the SFTP view, read from source because the view needs
/// a desktop, and the three locale files that word it.
/// </summary>
public sealed class EarlierKeptCopyNoticeSourceTests
{
    private static readonly string[] Keys =
    [
        "RecoveredExternalEarlierCopyStoredStatus",
        "RecoveredExternalEarlierCopyKeptStatus",
    ];

    private static string ViewLogic()
        => SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");

    private static string Flat(string text) => Regex.Replace(text, @"\s+", string.Empty);

    private static string Method(string signature) => Flat(SourceStatements.Method(ViewLogic(), signature));

    [Fact]
    public void TheLookupStartsBetweenTheRejectionCheckAndTheOpenCount_AndTheJoinComesRightBeforeTheStatus()
    {
        string open = Method("private async Task<bool> OpenInExternalEditorAsync(");
        const string rejection = "if(_externalEditorRejectionKeyis{}rejectionKey)";
        const string refresh = "RefreshKeeperContext();";
        const string start = "EarlierCopyLookup?earlier=StartEarlierCopyLookup(fullPath);";
        const string count = "_=Interlocked.Increment(ref_externalOpensInFlight);";
        Assert.True(ViewSource.IsStatementOfTheMethodBody(open, rejection), "the rejection check is a step of the open");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(open, refresh), "the context is refreshed by the open");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(open, start), "the lookup is started by the open");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(open, count), "the open is counted");
        Assert.True(
            open.IndexOf(rejection, StringComparison.Ordinal) < open.IndexOf(refresh, StringComparison.Ordinal)
            && open.IndexOf(refresh, StringComparison.Ordinal) < open.IndexOf(start, StringComparison.Ordinal)
            && open.IndexOf(start, StringComparison.Ordinal) < open.IndexOf(count, StringComparison.Ordinal),
            "the context is refreshed and the lookup started after the rejection check and before the open count");

        _ = SourceStatements.AssertStatementChain(
            open,
            "try",
            "awaitJoinEarlierCopyNoticeAsync(earlier,fullPath,name);ShowEditingStatus(name);returntrue;");
    }

    [Fact]
    public void TheLookupSkipsAFileThatIsAlreadyOpen_AndNeverBlocksTheUiThread()
    {
        string start = Method("private EarlierCopyLookup? StartEarlierCopyLookup(");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                start,
                "if(context.ProfileId.Length==0||_editor.GetActiveEdits().Contains(fullPath,StringComparer.Ordinal))"),
            "a file that is already open is skipped");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(start, "ExternalKeeperContextcontext=ReadKeeperContext();"),
            "the context is read once");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(start, "Task<EarlierKeptCopy>lookup=recovery.FindEarlierKeptCopyAsync("),
            "the lookup runs through the recovery service");

        string join = Method("private async Task JoinEarlierCopyNoticeAsync(");
        _ = SourceStatements.AssertStatementChain(join, "try", "found=awaitearlier.Task.WaitAsync(EarlierCopyLookupBudget);");

        string open = Method("private async Task<bool> OpenInExternalEditorAsync(");
        foreach (string text in new[] { start, join, open })
        {
            Assert.DoesNotContain(".Result", text, StringComparison.Ordinal);
            Assert.DoesNotContain(".Wait(", text, StringComparison.Ordinal);
            Assert.DoesNotContain(".GetResult()", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheSentenceNamesTheFileByItsNameNeverItsPath()
    {
        string join = Method("private async Task JoinEarlierCopyNoticeAsync(");
        const string notice = "stringnotice=LF(";
        Assert.True(ViewSource.IsStatementOfTheMethodBody(join, notice), "the join words the sentence with LF");
        string statement = join[join.IndexOf(notice, StringComparison.Ordinal)..].Split(';')[0] + ";";
        Assert.EndsWith(",name);", statement, StringComparison.Ordinal);
        Assert.DoesNotContain("fullPath", statement, StringComparison.Ordinal);
    }

    [Fact]
    public void TheKeeperFilesAFileUnderTheHostItWasOpenedFrom_AndTheContextIsRefreshedWhenOpening()
    {
        string init = Method("public void InitializeSession(");
        _ = SourceStatements.AssertStatementChain(
            init,
            "if(EditRecovery is not null)".Replace(" ", string.Empty),
            "_keeperHost=sshParams?.LogicalHost??sshParams?.Host??string.Empty;");
        Assert.DoesNotContain("_keeperHost=sshParams?.LogicalHost??operationHost", init, StringComparison.Ordinal);

        string owning = Method("public void SetOwningPane(");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(owning, "RefreshKeeperContext();"),
            "the owning pane refreshes the keeper context");
        Assert.DoesNotContain("_keeperProfileId=", owning, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTwoSentences_ExistInEveryLanguage_WithOneOperand_NoOptionalPlural_AndEscapedAccents()
    {
        foreach (string language in new[] { "en", "fr", "es" })
        {
            string path = Path.Combine(ViewSource.RepoRoot(), "locales", language + ".json");
            string raw = File.ReadAllText(path);
            using JsonDocument document = JsonDocument.Parse(raw);
            foreach (string key in Keys)
            {
                Assert.True(document.RootElement.TryGetProperty(key, out JsonElement value), $"{language} lacks {key}");
                string text = value.GetString() ?? string.Empty;
                Assert.Equal(1, Regex.Count(text, Regex.Escape("{0}")));
                Assert.DoesNotContain("(s)", text, StringComparison.Ordinal);

                string line = raw.Split('\n').Single(l => l.Contains("\"" + key + "\"", StringComparison.Ordinal));
                Assert.True(line.All(c => c < 128), $"{language} {key} carries a raw non-ASCII character");
            }
        }
    }
}
