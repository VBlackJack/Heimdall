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

using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The SFTP view gives the editor the means to ask about a changed file and to reopen one, and
/// takes them back on teardown. Read from source: the view needs a desktop. Without the resolver
/// the editor fails closed, so a missing wiring would not corrupt a file but would silently refuse
/// every conflicting save.
/// </summary>
public sealed class EmbeddedSftpViewConflictWiringSourceTests
{
    private const string InitializeSessionMember = "public void InitializeSession(";

    [Fact]
    public void InitializeSession_WiresTheResolverAndTheReloadHandler()
    {
        string logic = ViewLogic();
        string member = SourceStatements.Method(logic, InitializeSessionMember);

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(member, "_editor.ConflictResolver = ResolveEditConflictAsync;"),
            "the editor is given the conflict resolver");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(member, "_editor.ReloadRequested += OnEditorReloadRequested;"),
            "the editor's reload request reaches the view");
    }

    [Fact]
    public void TheSudoEditOpens_PassAnAuthorizerBuiltOnTheScopeOfTheOpen()
    {
        string logic = ViewLogic();

        int opens = CountOf(logic, "EditFileSudoAsync(");

        // One declaration, and one call at every open.
        Assert.True(opens >= 3, "the view opens a file as root in three places");
        Assert.Equal(opens + 1, CountOf(logic, "CreateSudoSaveAuthorizer("));
    }

    private static int CountOf(string text, string needle)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    private static string ViewLogic()
        => SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
}
