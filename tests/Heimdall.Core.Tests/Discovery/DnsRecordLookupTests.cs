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

using System.Net;
using System.Text;
using Heimdall.Core.Discovery;

namespace Heimdall.Core.Tests.Discovery;

/// <summary>
/// The DNS client reads the answer code of the reply, so a name without the record is told from a
/// lookup that failed whatever the language of the system.
/// </summary>
public sealed class DnsRecordLookupTests
{
    private const ushort Id = 0x1234;
    private const string Name = "example.test";

    [Fact]
    public void BuildQuery_EncodesTheNameAndType()
    {
        byte[] query = DnsRecordLookup.BuildQuery(Id, Name, DnsRecordLookup.TypeCaa);

        Assert.Equal(0x12, query[0]);
        Assert.Equal(0x34, query[1]);
        Assert.Equal(1, query[5]); // one question
        byte[] expectedName = [7, .. "example"u8.ToArray(), 4, .. "test"u8.ToArray(), 0];
        Assert.Equal(expectedName, query[12..(12 + expectedName.Length)]);
        Assert.Equal(0x01, query[12 + expectedName.Length]);
        Assert.Equal(0x01, query[12 + expectedName.Length + 1]); // 257
    }

    [Fact]
    public void ParseReply_WithTxtAnswers_ReturnsTheJoinedStrings()
    {
        byte[] reply = Reply(0, DnsRecordLookup.TypeTxt, [Txt("v=spf1 ", "-all"), Txt("other")]);

        DnsLookupResult result = DnsRecordLookup.ParseReply(reply, Id, DnsRecordLookup.TypeTxt, out bool truncated);

        Assert.False(truncated);
        Assert.Equal(DnsLookupOutcome.Found, result.Outcome);
        Assert.Equal(["v=spf1 -all", "other"], result.Records);
    }

    [Fact]
    public void ParseReply_WithACaaAnswer_ReturnsFlagsTagAndValue()
    {
        byte[] reply = Reply(0, DnsRecordLookup.TypeCaa, [Caa(0, "issue", "ca.example")]);

        DnsLookupResult result = DnsRecordLookup.ParseReply(reply, Id, DnsRecordLookup.TypeCaa, out _);

        Assert.Equal("0 issue \"ca.example\"", Assert.Single(result.Records));
    }

    [Fact]
    public void ParseReply_WithNoAnswer_IsNoRecord()
    {
        DnsLookupResult result = DnsRecordLookup.ParseReply(Reply(0, DnsRecordLookup.TypeTxt, []), Id, DnsRecordLookup.TypeTxt, out _);

        Assert.Equal(DnsLookupOutcome.NoRecord, result.Outcome);
        Assert.True(result.IsAnswered);
    }

    [Fact]
    public void ParseReply_WithNameError_IsNameNotFound()
    {
        DnsLookupResult result = DnsRecordLookup.ParseReply(Reply(3, DnsRecordLookup.TypeTxt, []), Id, DnsRecordLookup.TypeTxt, out _);

        Assert.Equal(DnsLookupOutcome.NameNotFound, result.Outcome);
        Assert.True(result.IsAnswered);
    }

    [Theory]
    [InlineData(2)] // server failure
    [InlineData(5)] // refused
    public void ParseReply_WithAnErrorCode_IsFailed(int rcode)
    {
        DnsLookupResult result = DnsRecordLookup.ParseReply(Reply(rcode, DnsRecordLookup.TypeTxt, []), Id, DnsRecordLookup.TypeTxt, out _);

        Assert.Equal(DnsLookupOutcome.Failed, result.Outcome);
        Assert.False(result.IsAnswered);
    }

    [Fact]
    public void ParseReply_ForAnotherQuery_IsFailed()
    {
        byte[] reply = Reply(0, DnsRecordLookup.TypeTxt, [Txt("x")]);
        reply[1] ^= 0xFF;

        Assert.Equal(DnsLookupOutcome.Failed, DnsRecordLookup.ParseReply(reply, Id, DnsRecordLookup.TypeTxt, out _).Outcome);
    }

    [Fact]
    public void ParseReply_Truncated_SaysSo()
    {
        byte[] reply = Reply(0, DnsRecordLookup.TypeTxt, []);
        reply[2] |= 0x02;

        DnsRecordLookup.ParseReply(reply, Id, DnsRecordLookup.TypeTxt, out bool truncated);

        Assert.True(truncated);
    }

    [Fact]
    public void ParseReply_CutShort_IsFailed()
    {
        byte[] reply = Reply(0, DnsRecordLookup.TypeTxt, [Txt("v=spf1 -all")]);

        Assert.Equal(DnsLookupOutcome.Failed, DnsRecordLookup.ParseReply(reply[..^4], Id, DnsRecordLookup.TypeTxt, out _).Outcome);
    }

    [Fact]
    public async Task QueryAsync_WhenNoResolverAnswers_IsFailed()
    {
        // A documentation address (RFC 5737) never answers: the lookup times out or cannot be sent.
        DnsLookupResult result = await DnsRecordLookup.QueryAsync(
            Name, DnsRecordLookup.TypeTxt, [IPAddress.Parse("192.0.2.1")], TimeSpan.FromMilliseconds(200), CancellationToken.None);

        Assert.Equal(DnsLookupOutcome.Failed, result.Outcome);
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private static byte[] Reply(int rcode, ushort type, IReadOnlyList<byte[]> rdatas)
    {
        byte[] query = DnsRecordLookup.BuildQuery(Id, Name, type);
        var reply = new List<byte>(query);
        reply[2] = 0x81; // response, recursion desired
        reply[3] = (byte)(0x80 | rcode); // recursion available
        reply[7] = (byte)rdatas.Count;
        foreach (byte[] rdata in rdatas)
        {
            reply.AddRange([0xC0, 0x0C]); // pointer to the question name
            reply.Add((byte)(type >> 8));
            reply.Add((byte)type);
            reply.AddRange([0x00, 0x01, 0x00, 0x00, 0x0E, 0x10]); // class IN, TTL 3600
            reply.Add((byte)(rdata.Length >> 8));
            reply.Add((byte)rdata.Length);
            reply.AddRange(rdata);
        }

        return [.. reply];
    }

    private static byte[] Txt(params string[] strings)
    {
        var data = new List<byte>();
        foreach (string text in strings)
        {
            data.Add((byte)text.Length);
            data.AddRange(Encoding.ASCII.GetBytes(text));
        }

        return [.. data];
    }

    private static byte[] Caa(byte flags, string tag, string value) =>
        [flags, (byte)tag.Length, .. Encoding.ASCII.GetBytes(tag), .. Encoding.ASCII.GetBytes(value)];
}
