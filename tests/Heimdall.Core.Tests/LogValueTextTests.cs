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

using Heimdall.Core.Logging;

namespace Heimdall.Core.Tests;

public sealed class LogValueTextTests
{
    [Theory]
    [InlineData("v2026.061502")]
    [InlineData("v2026.061502+build.5")]
    public void AnOrdinaryTag_IsUnchanged(string tag)
    {
        Assert.Equal(tag, LogValueText.ForLog(tag));
    }

    [Theory]
    [InlineData(13)]
    [InlineData(10)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    [InlineData(0x85)]
    [InlineData(9)]
    [InlineData(0x1B)]
    public void ALineBreakOrAnotherControlCharacter_IsReplaced(int code)
    {
        string text = LogValueText.ForLog("v1" + (char)code + "FAKE [ERROR] line");

        Assert.DoesNotContain((char)code, text);
        Assert.StartsWith("v1", text, StringComparison.Ordinal);
        Assert.EndsWith("FAKE [ERROR] line", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnOverLongTag_IsCutAndTheCutIsMarked()
    {
        string text = LogValueText.ForLog(new string('a', LogValueText.MaxLoggedValueLength * 10));

        Assert.Equal(LogValueText.MaxLoggedValueLength + 3, text.Length);
        Assert.EndsWith("...", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ATagOfExactlyTheLimit_IsNotMarked()
    {
        string tag = new('a', LogValueText.MaxLoggedValueLength);

        Assert.Equal(tag, LogValueText.ForLog(tag));
    }

    [Fact]
    public void ANullTag_GivesAnEmptyText()
    {
        Assert.Equal(string.Empty, LogValueText.ForLog(null));
    }
}
