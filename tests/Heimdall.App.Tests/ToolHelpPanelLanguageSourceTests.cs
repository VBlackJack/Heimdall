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
/// An open help panel is written again on a language change. Read as source: two of these views
/// tell the dispatcher to do it, which a test cannot pump without starting the application.
/// </summary>
public sealed class ToolHelpPanelLanguageSourceTests
{
    private const string Visible = "if (HelpPanel.Visibility == Visibility.Visible)";
    private const string Write = "TxtHelpContent.Text = L(";

    [Theory]
    [InlineData("HttpHeaderAnalyzerView.xaml.cs", "ToolHelpHTTPHEADERS", false)]
    [InlineData("SshServerAuditView.xaml.cs", "ToolHelpSSHSERVERAUDIT", false)]
    [InlineData("SshKeyGeneratorView.xaml.cs", "ToolHelpSSHKEY", true)]
    [InlineData("SshConfigGeneratorView.xaml.cs", "ToolHelpSSHCONFIG", true)]
    public void AnOpenHelpPanel_FollowsTheLanguage(string file, string key, bool insideABlockBody)
    {
        string source = File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", file));
        const string handler = "private void OnLocaleChanged(";
        string logic = ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(source), handler);
        string[] chain = insideABlockBody
            ? ["Dispatcher.BeginInvoke(", Visible, Write]
            : [Visible, Write];

        SourceStatements.AssertStatementChain(logic, chain);
        Assert.Contains($"L(\"{key}\")", ViewSource.HandlerBody(source, handler), StringComparison.Ordinal);
    }
}
