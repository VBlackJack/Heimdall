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
using Heimdall.App.ViewModels.Session;

namespace Heimdall.App.Tests;

/// <summary>
/// The connected status of a session carries the connect warning and then the notice of an edit
/// kept for the reconnect, which the status would otherwise overwrite.
/// </summary>
public sealed class SessionCoordinatorConnectedTextTests
{
    private const string Connected = "Connected to: srv01";
    private const string Warning = "Port forward failed.";
    private const string Notice = "1 unsaved edit was kept.";

    [Theory]
    [InlineData(null, null, Connected)]
    [InlineData("", "", Connected)]
    [InlineData(Warning, null, Connected + " " + Warning)]
    [InlineData(null, Notice, Connected + ". " + Notice)]
    [InlineData("", Notice, Connected + ". " + Notice)]
    [InlineData(Warning, Notice, Connected + " " + Warning + " " + Notice)]
    public void TheConnectedText_IsConnectedThenWarningThenNotice_EachOnlyWhenPresent(
        string? warning,
        string? notice,
        string expected)
    {
        Assert.Equal(expected, SessionCoordinator.ComposeConnectedText(Connected, warning, notice));
    }

    [Fact]
    public void TheConnectedStatus_TakesTheNoticeThroughEditRecovery_AndHandsItToTheComposer()
    {
        string method = Regex.Replace(
            SourceStatements.Method(
                SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"),
                "private string ComposeConnectedStatus("),
            @"\s+",
            string.Empty);

        SourceStatements.AssertStatementChain(
            method,
            "string?keptNotice=(_embeddedSessionManagerasEmbeddedSessionManager)?.EditRecovery?.TakeReconnectNoticeSuffix(profileId);"
            + "returnComposeConnectedText(connected,warning,keptNotice);");
    }
}
