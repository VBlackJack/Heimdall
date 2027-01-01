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

namespace Heimdall.App.Tests.TerminalPage;

/// <summary>
/// Output highlighting leaves the program's own colour alone, however the output was cut into
/// messages.
/// </summary>
public sealed class TerminalPageHighlightTests
{
    private const string Escape = "\u001b";
    private const string HighlightStart = Escape + "[31m";
    private const string HighlightEnd = Escape + "[39;22m";

    [NodeFact]
    public void PlainTextIsHighlighted()
        => Assert.Contains(HighlightEnd, Written("build FAILED"), StringComparison.Ordinal);

    [NodeFact]
    public void AColourOpenedInAnEarlierMessage_IsKept()
        => Assert.DoesNotContain(HighlightEnd, Written(Escape + "[31mfoo", " FAILED bar"), StringComparison.Ordinal);

    [NodeFact]
    public void AnEscapeCutBetweenTwoMessages_IsStillRead()
        => Assert.DoesNotContain(HighlightEnd, Written(Escape + "[1;3", "2mfoo", " FAILED"), StringComparison.Ordinal);

    [NodeFact]
    public void AColourSetInAMessageThatIsNotRewritten_IsKept()
        // A cursor movement keeps the page from rewriting its message.
        => Assert.DoesNotContain(
            HighlightEnd,
            Written(Escape + "[1m" + Escape + "[2Khead", "FAILED"),
            StringComparison.Ordinal);

    [NodeFact]
    public void AnyZeroResets_AndColourArgumentsAreNotResets()
    {
        foreach (string reset in new[] { "[00m", "[m", "[0;39m", "[01;32muser" + Escape + "[00m" })
        {
            Assert.Contains(HighlightEnd, Written(Escape + "[32mok" + Escape + reset, " FAILED"), StringComparison.Ordinal);
        }

        Assert.Contains(HighlightEnd, Written(Escape + "[1;44mok" + Escape + "[22m" + Escape + "[49m", " FAILED"), StringComparison.Ordinal);
        Assert.DoesNotContain(HighlightEnd, Written(Escape + "[38;5;0mdark", " FAILED"), StringComparison.Ordinal);
        Assert.DoesNotContain(HighlightEnd, Written(Escape + "[1;31mx" + Escape + "[39m", " FAILED"), StringComparison.Ordinal);
    }

    private static string Written(params string[] messages)
    {
        List<object> steps =
        [
            new { host = "set-highlight-rules:[{\"pattern\":\"FAILED\",\"flags\":\"g\",\"ansi\":\"\\u001b[31m\"}]" },
            new { host = "set-highlights:true" },
        ];
        foreach (string message in messages)
        {
            steps.Add(new { data = message });
            steps.Add(new { drain = true });
        }

        TerminalPageResult result = TerminalPageHarness.Run([.. steps]);
        Assert.Empty(result.Errors);
        string written = string.Concat(result.Writes);
        Assert.Equal(written.Contains(HighlightEnd, StringComparison.Ordinal), written.Contains(HighlightStart + "FAILED", StringComparison.Ordinal));
        return written;
    }
}
