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
/// Guards the shell entry points that leave the Settings tab (About tab selection and sidebar tool
/// launch) so unsaved settings are checked before any tab switch or tool launch runs.
/// </summary>
public sealed class MainWindowSettingsGuardSourceTests
{
    private const string AboutHandlerSignature =
        "private async void OnAboutTabChecked(object sender, RoutedEventArgs e)";

    private const string SidebarToolHandlerSignature =
        "private async void OnSidebarToolsSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)";

    private const string TryStatement = "try";

    private const string AboutGuardStatement =
        "if (!await CheckUnsavedSettingsAsync()) { TabSettings.IsChecked = true; return; }";

    private const string SwitchAboutStatement = "SwitchToTab(ShellTab.About);";

    private const string RefreshAboutStatement = "PopulateAboutSection();";

    private const string SidebarGuardStatement = "if (!await CheckUnsavedSettingsAsync()) { ClearSidebarToolSelection(item); return; }";

    private const string SelectSessionsStatement = "TabSessions.IsChecked = true;";

    [Fact]
    public void OnAboutTabChecked_GuardsUnsavedSettingsBeforeSwitchingToAbout()
    {
        string body = ReadHandlerLogic(AboutHandlerSignature);
        string tryScope = SourceStatements.AssertStatementChain(body, TryStatement);

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(tryScope, AboutGuardStatement),
            "OnAboutTabChecked does not check unsaved settings as a step of its try block.");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(tryScope, SwitchAboutStatement),
            "OnAboutTabChecked does not switch to the About tab as a step of its try block.");
        Assert.True(
            tryScope.IndexOf(AboutGuardStatement, StringComparison.Ordinal)
                < tryScope.IndexOf(SwitchAboutStatement, StringComparison.Ordinal),
            "OnAboutTabChecked switches to the About tab before checking unsaved settings.");
    }

    /// <summary>
    /// The counts and the version line are plain texts, so the page is filled again each time it
    /// is shown; filled once at startup it keeps the figures of an empty inventory.
    /// </summary>
    [Fact]
    public void OnAboutTabChecked_FillsTheAboutPageAgainOnceItIsShown()
    {
        string body = ReadHandlerLogic(AboutHandlerSignature);
        string tryScope = SourceStatements.AssertStatementChain(body, TryStatement);

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(tryScope, RefreshAboutStatement),
            "OnAboutTabChecked does not fill the About page as a step of its try block.");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(tryScope, SwitchAboutStatement),
            "OnAboutTabChecked does not switch to the About tab as a step of its try block.");
        Assert.True(
            tryScope.IndexOf(SwitchAboutStatement, StringComparison.Ordinal)
                < tryScope.IndexOf(RefreshAboutStatement, StringComparison.Ordinal),
            "OnAboutTabChecked fills the About page before showing it.");
    }

    [Fact]
    public void OnSidebarToolsSelectedItemChanged_GuardsUnsavedSettingsBeforeSelectingSessionsTab()
    {
        string body = ReadHandlerLogic(SidebarToolHandlerSignature);
        string tryScope = SourceStatements.AssertStatementChain(body, TryStatement);

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(tryScope, SidebarGuardStatement),
            "OnSidebarToolsSelectedItemChanged does not check unsaved settings as a step of its try block.");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(tryScope, SelectSessionsStatement),
            "OnSidebarToolsSelectedItemChanged does not select TabSessions as a step of its try block.");
        Assert.True(
            tryScope.IndexOf(SidebarGuardStatement, StringComparison.Ordinal)
                < tryScope.IndexOf(SelectSessionsStatement, StringComparison.Ordinal),
            "OnSidebarToolsSelectedItemChanged selects TabSessions before checking unsaved settings.");
    }

    private static string ReadHandlerLogic(string signature)
    {
        string source = File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml.cs"));
        return ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(source), signature);
    }
}
