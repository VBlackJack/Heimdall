/*
 * Copyright 2027 Julien Bombled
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

namespace Heimdall.App.Tests.Views.EmbeddedRdp;

/// <summary>
/// Reads the view's source to confirm the gateway rule is consulted where the watcher starts
/// and where the watchdog stage is chosen.
/// </summary>
/// <remarks>
/// The rule itself is tested on <c>RdpPromptFillPolicy.MayFill</c>, and what the view does for a
/// gateway profile on a real view in <see cref="RdpSessionSurfaceTests"/>.
/// </remarks>
public sealed class RdpGatewayPromptViewTests
{
    private const string GuardHead = "if (!RdpPromptFillPolicy.MayFill(_server?.RdpGateway))";
    private const string Rule = "bool mayFillPrompt = RdpPromptFillPolicy.MayFill(_server.RdpGateway);";

    [Fact]
    public void TheGuardOpensTheStarterAndReturnsBeforeTheLauncher()
    {
        const string cancel = "CancelAutofill();";
        const string forget = "_autofillRetryContext = null;";
        const string onViewThread = "Dispatcher.Invoke(() =>";
        const string hide = "UpdateAutofillState(RdpAutofillState.None);";
        const string arm = "ArmStageTwoConnectWatchdog";
        const string logger = "FileLogger";
        const string leave = "return;";
        const string launch = "_ = RdpAutofillLauncher.StartAsync(";

        string logic = ViewSource.HandlerLogic("private void StartCredentialAutofill(");

        Assert.StartsWith(GuardHead, logic.Split('{', 2)[1].TrimStart(), StringComparison.Ordinal);
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, GuardHead), "no guard");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, launch), "no launcher call");

        int head = logic.IndexOf(GuardHead, StringComparison.Ordinal);
        string guard = Block(logic[head..]);
        Assert.True(ViewSource.IsStatementOfTheMethodBody(guard, cancel), "the watcher is not cancelled");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(guard, forget), "the retry is not forgotten");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(guard, onViewThread), "no view thread call");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(guard, leave), "the guard does not return");

        string invoked = Block(guard[guard.IndexOf(onViewThread, StringComparison.Ordinal)..]);
        Assert.True(ViewSource.IsStatementOfTheMethodBody(invoked, hide), "the status is not cleared");

        // The connect attempt arms the stage and writes the log line, for every gateway profile.
        // The starter runs only with a stored password, so doing either here would show it.
        Assert.DoesNotContain(arm, guard, StringComparison.Ordinal);
        Assert.DoesNotContain(logger, guard, StringComparison.Ordinal);

        Assert.True(
            head + guard.Length < logic.IndexOf(launch, StringComparison.Ordinal),
            "the guard must end before the launcher call");
    }

    [Fact]
    public void AGatewayProfileWaitsForATypedSignIn()
    {
        string logic = ViewSource.HandlerBody(
            ViewSource.HandlerLogic("private void RunConnectAttempt(int attempt)"), "try");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, Rule), "the rule is not read");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                logic,
                "WaitForTypedSignIn(awaitingTypedSignIn || !mayFillPrompt);"),
            "the watchdog stage must take the gateway rule into account");
    }

    [Fact]
    public void AGatewayProfileIsLoggedWhateverThePassword()
    {
        const string signature = "private void RunConnectAttempt(int attempt)";
        const string logHead = "if (!mayFillPrompt)";

        string logic = ViewSource.HandlerBody(ViewSource.HandlerLogic(signature), "try");

        // A statement of the try block itself, so no test of the password stands around it.
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, Rule), "the rule is not read");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, logHead), "no log for a gateway");

        // Blanking keeps every offset, so the same span of the source holds the literals.
        string source = ViewSource.HandlerBody(ViewSource.HandlerBody(signature), "try");
        int head = logic.IndexOf(logHead, StringComparison.Ordinal);
        string written = source.Substring(head, Block(logic[head..]).Length);

        Assert.Equal(
            "if (!mayFillPrompt) { Core.Logging.FileLogger.Info( "
                + "$\"RDP prompts left to the user: the profile names an RD Gateway "
                + "{Core.Logging.LogIdentity.Profile(_server.InventoryProfileId)}\"); }",
            string.Join(' ', written.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }

    /// <summary>The text up to the brace closing the first block of <paramref name="text"/>.</summary>
    private static string Block(string text)
    {
        int depth = 0;
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] == '{')
            {
                depth++;
            }
            else if (text[index] == '}' && --depth == 0)
            {
                return text[..(index + 1)];
            }
        }

        Assert.Fail("The guard opens no block.");
        return string.Empty;
    }
}
