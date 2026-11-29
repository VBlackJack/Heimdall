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
/// The input branch of the page-message handler does not count a terminal-generated reply as typed
/// input, and does not broadcast it.
/// </summary>
/// <remarks>
/// Read from source because the view needs a desktop to construct; each anchor is carried through
/// the statement predicate, nested sites as a chain. The classifier decision itself is pinned by
/// <see cref="TerminalReportClassifierTests"/>.
/// </remarks>
public sealed class EmbeddedSshViewTerminalReportInputTests
{
    private const string MessageHandlerSignature =
        "private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)";

    private const string InputBranch = "if (message.StartsWith(MsgInput, StringComparison.Ordinal))";

    [Fact]
    public void TheInputIsClassifiedBeforeItIsWritten()
    {
        string logic = SourceStatements.Method(SourceStatements.ViewLogic(), MessageHandlerSignature);

        SourceStatements.AssertStatementChain(
            logic,
            InputBranch,
            "try",
            "bool isReport = TerminalReportClassifier.IsTerminalGeneratedReport(bytes, out TerminalReportKind reportKind);");
    }

    [Fact]
    public void AReportIsWrittenButNotMarkedAsTypedInput()
    {
        string logic = SourceStatements.Method(SourceStatements.ViewLogic(), MessageHandlerSignature);

        SourceStatements.AssertStatementChain(
            logic,
            InputBranch,
            "try",
            "WriteToSession(bytes, marksTerminalInput: !isReport);");
    }

    [Fact]
    public void AReportIsNotBroadcast()
    {
        string logic = SourceStatements.Method(SourceStatements.ViewLogic(), MessageHandlerSignature);

        SourceStatements.AssertStatementChain(
            logic,
            InputBranch,
            "try",
            "if (!isReport)",
            "try",
            "BroadcastInput?.Invoke(bytes);");
    }
}
