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

using System.Text;
using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>
/// What the terminal answers on its own is told apart from what a person typed.
/// </summary>
/// <remarks>
/// A focus report sent at connect time was counted as typed input, which defeated the
/// connect-time reconnect suppression of a native ssh.exe session.
/// </remarks>
public sealed class TerminalReportClassifierTests
{
    private static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);

    [Theory]
    [InlineData("\u001b[I", "Focus")]
    [InlineData("\u001b[O", "Focus")]
    [InlineData("\u001b[?1;2c", "DeviceAttributes1")]
    [InlineData("\u001b[?62;4c", "DeviceAttributes1")]
    [InlineData("\u001b[>0;276;0c", "DeviceAttributes2")]
    [InlineData("\u001b[0n", "DeviceStatus")]
    [InlineData("\u001b[24;80R", "CursorPosition")]
    [InlineData("\u001b[1;1R", "CursorPosition")]
    [InlineData("\u001b[1;17R", "CursorPosition")]
    [InlineData("\u001b[?24;80R", "ExtendedCursorPosition")]
    [InlineData("\u001b[?25;1$y", "ModeReport")]
    [InlineData("\u001b[4;2$y", "ModeReport")]
    [InlineData("\u001bP1$r0m\u001b\\", "StatusStringReport")]
    [InlineData("\u001bP0$r\u001b\\", "StatusStringReport")]
    [InlineData("\u001bP1$r\u001b\\", "StatusStringReport")]
    [InlineData("\u001b]11;rgb:1e1e/1e1e/1e1e\u001b\\", "ColorReport")]
    [InlineData("\u001b]10;rgb:ff/ff/ff\u001b\\", "ColorReport")]
    [InlineData("\u001b]4;1;rgb:cc/00/00\u001b\\", "ColorReport")]
    [InlineData("\u001b[8;24;80t", "WindowReport")]
    [InlineData("\u001bP!|00000000\u001b\\", "DeviceAttributes3")]
    public void AReplyTheTerminalGeneratesIsAReport(string payload, string expected)
    {
        bool isReport = TerminalReportClassifier.IsTerminalGeneratedReport(Bytes(payload), out TerminalReportKind kind);

        Assert.True(isReport);
        Assert.Equal(expected, kind.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("\r")]
    [InlineData("hunter2\r")]
    [InlineData("\u001b")]
    [InlineData("\u001b[")]
    [InlineData("\u001b[A")]
    [InlineData("\u001bOA")]
    [InlineData("\u001b[15~")]
    [InlineData("\u001b[200~pasted\u001b[201~")]
    [InlineData("\u001b[1;5A")]
    [InlineData("\u001b[1;2P")]
    [InlineData("\u001b[1;2Q")]
    [InlineData("\u001b[1;2S")]
    [InlineData("\u001b[<0;10;5M")]
    [InlineData("\u001b[<0;10;5m")]
    [InlineData("\u001b[65;30;97;1;0;1_")]
    [InlineData("\u001b[97u")]
    [InlineData("\u001b[c")]
    [InlineData("\u001b[0c")]
    [InlineData("\u001b[?c")]
    [InlineData("\u001b[?1;2")]
    [InlineData("\u001b[?;2c")]
    [InlineData("\u001b[1n")]
    [InlineData("\u001b[24R")]
    [InlineData("\u001b[?1;2$c")]
    [InlineData("\u001b[?25;1$")]
    [InlineData("\u001bP1$r0m")]
    [InlineData("\u001bP2$r0m\u001b\\")]
    [InlineData("\u001b]11;rgb:1e1e/1e1e/1e1e\a")]
    [InlineData("\u001b]11;rgb:1e1e/1e1e\u001b\\")]
    [InlineData("\u001b]52;c;aGk=\u001b\\")]
    [InlineData("\u001b[1234567;1R")]
    [InlineData("\u001bP1$r0\rm\u001b\\")]
    [InlineData("\u001b]4;x;rgb:cc/00/00\u001b\\")]
    [InlineData("\u001bP!|zz\u001b\\")]
    public void ATypedKeyOrAMalformedSequenceIsNotAReport(string payload)
    {
        bool isReport = TerminalReportClassifier.IsTerminalGeneratedReport(Bytes(payload), out TerminalReportKind kind);

        Assert.False(isReport);
        Assert.Equal(TerminalReportKind.None, kind);
    }

    /// <summary>The modified F3 key has the shape of a cursor position report on row 1.</summary>
    [Theory]
    [InlineData("\u001b[1;2R")]
    [InlineData("\u001b[1;5R")]
    [InlineData("\u001b[1;16R")]
    public void AModifiedF3KeyIsInputNotAReport(string payload)
    {
        Assert.False(TerminalReportClassifier.IsTerminalGeneratedReport(Bytes(payload), out _));
    }

    [Theory]
    [InlineData("\u001b[Ia")]
    [InlineData("\u001b[?1;2cx")]
    [InlineData("\u001b[?1;2c\u001b[I")]
    [InlineData("\u001b[I\u001b[O")]
    [InlineData("\u001b[24;80R\r")]
    [InlineData("a\u001b[I")]
    [InlineData("\u001b[0n\u001b[0n")]
    [InlineData("\u001bP1$r0m\u001b\\x")]
    [InlineData("\u001b]11;rgb:1e1e/1e1e/1e1e\u001b\\\u001b]10;rgb:ff/ff/ff\u001b\\")]
    public void ASingleReportFollowedOrPrecededByAnythingElseIsNotAReport(string payload)
    {
        Assert.False(TerminalReportClassifier.IsTerminalGeneratedReport(Bytes(payload), out _));
    }
}
