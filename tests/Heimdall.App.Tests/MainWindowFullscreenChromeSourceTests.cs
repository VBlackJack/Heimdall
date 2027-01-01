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

namespace Heimdall.App.Tests;

/// <summary>
/// Full screen writes local values on the session tab strip. What it writes on the way in has to
/// be taken off on the way out, or the style and its triggers stay overridden.
/// </summary>
public sealed class MainWindowFullscreenChromeSourceTests
{
    private const string ToggleSignature = "private void ToggleFullscreen()";

    private const string ExitBranch = "if (_uiState.IsFullscreen)";

    private const string NotifySignature = "private void NotifyEmbeddedViewsFullscreen(bool isFullscreen)";

    /// <summary>
    /// The folder headers are a row of their own, outside the strip whose panel is hidden, so the
    /// same decision has to reach the view model that shows the row.
    /// </summary>
    [Fact]
    public void TheFolderHeaderRowFollowsTheHiddenStrip()
    {
        string body = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "MainWindow.WindowUI.cs"),
            NotifySignature);

        SourceStatements.AssertStatementChain(
            body,
            "bool hideTabStrip = isFullscreen && vm.Connection.ActiveSessions.Count <= 1;");
        SourceStatements.AssertStatementChain(body, "vm.Connection.IsTabStripHiddenInFullscreen = hideTabStrip;");
        SourceStatements.AssertStatementChain(body, "if (hideTabStrip)");
    }

    private static string FirstBlockOf(string scope)
    {
        int depth = 0;
        for (int index = 0; index < scope.Length; index++)
        {
            if (scope[index] == '{')
            {
                depth++;
            }
            else if (scope[index] == '}' && --depth == 0)
            {
                return scope[..(index + 1)];
            }
        }

        throw new InvalidOperationException("The scope holds no closed block.");
    }

    [Theory]
    [InlineData("SessionTabControl.ClearValue(System.Windows.Controls.Control.PaddingProperty);")]
    [InlineData("SessionTabControl.ClearValue(FrameworkElement.MarginProperty);")]
    public void LeavingFullscreen_GivesTheTabStripBackToItsStyle(string statement)
    {
        string body = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "MainWindow.WindowUI.cs"),
            ToggleSignature);

        // Read inside the exit branch alone: written on the way in it would change nothing.
        string exitBranch = FirstBlockOf(SourceStatements.AssertStatementChain(body, ExitBranch));
        SourceStatements.AssertStatementChain(exitBranch, statement);
    }
}
