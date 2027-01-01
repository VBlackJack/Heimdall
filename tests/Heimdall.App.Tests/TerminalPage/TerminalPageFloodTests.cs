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
/// xterm.js throws output away once 50 MB wait to be parsed, and what it throws away is the newest.
/// The page holds output back and drops the oldest instead, so the end and the prompt arrive.
/// </summary>
public sealed class TerminalPageFloodTests
{
    private const int LinesPerMessage = 13_000;
    private const int MessagesPastTheLimit = 60;

    [NodeFact]
    public void AFloodPastTheParserLimit_KeepsTheNewestOutput_AndSaysSo()
    {
        TerminalPageResult result = TerminalPageHarness.Run(
            new
            {
                flood = new
                {
                    line = "flood " + new string('x', 72),
                    linesPerMessage = LinesPerMessage,
                    messages = MessagesPastTheLimit
                }
            },
            new { data = "last line\r\nprompt$ " },
            new { host = "session-ended:" });

        Assert.Empty(result.Errors);
        Assert.Equal(["last line", "prompt$ ", "--- Session ended ---"], result.Lines[^3..]);
        // Read from the writes: the scrollback is shorter than what the page keeps.
        Assert.Contains(result.Writes, text => text.Contains("Output was dropped", StringComparison.Ordinal));
    }

    [NodeFact]
    public void OutputThatFits_IsNotDropped()
    {
        TerminalPageResult result = TerminalPageHarness.Run(
            new { flood = new { line = "flood " + new string('x', 72), linesPerMessage = 100, messages = 20 } },
            new { data = "done" });

        Assert.Empty(result.Errors);
        Assert.Equal("done", result.Lines[^1]);
        Assert.DoesNotContain(result.Writes, text => text.Contains("Output was dropped", StringComparison.Ordinal));
    }
}
