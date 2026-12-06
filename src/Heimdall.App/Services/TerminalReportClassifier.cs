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

namespace Heimdall.App.Services;

/// <summary>The kind of reply a terminal emulator generates on its own.</summary>
internal enum TerminalReportKind
{
    /// <summary>Not a terminal-generated report.</summary>
    None = 0,

    /// <summary>Primary device attributes reply, <c>ESC [ ? Ps ; ... c</c>.</summary>
    DeviceAttributes1,

    /// <summary>Secondary device attributes reply, <c>ESC [ &gt; Ps ; ... c</c>.</summary>
    DeviceAttributes2,

    /// <summary>Tertiary device attributes reply, <c>ESC P ! | hex ESC \</c>.</summary>
    DeviceAttributes3,

    /// <summary>Device status reply, <c>ESC [ 0 n</c>.</summary>
    DeviceStatus,

    /// <summary>Cursor position report, <c>ESC [ Pr ; Pc R</c>.</summary>
    CursorPosition,

    /// <summary>Extended cursor position report, <c>ESC [ ? Pr ; Pc R</c>.</summary>
    ExtendedCursorPosition,

    /// <summary>Mode report, <c>ESC [ (?) Ps ; Pm $ y</c>.</summary>
    ModeReport,

    /// <summary>Status string reply, <c>ESC P (0|1) $ r ... ESC \</c>.</summary>
    StatusStringReport,

    /// <summary>Focus report, <c>ESC [ I</c> or <c>ESC [ O</c>.</summary>
    Focus,

    /// <summary>Colour query answer, <c>ESC ] Ps ; rgb:h/h/h ESC \</c>.</summary>
    ColorReport,

    /// <summary>Window report, <c>ESC [ Ps ; ... t</c>.</summary>
    WindowReport,
}

/// <summary>
/// Tells the replies a terminal emulator generates on its own apart from what a person typed.
/// </summary>
/// <remarks>
/// <para>xterm.js answers the queries of the program behind it (and the mode switches ConPTY
/// sends at startup, such as focus reporting) through the same channel as keystrokes, so the
/// page posts both as input. A reply is written to the session, since the program asked for it,
/// but it is not typed input: it must not count as a person being present, be recorded in a
/// macro or be broadcast to other terminals.</para>
/// <para>The grammar is exactly one report per payload. A report followed by anything, a
/// sequence that is incomplete, and every key sequence are not reports. Known overlap: xterm.js
/// encodes F3 with a modifier as <c>ESC [ 1 ; m R</c>, which is shaped like a cursor position
/// report on row 1; that form (m from 2 to 16) is treated as input, so the macro and broadcast
/// of such a key are kept. Window reports and tertiary device attributes are recognised for
/// completeness but are not emitted by the bundled xterm.js under its default options.</para>
/// </remarks>
internal static class TerminalReportClassifier
{
    private const byte Esc = 0x1B;
    private const int MaxParameterDigits = 6;
    private const int ModifiedF3Row = 1;
    private const int ModifiedF3MinColumn = 2;
    private const int ModifiedF3MaxColumn = 16;

    /// <summary>
    /// True when the whole payload is exactly one terminal-generated report.
    /// </summary>
    /// <param name="payload">One input message as the page posted it.</param>
    /// <param name="kind">The kind of report, or <see cref="TerminalReportKind.None"/>.</param>
    public static bool IsTerminalGeneratedReport(ReadOnlySpan<byte> payload, out TerminalReportKind kind)
    {
        kind = Classify(payload);
        return kind != TerminalReportKind.None;
    }

    private static TerminalReportKind Classify(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 3 || payload[0] != Esc)
        {
            return TerminalReportKind.None;
        }

        return payload[1] switch
        {
            (byte)'[' => ClassifyCsi(payload[2..]),
            (byte)'P' => ClassifyDcs(payload[2..]),
            (byte)']' => ClassifyOsc(payload[2..]),
            _ => TerminalReportKind.None,
        };
    }

    // body is what follows "ESC [", final byte included.
    private static TerminalReportKind ClassifyCsi(ReadOnlySpan<byte> body)
    {
        byte final = body[^1];
        ReadOnlySpan<byte> head = body[..^1];

        if (head.IsEmpty)
        {
            return final is (byte)'I' or (byte)'O' ? TerminalReportKind.Focus : TerminalReportKind.None;
        }

        byte marker = 0;
        if (head[0] is (byte)'?' or (byte)'>')
        {
            marker = head[0];
            head = head[1..];
        }

        bool dollar = false;
        if (!head.IsEmpty && head[^1] == (byte)'$')
        {
            dollar = true;
            head = head[..^1];
        }

        if (!TryParseParameters(head, out int count, out int first, out int second))
        {
            return TerminalReportKind.None;
        }

        if (dollar)
        {
            return final == (byte)'y' && marker != (byte)'>' && count == 2
                ? TerminalReportKind.ModeReport
                : TerminalReportKind.None;
        }

        switch (final)
        {
            case (byte)'c':
                return marker switch
                {
                    (byte)'?' => TerminalReportKind.DeviceAttributes1,
                    (byte)'>' => TerminalReportKind.DeviceAttributes2,
                    _ => TerminalReportKind.None,
                };
            case (byte)'n':
                return marker == 0 && count == 1 && first == 0
                    ? TerminalReportKind.DeviceStatus
                    : TerminalReportKind.None;
            case (byte)'R':
                return ClassifyPositionReport(marker, count, first, second);
            case (byte)'t':
                return marker == 0 ? TerminalReportKind.WindowReport : TerminalReportKind.None;
            default:
                return TerminalReportKind.None;
        }
    }

    private static TerminalReportKind ClassifyPositionReport(byte marker, int count, int row, int column)
    {
        if (count != 2 || marker == (byte)'>')
        {
            return TerminalReportKind.None;
        }

        if (marker == (byte)'?')
        {
            return TerminalReportKind.ExtendedCursorPosition;
        }

        // ESC [ 1 ; m R is the modified F3 key, not a cursor position on row 1.
        bool modifiedF3 = row == ModifiedF3Row
            && column is >= ModifiedF3MinColumn and <= ModifiedF3MaxColumn;
        return modifiedF3 ? TerminalReportKind.None : TerminalReportKind.CursorPosition;
    }

    // Parses "N" or "N;N;..." (digits only, no empty part). first and second are the first two values.
    private static bool TryParseParameters(ReadOnlySpan<byte> text, out int count, out int first, out int second)
    {
        count = 0;
        first = 0;
        second = 0;
        if (text.IsEmpty)
        {
            return false;
        }

        int digits = 0;
        int value = 0;
        for (int index = 0; index <= text.Length; index++)
        {
            byte current = index == text.Length ? (byte)';' : text[index];
            if (current == (byte)';')
            {
                if (digits == 0)
                {
                    return false;
                }

                if (count == 0)
                {
                    first = value;
                }
                else if (count == 1)
                {
                    second = value;
                }

                count++;
                digits = 0;
                value = 0;
            }
            else if (current is >= (byte)'0' and <= (byte)'9' && digits < MaxParameterDigits)
            {
                value = (value * 10) + (current - (byte)'0');
                digits++;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    // body is what follows "ESC P"; it must end with the string terminator "ESC \".
    private static TerminalReportKind ClassifyDcs(ReadOnlySpan<byte> body)
    {
        if (!TryStripStringTerminator(body, out ReadOnlySpan<byte> content) || content.Length < 3)
        {
            return TerminalReportKind.None;
        }

        if (content[0] is (byte)'0' or (byte)'1' && content[1] == (byte)'$' && content[2] == (byte)'r')
        {
            return ContainsNoControl(content[3..])
                ? TerminalReportKind.StatusStringReport
                : TerminalReportKind.None;
        }

        if (content[0] == (byte)'!' && content[1] == (byte)'|')
        {
            return AllHex(content[2..]) ? TerminalReportKind.DeviceAttributes3 : TerminalReportKind.None;
        }

        return TerminalReportKind.None;
    }

    // body is what follows "ESC ]": (4;N | 10 | 11 | 12) ; rgb:h/h/h ESC \  (string terminator only).
    private static TerminalReportKind ClassifyOsc(ReadOnlySpan<byte> body)
    {
        if (!TryStripStringTerminator(body, out ReadOnlySpan<byte> content))
        {
            return TerminalReportKind.None;
        }

        int separator = content.IndexOf((byte)';');
        if (separator <= 0)
        {
            return TerminalReportKind.None;
        }

        ReadOnlySpan<byte> selector = content[..separator];
        ReadOnlySpan<byte> rest = content[(separator + 1)..];
        bool dynamicColor = selector.SequenceEqual("10"u8)
            || selector.SequenceEqual("11"u8)
            || selector.SequenceEqual("12"u8);
        if (!dynamicColor)
        {
            // 4;N;rgb:... : the palette index precedes the colour.
            if (!selector.SequenceEqual("4"u8))
            {
                return TerminalReportKind.None;
            }

            int indexEnd = rest.IndexOf((byte)';');
            if (indexEnd <= 0 || !TryParseParameters(rest[..indexEnd], out int indexCount, out _, out _) || indexCount != 1)
            {
                return TerminalReportKind.None;
            }

            rest = rest[(indexEnd + 1)..];
        }

        return IsRgbSpec(rest) ? TerminalReportKind.ColorReport : TerminalReportKind.None;
    }

    private static bool IsRgbSpec(ReadOnlySpan<byte> text)
    {
        ReadOnlySpan<byte> prefix = "rgb:"u8;
        if (!text.StartsWith(prefix))
        {
            return false;
        }

        ReadOnlySpan<byte> channels = text[prefix.Length..];
        int parts = 0;
        int digits = 0;
        for (int index = 0; index <= channels.Length; index++)
        {
            byte current = index == channels.Length ? (byte)'/' : channels[index];
            if (current == (byte)'/')
            {
                if (digits == 0)
                {
                    return false;
                }

                parts++;
                digits = 0;
            }
            else if (IsHex(current) && digits < 4)
            {
                digits++;
            }
            else
            {
                return false;
            }
        }

        return parts == 3;
    }

    private static bool TryStripStringTerminator(ReadOnlySpan<byte> body, out ReadOnlySpan<byte> content)
    {
        if (body.Length >= 2 && body[^2] == Esc && body[^1] == (byte)'\\')
        {
            content = body[..^2];
            return !content.Contains(Esc);
        }

        content = default;
        return false;
    }

    private static bool ContainsNoControl(ReadOnlySpan<byte> text)
    {
        foreach (byte value in text)
        {
            if (value < 0x20 || value == 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    private static bool AllHex(ReadOnlySpan<byte> text)
    {
        if (text.IsEmpty)
        {
            return false;
        }

        foreach (byte value in text)
        {
            if (!IsHex(value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHex(byte value) =>
        value is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';
}
