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
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// A save that waits on the conflict question must unwind when its token is cancelled (the pane was
/// closed or locked, the editor session ended), instead of staying behind a dialog nobody will
/// answer and holding the pane's one question gate. The view needs a desktop, so the wait is read
/// from source: the dialog task is awaited through the token, and a cancellation ends the question
/// as Cancel, which releases the gate in the finally that follows.
/// </summary>
public sealed class EmbeddedSftpViewConflictQuestionCancellationSourceTests
{
    [Fact]
    public void TheDialogTask_IsAwaitedThroughTheToken()
    {
        string method = QuestionMethod();

        SourceStatements.AssertStatementChain(
            method,
            "try",
            "try",
            Flatten("picked = await pending.WaitAsync(ct).ConfigureAwait(false);"));
    }

    [Fact]
    public void ACancelledWait_EndsTheQuestionAsCancel_AndTheGateIsReleasedAfterIt()
    {
        string method = QuestionMethod();

        // The chain gives the text from the catch on; its own block, and not a later one, must hold the Cancel.
        string fromCatch = SourceStatements.AssertStatementChain(
            method,
            "try",
            "catch(OperationCanceledException)");
        string catchBlock = FirstBlock(fromCatch);
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(catchBlock, Flatten("return RemoteEditConflictChoice.Cancel;")),
            "a cancelled wait ends the question as Cancel");
        SourceStatements.AssertStatementChain(
            method,
            "finally",
            Flatten("_ = _editConflictDialogGate.Release();"));
    }

    /// <summary>The first block of the text, braces included.</summary>
    private static string FirstBlock(string text)
    {
        int start = -1;
        int depth = 0;
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] == '{')
            {
                start = start < 0 ? index : start;
                depth++;
            }
            else if (text[index] == '}' && --depth == 0)
            {
                return text[start..(index + 1)];
            }
        }

        throw new InvalidOperationException("The block is not closed.");
    }

    private static string QuestionMethod()
    {
        string raw = File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs"));
        return Flatten(ViewSource.HandlerBody(
            raw,
            "private async Task<RemoteEditConflictChoice> ResolveEditConflictAsync("));
    }

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);
}
