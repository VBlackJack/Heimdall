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
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins that the diagram editor writes the document through the atomic writer and discards the
/// draft only after that write returned.
/// </summary>
public sealed class DiagramSaveAtomicSourceTests
{
    private const string Signature = "private bool WriteDocument(";

    [Fact]
    public void TheDocumentWrite_GoesThroughTheAtomicWriter()
    {
        Assert.Equal(
            "DiagramDraftStore.WriteUserDocument(path, xml);",
            StatementAt(["try"], "DiagramDraftStore.WriteUserDocument("));
    }

    [Fact]
    public void TheDraftDiscard_SitsInTheSameTryAsTheWrite_SoAFailedSaveKeepsTheDraft()
    {
        Assert.Equal(
            "_drafts.Discard(path);",
            StatementAt(["try"], "_drafts.Discard("));
    }

    private static string StatementAt(string[] enclosingAnchors, string callAnchor)
    {
        string raw = File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", "DiagramEditorView.xaml.cs"));
        string rawMethod = ViewSource.HandlerBody(raw, Signature);
        string logicMethod = ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(raw), Signature);

        string[] chain = [.. enclosingAnchors, callAnchor];
        string fromCall = SourceStatements.AssertStatementChain(logicMethod, chain);

        string rawFromCall = rawMethod[(rawMethod.Length - fromCall.Length)..];
        string statement = rawFromCall[..(fromCall.Split(';')[0].Length + 1)];
        return string.Join(' ', statement.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
