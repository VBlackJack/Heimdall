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

namespace Heimdall.App.Tests.Views.EmbeddedRdp;

/// <summary>
/// Reads the view's source to confirm the stored password is released only on the gate's say-so.
/// </summary>
/// <remarks>
/// Same style as <see cref="RdpLateConnectPolicyTests"/>: the view cannot be built in a test, so
/// the wiring is read from its code with comments and literals blanked. What this proves is that
/// the wiring exists in the right order; the rule itself is tested on
/// <c>RdpCertificateGate.MayHandStoredPassword</c>.
/// </remarks>
public sealed class RdpStoredPasswordGateViewTests
{
    private const string Field = "_storedPasswordMayBeSent";

    [Fact]
    public void TheFieldDefaultsToWithholding()
    {
        string code = ViewSource.WithoutCommentsAndLiterals(ViewSource.Code());

        // The member is read as a declaration of its own: HandlerBody fails when the text is absent,
        // so a declaration that gained an initializer (or was removed) no longer matches it.
        string declaration = ViewSource.HandlerBody(code, $"private bool {Field};");

        Assert.Equal($"private bool {Field};", declaration.TrimEnd());
        Assert.DoesNotContain($"{Field} = true;", code, StringComparison.Ordinal);
    }

    [Fact]
    public void TheVerdictIsStoredFromTheGateAfterEveryCheck()
    {
        string logic = ViewSource.HandlerLogic("private async Task StartVerifiedConnectAsync()");

        const string verdictHead = $"{Field} = authenticationLevel is int level";
        const string verdictCall = "RdpCertificateGate.MayHandStoredPassword(level, check.Outcome)";

        int reset = StatementOffset(logic, $"{Field} = false;");
        int check = NestedOffset(logic, "try", "check = await VerifyServerCertificateAsync();");
        int verdict = StatementOffset(logic, verdictHead);
        int connect = StatementOffset(
            logic,
            "_ = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => BeginConnect(attempt)));");

        // The verdict statement is the assignment itself, and the gate call is what it ends on:
        // a call folded behind another term, or left outside the assignment, ends it differently.
        string assignment = logic[verdict..].Split(';')[0];
        Assert.EndsWith(verdictCall, assignment.TrimEnd(), StringComparison.Ordinal);

        Assert.True(reset < check, "the field must be reset before the check runs");
        Assert.True(check < verdict, "the verdict must be taken from the gate after the check");
        Assert.True(verdict < connect, "the connect must be scheduled after the verdict is stored");
    }

    [Fact]
    public void TheConnectDropsThePasswordBeforeTheControlOrTheAutofillSeesIt()
    {
        string logic = ViewSource.HandlerBody(
            ViewSource.HandlerLogic("private void RunConnectAttempt(int attempt)"), "try");

        const string guardHead = $"if (!{Field})";
        const string credentialsHead = "if (!string.IsNullOrWhiteSpace(username))";
        const string autofillHead = "if (!string.IsNullOrWhiteSpace(password))";

        int decrypt = StatementOffset(logic, "var password = TryDecryptPassword(_server);");
        int guard = StatementOffset(logic, guardHead);
        int drop = NestedOffset(logic, guardHead, "password = null;");
        int setCredentials = NestedOffset(logic, credentialsHead, "_rdpHost.SetCredentials(username, password, domain);");
        int autofillGate = StatementOffset(logic, autofillHead);
        int autofill = NestedOffset(logic, autofillHead, "StartCredentialAutofill(password, _server.RemoteServer);");

        Assert.True(decrypt < guard, "the guard must follow the decryption");
        Assert.True(guard < drop && drop < setCredentials, "the password must be dropped before SetCredentials");
        Assert.True(setCredentials < autofillGate, "the autofill must come after the credentials");
        Assert.True(drop < autofill, "the autofill must see the dropped password");
    }

    /// <summary>The offset of a statement of the method body, asserting that it is one.</summary>
    private static int StatementOffset(string logic, string statement)
    {
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(logic, statement),
            $"'{statement}' is no longer a statement of the method body.");
        return logic.IndexOf(statement, StringComparison.Ordinal);
    }

    /// <summary>
    /// The offset of a statement that is a step of the block opened by a statement of the method
    /// body, asserting both.
    /// </summary>
    private static int NestedOffset(string logic, string blockHead, string statement)
    {
        int head = StatementOffset(logic, blockHead);
        string block = logic[head..];
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(block, statement),
            $"'{statement}' is no longer a statement of the block opened by '{blockHead}'.");
        return head + block.IndexOf(statement, StringComparison.Ordinal);
    }
}
