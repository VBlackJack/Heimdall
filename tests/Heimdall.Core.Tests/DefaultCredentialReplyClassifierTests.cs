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
using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>
/// What each service's reply says about a credential: accepted, refused, or nothing at all. A reply
/// that is not the service's, an error that is not about the login, and a connection the server
/// refused are never a refusal of the credential.
/// </summary>
public class DefaultCredentialReplyClassifierTests
{
    private const byte Iac = 255;
    private const byte Will = 251;
    private const byte Do = 253;
    private const byte Sb = 250;
    private const byte Se = 240;

    /// <summary>
    /// The seven rows that ask for a password the check does not send (PostgreSQL R3, R5, R10 and
    /// VNC authentication on 3.8, 3.7 and 3.3, and a 3.3 type that is neither None nor VNC
    /// authentication): their reason is PasswordNotSent, every other not-tested row keeps
    /// UnexpectedReply. Keyed by the minor version and the bytes.
    /// </summary>
    private static readonly HashSet<string> PasswordRequestRows =
    [
        RowKey(0, Authentication(3)),
        RowKey(0, Authentication(5, 1, 2, 3, 4)),
        RowKey(0, Authentication(10, (byte)'S', (byte)'C', 0, 0)),
        RowKey(8, Bytes(2, 2, 16)),
        RowKey(7, Bytes(1, 2)),
        RowKey(3, Bytes(0, 0, 0, 2)),
        RowKey(3, Bytes(0, 0, 0, 5)),
    ];

    private static string RowKey(int minor, byte[] reply) => minor + ":" + Convert.ToHexString(reply);

    private static CredCheckNotTestedReason ExpectedReason(int minor, byte[] reply)
        => PasswordRequestRows.Contains(RowKey(minor, reply))
            ? CredCheckNotTestedReason.PasswordNotSent
            : CredCheckNotTestedReason.UnexpectedReply;

    /// <summary>A read of <c>ErrorResponse("28P01")</c> that ends inside the SQLSTATE value.</summary>
    private const int TruncatedInsideTheSqlState = 16;

    // ── FTP ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("220 hi\r\n230 logged in\r\n", CredCheckOutcome.Accepted, false)]
    [InlineData("220 hi\r\n530 not logged in\r\n", CredCheckOutcome.Rejected, false)]
    [InlineData("220 hi\r\n331 password please\r\n230 logged in\r\n", CredCheckOutcome.Accepted, false)]
    [InlineData("220 hi\r\n332 account please\r\n202 superfluous\r\n", CredCheckOutcome.Accepted, false)]
    [InlineData("220 hi\r\n331 password please\r\n530 incorrect\r\n", CredCheckOutcome.Rejected, false)]
    [InlineData("220-welcome\r\n banner line\r\n220 ready\r\n331 pw\r\n530 bad\r\n", CredCheckOutcome.Rejected, false)]
    [InlineData("220 hi\r\n230-first\r\n more\r\n230 done\r\n", CredCheckOutcome.Accepted, false)]
    [InlineData("421 too many users\r\n", CredCheckOutcome.NotTested, true)]
    [InlineData("SSH-2.0-OpenSSH_9.6\r\n", CredCheckOutcome.NotTested, true)]
    [InlineData("", CredCheckOutcome.NotTested, true)]
    [InlineData("220 half a line", CredCheckOutcome.NotTested, true)]
    [InlineData("220 hi\r\n", CredCheckOutcome.NotTested, false)]
    [InlineData("220 hi\r\n421 closing\r\n", CredCheckOutcome.NotTested, false)]
    [InlineData("220 hi\r\n331 password please\r\n", CredCheckOutcome.NotTested, false)]
    [InlineData("220 hi\r\n331 password please\r\n421 closing\r\n", CredCheckOutcome.NotTested, false)]
    [InlineData("220 hi\r\n331 password please\r\n500 what\r\n", CredCheckOutcome.NotTested, false)]
    public void AnFtpTranscript_IsClassifiedByItsThreeReplies(string transcript, CredCheckOutcome outcome, bool stopsPort)
    {
        CredCheckResult result = DefaultCredentialEngine.ClassifyFtpTranscript(transcript, greetingStopsPort: true);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(stopsPort, result.StopsPort);
        if (outcome == CredCheckOutcome.NotTested)
        {
            Assert.Equal(CredCheckNotTestedReason.UnexpectedReply, result.Reason);
        }
    }

    [Fact]
    public void AnFtpTranscriptWithABadGreeting_StopsThePortOnlyWhenNoCredentialWasSent()
    {
        Assert.False(DefaultCredentialEngine.ClassifyFtpTranscript("421 busy\r\n", greetingStopsPort: false).StopsPort);
        Assert.False(DefaultCredentialEngine.ClassifyFtpTranscript(null, greetingStopsPort: false).StopsPort);
    }

    [Fact]
    public void AnFtpUserReplyOf230_IsAcceptedWithoutAPassword()
    {
        // The gateway sends PASS without waiting; a server that logged in on USER answers it with 503.
        CredCheckResult result = DefaultCredentialEngine.ClassifyFtpTranscript(
            "220 hi\r\n230 in\r\n503 already logged in\r\n221 bye\r\n", greetingStopsPort: false);

        Assert.Equal(CredCheckOutcome.Accepted, result.Outcome);
    }

    [Theory]
    [InlineData("220 ready\r\n", 220, true, 11)]
    [InlineData("220-first\r\nsecond\r\n220 last\r\n", 220, true, 29)]
    [InlineData("220-first\r\n221 other\r\n220 last\r\n", 220, true, 32)]
    [InlineData("220", 0, false, 0)]
    [InlineData("220-first\r\nsecond\r\n", 0, false, 0)]
    [InlineData("220 no line end", 0, false, 0)]
    public void AnFtpReply_EndsAtItsFinalLineWithTheCodeOfItsFirst(string text, int code, bool complete, int end)
    {
        DefaultCredentialEngine.FtpReplyParse parse = DefaultCredentialEngine.TryParseFtpReply(text, 0, out var reply);

        Assert.Equal(
            complete ? DefaultCredentialEngine.FtpReplyParse.Complete : DefaultCredentialEngine.FtpReplyParse.Incomplete,
            parse);
        Assert.Equal(code, reply.Code);
        Assert.Equal(end, reply.End);
    }

    [Theory]
    [InlineData("SSH-2.0-OpenSSH\r\n")]
    [InlineData("2200 four digits\r\n")]
    [InlineData("22x bad\r\n")]
    [InlineData(" 220 leading space\r\n")]
    public void TextThatDoesNotStartWithAReplyLine_IsNotAnFtpReply(string text)
    {
        Assert.Equal(DefaultCredentialEngine.FtpReplyParse.Invalid, DefaultCredentialEngine.TryParseFtpReply(text, 0, out _));
    }

    // ── Redis ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("+PONG\r\n", CredCheckOutcome.Accepted)]
    [InlineData("+OK\r\n", CredCheckOutcome.NotTested)]
    [InlineData("-NOAUTH Authentication required.\r\n", CredCheckOutcome.Rejected)]
    [InlineData("-WRONGPASS invalid username-password pair\r\n", CredCheckOutcome.Rejected)]
    [InlineData("-NOPERM this user has no permissions\r\n", CredCheckOutcome.Rejected)]
    [InlineData("-DENIED Redis is running in protected mode\r\n", CredCheckOutcome.Rejected)]
    [InlineData("-NOAUTH", CredCheckOutcome.Rejected)]
    [InlineData("-ERR unknown command\r\n", CredCheckOutcome.NotTested)]
    [InlineData("-LOADING Redis is loading the dataset in memory\r\n", CredCheckOutcome.NotTested)]
    [InlineData("-NOAUTHENTICATED something else\r\n", CredCheckOutcome.NotTested)]
    [InlineData("HTTP/1.1 400 Bad Request\r\n", CredCheckOutcome.NotTested)]
    [InlineData("SSH-2.0-OpenSSH_9.6\r\n", CredCheckOutcome.NotTested)]
    [InlineData("a +PONG in the middle", CredCheckOutcome.NotTested)]
    [InlineData("", CredCheckOutcome.NotTested)]
    [InlineData(null, CredCheckOutcome.NotTested)]
    public void ARedisReply_IsClassifiedByItsFirstWord(string? reply, CredCheckOutcome outcome)
    {
        CredCheckResult result = DefaultCredentialEngine.ClassifyRedisReply(reply, stopsPort: true);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(outcome == CredCheckOutcome.NotTested, result.StopsPort);
        if (outcome == CredCheckOutcome.NotTested)
        {
            Assert.Equal(CredCheckNotTestedReason.UnexpectedReply, result.Reason);
        }
    }

    // ── PostgreSQL ──────────────────────────────────────────────────

    public static TheoryData<byte[], CredCheckOutcome> PostgresReplies => new()
    {
        { Authentication(0), CredCheckOutcome.Accepted },
        { Authentication(3), CredCheckOutcome.NotTested },
        { Authentication(5, 1, 2, 3, 4), CredCheckOutcome.NotTested },
        { Authentication(10, (byte)'S', (byte)'C', 0, 0), CredCheckOutcome.NotTested },
        { Authentication(2), CredCheckOutcome.NotTested },
        { Authentication(12, 0, 0), CredCheckOutcome.NotTested },
        { ErrorResponse("28P01"), CredCheckOutcome.Rejected },
        { ErrorResponse("28000"), CredCheckOutcome.Rejected },
        { ErrorResponse("3D000"), CredCheckOutcome.NotTested },
        { ErrorResponse("57P03"), CredCheckOutcome.NotTested },
        { ErrorResponse(null), CredCheckOutcome.NotTested },
        { Bytes("HTTP/1.1 400 Bad Request\r\n\r\n"), CredCheckOutcome.NotTested },
        { Bytes('R', 0, 0, 0, 3, 0, 0, 0, 3), CredCheckOutcome.NotTested },
        { Bytes('N'), CredCheckOutcome.NotTested },
        { Array.Empty<byte>(), CredCheckOutcome.NotTested },
    };

    [Theory]
    [MemberData(nameof(PostgresReplies))]
    public void APostgresReply_IsClassifiedByItsMessage(byte[] reply, CredCheckOutcome outcome)
    {
        CredCheckResult result = DefaultCredentialEngine.ClassifyPostgresReply(reply, reply.Length);

        Assert.Equal(outcome, result.Outcome);
        Assert.False(result.StopsPort);
        if (outcome == CredCheckOutcome.NotTested)
        {
            Assert.Equal(ExpectedReason(0, reply), result.Reason);
        }
    }

    [Fact]
    public void APostgresErrorWhoseLengthClaimsMoreThanItHolds_IsNotARefusal()
    {
        byte[] reply = ErrorResponse("28P01");

        Assert.Equal(CredCheckOutcome.NotTested, DefaultCredentialEngine.ClassifyPostgresReply(reply, TruncatedInsideTheSqlState).Outcome);
        Assert.Equal(CredCheckOutcome.NotTested, DefaultCredentialEngine.ClassifyPostgresReply(reply, reply.Length + 1).Outcome);
    }

    // ── VNC ─────────────────────────────────────────────────────────

    public static TheoryData<byte[], int, CredCheckOutcome> VncHandshakes => new()
    {
        { Bytes(1, 1), 8, CredCheckOutcome.Accepted },
        { Bytes(2, 2, 16), 8, CredCheckOutcome.NotTested },
        { Bytes(1, 2), 7, CredCheckOutcome.NotTested },
        { Bytes(0, 0, 0, 6, "refused"), 8, CredCheckOutcome.NotTested },
        { Bytes(0), 7, CredCheckOutcome.NotTested },
        { Bytes(0, 0, 0, 1), 3, CredCheckOutcome.Accepted },
        { Bytes(0, 0, 0, 2), 3, CredCheckOutcome.NotTested },
        { Bytes(0, 0, 0, 0, 0, 0, 0, 6, "refused"), 3, CredCheckOutcome.NotTested },
        { Bytes(0, 0, 0), 3, CredCheckOutcome.NotTested },
        { Bytes(0, 0, 0, 5), 3, CredCheckOutcome.NotTested },
        { Bytes(3, 2), 8, CredCheckOutcome.NotTested },
        { Array.Empty<byte>(), 8, CredCheckOutcome.NotTested },
    };

    [Theory]
    [MemberData(nameof(VncHandshakes))]
    public void AVncHandshake_IsClassifiedByItsSecurityTypes(byte[] reply, int minor, CredCheckOutcome outcome)
    {
        CredCheckResult result = DefaultCredentialEngine.ClassifyVncHandshake(reply, reply.Length, minor, stopsPort: true);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(outcome == CredCheckOutcome.NotTested, result.StopsPort);
        if (outcome == CredCheckOutcome.NotTested)
        {
            Assert.Equal(ExpectedReason(minor, reply), result.Reason);
        }
    }

    // ── Telnet ──────────────────────────────────────────────────────

    public static TheoryData<byte[], CredCheckOutcome> TelnetReplies => new()
    {
        { Bytes("Last login: today\r\nuser@host:~$ "), CredCheckOutcome.Accepted },
        { Bytes(Iac, Will, 1, Iac, Do, 31, "router# "), CredCheckOutcome.Accepted },
        { Bytes("Login incorrect\r\n"), CredCheckOutcome.Rejected },
        { Bytes(Iac, Will, 1, "Login incorrect\r\nlogin: "), CredCheckOutcome.Rejected },
        { Bytes("Welcome to the device\r\n"), CredCheckOutcome.Rejected },
        { Bytes(Iac, Do, 36), CredCheckOutcome.NotTested },
        { Bytes(Iac, Will, 1, Iac, Do, 31, Iac, Will, 35), CredCheckOutcome.NotTested },
        { Bytes(Iac, Sb, 24, 1, Iac, Se), CredCheckOutcome.NotTested },
        { Bytes(Iac, Iac), CredCheckOutcome.NotTested },
        { Bytes(Iac), CredCheckOutcome.NotTested },
        { Bytes("\r\n \t\r\n"), CredCheckOutcome.NotTested },
        { Array.Empty<byte>(), CredCheckOutcome.NotTested },
    };

    [Theory]
    [MemberData(nameof(TelnetReplies))]
    public void ATelnetReply_IsClassifiedOnceTheNegotiationIsTakenOut(byte[] reply, CredCheckOutcome outcome)
    {
        CredCheckResult result = DefaultCredentialEngine.ClassifyTelnetReply(reply, reply.Length);

        Assert.Equal(outcome, result.Outcome);
        Assert.False(result.StopsPort);
        if (outcome == CredCheckOutcome.NotTested)
        {
            Assert.Equal(CredCheckNotTestedReason.UnexpectedReply, result.Reason);
        }
    }

    public static TheoryData<string, CredCheckOutcome> TelnetHexDumps => new()
    {
        { Hex(Bytes(Iac, Do, 35)), CredCheckOutcome.NotTested },
        { "ff fd 23", CredCheckOutcome.NotTested },
        { " ff fd 23\n", CredCheckOutcome.NotTested },
        { Hex(Bytes(Iac, Will, 1, "user@host:~$ ")), CredCheckOutcome.Accepted },
        { Hex(Bytes("Last failed login: today\r\nuser@host:~$ ")), CredCheckOutcome.Accepted },
        { Hex(Bytes("Welcome\r\nLogin incorrect\r\n")), CredCheckOutcome.Rejected },
        { Hex(Bytes("\r\n \t\r\n")), CredCheckOutcome.NotTested },
        { "zz 41", CredCheckOutcome.NotTested },
        { "414", CredCheckOutcome.NotTested },
        { "41 4", CredCheckOutcome.NotTested },
        { "not hex at all", CredCheckOutcome.NotTested },
        { "", CredCheckOutcome.NotTested },
    };

    [Theory]
    [MemberData(nameof(TelnetHexDumps))]
    public void ATelnetHexDump_IsReadBackIntoBytesBeforeItIsClassified(string dump, CredCheckOutcome outcome)
    {
        CredCheckResult result = DefaultCredentialEngine.ClassifyTelnetHexDump(dump);

        Assert.Equal(outcome, result.Outcome);
        Assert.False(result.StopsPort);
    }

    [Fact]
    public void ANullTelnetHexDump_IsNotTested()
    {
        Assert.Equal(CredCheckOutcome.NotTested, DefaultCredentialEngine.ClassifyTelnetHexDump(null).Outcome);
    }

    [Theory]
    [InlineData(new byte[] { 255, 253, 36, (byte)'a', (byte)'b' }, "ab")]
    [InlineData(new byte[] { (byte)'a', 255, 255, (byte)'b' }, "ab")]
    [InlineData(new byte[] { 255, 250, 24, 0, (byte)'x', 255, 240, (byte)'o', (byte)'k' }, "ok")]
    [InlineData(new byte[] { 255, 250, 24, 255, 255, 240, (byte)'x', 255, 240, (byte)'o', (byte)'k' }, "ok")]
    [InlineData(new byte[] { (byte)'o', (byte)'k', 255 }, "ok")]
    [InlineData(new byte[] { (byte)'o', (byte)'k', 255, 251 }, "ok")]
    [InlineData(new byte[] { (byte)'o', 255, 250, 24, 1, 2, 3 }, "o")]
    [InlineData(new byte[] { (byte)'a', 0, 1, 200, (byte)'b', 13, 10 }, "ab\r\n")]
    public void TheTelnetNegotiation_IsTakenOutWithItsOptionBytes(byte[] reply, string text)
    {
        Assert.Equal(text, DefaultCredentialEngine.StripTelnetNegotiation(reply, reply.Length));
    }

    [Fact]
    public void ALengthBeyondTheBuffer_NeverReadsPastIt()
    {
        byte[] reply = Bytes("ok");

        Assert.Equal("ok", DefaultCredentialEngine.StripTelnetNegotiation(reply, int.MaxValue));
        Assert.Equal(string.Empty, DefaultCredentialEngine.StripTelnetNegotiation(reply, -1));
    }

    // ── Builders ────────────────────────────────────────────────────

    /// <summary>The bytes as <c>od -An -tx1 -v</c> prints them: lowercase pairs, one space before each.</summary>
    private static string Hex(byte[] bytes)
        => " " + string.Join(" ", bytes.Select(static value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Bytes of the parts: a string as ASCII, a char or an int as one byte.</summary>
    private static byte[] Bytes(params object[] parts)
    {
        var bytes = new List<byte>();
        foreach (object part in parts)
        {
            switch (part)
            {
                case string text:
                    bytes.AddRange(Encoding.ASCII.GetBytes(text));
                    break;
                case char character:
                    bytes.Add((byte)character);
                    break;
                case byte value:
                    bytes.Add(value);
                    break;
                case int number:
                    bytes.Add((byte)number);
                    break;
                default:
                    throw new ArgumentException("Unsupported part.", nameof(parts));
            }
        }

        return [.. bytes];
    }

    /// <summary>An <c>R</c> message: the length counts itself, the code and the extra bytes.</summary>
    private static byte[] Authentication(int code, params byte[] extra)
    {
        var message = new List<byte> { (byte)'R' };
        message.AddRange(BigEndian(8 + extra.Length));
        message.AddRange(BigEndian(code));
        message.AddRange(extra);
        return [.. message];
    }

    /// <summary>An <c>E</c> message with a severity, an optional SQLSTATE and a message field.</summary>
    private static byte[] ErrorResponse(string? sqlState)
    {
        var fields = new List<byte>();
        fields.AddRange(Field('S', "FATAL"));
        if (sqlState is not null)
        {
            fields.AddRange(Field('C', sqlState));
        }

        fields.AddRange(Field('M', "password authentication failed"));
        fields.Add(0);

        var message = new List<byte> { (byte)'E' };
        message.AddRange(BigEndian(4 + fields.Count));
        message.AddRange(fields);
        return [.. message];
    }

    private static byte[] Field(char type, string value)
        => [(byte)type, .. Encoding.ASCII.GetBytes(value), 0];

    private static byte[] BigEndian(int value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
}
