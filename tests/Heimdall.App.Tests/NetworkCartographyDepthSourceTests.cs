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
/// The view is read as source: initializing it opens the user's scan history and knowledge base.
/// </summary>
public sealed class NetworkCartographyDepthSourceTests
{
    private const string ApplyLocalizationSignature = "private void ApplyLocalization()";

    private const string ReadDepthStatement =
        "int selectedDepth = CmbDepth.SelectedIndex >= 0 ? CmbDepth.SelectedIndex : DefaultDepthIndex;";

    private const string ClearDepthStatement = "CmbDepth.Items.Clear();";
    private const string RestoreDepthStatement = "CmbDepth.SelectedIndex = selectedDepth;";
    private const string AddDepthCall = "CmbDepth.Items.Add(";

    // The comparison in the read statement is written with ">=", so it does not match.
    private const string DepthAssignment = "CmbDepth.SelectedIndex =";

    [Fact]
    public void ApplyLocalizationKeepsTheChosenDepth()
    {
        string source = File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", "NetworkCartographyView.xaml.cs"));
        string logic = ViewSource.HandlerBody(
            ViewSource.WithoutCommentsAndLiterals(source), ApplyLocalizationSignature);

        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, ReadDepthStatement), "the depth is not read");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, ClearDepthStatement), "the list is not cleared");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, RestoreDepthStatement), "the depth is not restored");

        int read = logic.IndexOf(ReadDepthStatement, StringComparison.Ordinal);
        int clear = logic.IndexOf(ClearDepthStatement, StringComparison.Ordinal);
        int restore = logic.IndexOf(RestoreDepthStatement, StringComparison.Ordinal);
        Assert.True(read < clear, "the depth is read after the list was cleared");
        Assert.True(clear < restore, "the depth is restored before the list is cleared");

        int lastAdd = logic.LastIndexOf(AddDepthCall, StringComparison.Ordinal);
        Assert.True(lastAdd < restore, "the depth is restored before the list is filled");
        Assert.DoesNotContain(
            DepthAssignment, logic.Remove(restore, RestoreDepthStatement.Length), StringComparison.Ordinal);
    }
}
