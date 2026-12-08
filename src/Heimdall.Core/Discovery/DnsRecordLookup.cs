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

using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Heimdall.Core.Discovery;

/// <summary>What a DNS lookup established about a name and record type.</summary>
public enum DnsLookupOutcome
{
    /// <summary>The server answered with at least one record of the type.</summary>
    Found,

    /// <summary>The name exists but holds no record of the type (NOERROR, empty answer).</summary>
    NoRecord,

    /// <summary>The name does not exist (NXDOMAIN).</summary>
    NameNotFound,

    /// <summary>No server gave an answer that can be read: timeout, refusal, failure, malformed reply.</summary>
    Failed,
}

/// <summary>The outcome of a lookup and the records found, as text.</summary>
/// <param name="Outcome">What the lookup established.</param>
/// <param name="Records">TXT strings joined per record, or CAA records as <c>flags tag "value"</c>.</param>
public sealed record DnsLookupResult(DnsLookupOutcome Outcome, IReadOnlyList<string> Records)
{
    /// <summary>A result with no record.</summary>
    public static DnsLookupResult Of(DnsLookupOutcome outcome) => new(outcome, []);

    /// <summary>Whether the lookup reached a verdict about the records (found or proven absent).</summary>
    public bool IsAnswered => Outcome != DnsLookupOutcome.Failed;
}

/// <summary>
/// A minimal DNS client (RFC 1035) for TXT and CAA records. It asks the resolvers this computer uses
/// directly, over UDP and then TCP when the answer is truncated, and tells a name that holds no record
/// from a lookup that failed: the answer code is read from the reply, never from a localized tool output.
/// </summary>
public static class DnsRecordLookup
{
    /// <summary>The TXT record type.</summary>
    public const ushort TypeTxt = 16;

    /// <summary>The CAA record type (RFC 8659).</summary>
    public const ushort TypeCaa = 257;

    private const int DnsPort = 53;
    private const int HeaderLength = 12;
    private const int MaxUdpReply = 4096;
    private const ushort ClassIn = 1;
    private const int RcodeNoError = 0;
    private const int RcodeNameError = 3;
    private const int MaxLabelLength = 63;
    private const int MaxCompressionJumps = 32;

    /// <summary>The resolvers configured on this computer's active interfaces, IPv4 first.</summary>
    public static IReadOnlyList<IPAddress> SystemResolvers()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().DnsAddresses)
                .Where(a => !(a.IsIPv6LinkLocal || a.IsIPv6SiteLocal))
                .Distinct()
                .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    /// <summary>
    /// Looks up <paramref name="name"/> for <paramref name="type"/> on each resolver in turn until one
    /// answers. Each resolver gets <paramref name="timeout"/>.
    /// </summary>
    public static async Task<DnsLookupResult> QueryAsync(
        string name,
        ushort type,
        IReadOnlyList<IPAddress> resolvers,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(resolvers);

        foreach (var resolver in resolvers)
        {
            var result = await QueryOneAsync(name, type, resolver, timeout, cancellationToken).ConfigureAwait(false);
            if (result.IsAnswered)
            {
                return result;
            }
        }

        return DnsLookupResult.Of(DnsLookupOutcome.Failed);
    }

    /// <summary>Builds a recursive query for one name and type.</summary>
    public static byte[] BuildQuery(ushort id, string name, ushort type)
    {
        var query = new List<byte>(HeaderLength + name.Length + 6);
        AppendUInt16(query, id);
        AppendUInt16(query, 0x0100); // standard query, recursion desired
        AppendUInt16(query, 1);      // one question
        AppendUInt16(query, 0);
        AppendUInt16(query, 0);
        AppendUInt16(query, 0);

        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            byte[] bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length is 0 or > MaxLabelLength)
            {
                throw new ArgumentException("The name holds an empty or over-long label.", nameof(name));
            }

            query.Add((byte)bytes.Length);
            query.AddRange(bytes);
        }

        query.Add(0);
        AppendUInt16(query, type);
        AppendUInt16(query, ClassIn);
        return [.. query];
    }

    /// <summary>
    /// Reads a reply to the query <paramref name="id"/>. A truncated reply is reported through
    /// <paramref name="truncated"/> so the caller can ask again over TCP.
    /// </summary>
    public static DnsLookupResult ParseReply(ReadOnlySpan<byte> reply, ushort id, ushort type, out bool truncated)
    {
        truncated = false;
        if (reply.Length < HeaderLength || BinaryPrimitives.ReadUInt16BigEndian(reply) != id)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.Failed);
        }

        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(reply[2..]);
        bool isResponse = (flags & 0x8000) != 0;
        truncated = (flags & 0x0200) != 0;
        int rcode = flags & 0x000F;
        if (!isResponse)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.Failed);
        }

        if (rcode == RcodeNameError)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.NameNotFound);
        }

        if (rcode != RcodeNoError || truncated)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.Failed);
        }

        int questions = BinaryPrimitives.ReadUInt16BigEndian(reply[4..]);
        int answers = BinaryPrimitives.ReadUInt16BigEndian(reply[6..]);
        int offset = HeaderLength;
        try
        {
            for (int i = 0; i < questions; i++)
            {
                offset = SkipName(reply, offset) + 4;
            }

            var records = new List<string>();
            for (int i = 0; i < answers; i++)
            {
                offset = SkipName(reply, offset);
                ushort recordType = BinaryPrimitives.ReadUInt16BigEndian(reply[offset..]);
                int dataLength = BinaryPrimitives.ReadUInt16BigEndian(reply[(offset + 8)..]);
                int dataOffset = offset + 10;
                ReadOnlySpan<byte> data = reply.Slice(dataOffset, dataLength);
                offset = dataOffset + dataLength;

                // A CNAME on the way is followed by the resolver; only the asked type is kept.
                if (recordType != type)
                {
                    continue;
                }

                records.Add(type == TypeCaa ? ReadCaa(data) : ReadTxt(data));
            }

            return records.Count > 0
                ? new DnsLookupResult(DnsLookupOutcome.Found, records)
                : DnsLookupResult.Of(DnsLookupOutcome.NoRecord);
        }
        catch (ArgumentOutOfRangeException)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.Failed);
        }
        catch (IndexOutOfRangeException)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.Failed);
        }
        catch (InvalidDataException)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.Failed);
        }
    }

    private static async Task<DnsLookupResult> QueryOneAsync(
        string name, ushort type, IPAddress resolver, TimeSpan timeout, CancellationToken ct)
    {
        ushort id = (ushort)Random.Shared.Next(ushort.MaxValue + 1);
        byte[] query = BuildQuery(id, name, type);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            using var udp = new UdpClient(resolver.AddressFamily);
            udp.Connect(resolver, DnsPort);
            await udp.SendAsync(query, timeoutCts.Token).ConfigureAwait(false);
            UdpReceiveResult received = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            var result = ParseReply(received.Buffer.AsSpan(0, Math.Min(received.Buffer.Length, MaxUdpReply)), id, type, out bool truncated);
            if (!truncated)
            {
                return result;
            }

            using var tcp = new TcpClient(resolver.AddressFamily);
            await tcp.ConnectAsync(resolver, DnsPort, timeoutCts.Token).ConfigureAwait(false);
            using NetworkStream stream = tcp.GetStream();
            var framed = new byte[query.Length + 2];
            BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)query.Length);
            query.CopyTo(framed, 2);
            await stream.WriteAsync(framed, timeoutCts.Token).ConfigureAwait(false);

            var lengthBytes = new byte[2];
            await stream.ReadExactlyAsync(lengthBytes, timeoutCts.Token).ConfigureAwait(false);
            var reply = new byte[BinaryPrimitives.ReadUInt16BigEndian(lengthBytes)];
            await stream.ReadExactlyAsync(reply, timeoutCts.Token).ConfigureAwait(false);
            return ParseReply(reply, id, type, out _);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.Failed);
        }
        catch (SocketException)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.Failed);
        }
        catch (IOException)
        {
            return DnsLookupResult.Of(DnsLookupOutcome.Failed);
        }
    }

    private static int SkipName(ReadOnlySpan<byte> message, int offset)
    {
        for (int jumps = 0; jumps < MaxCompressionJumps; jumps++)
        {
            byte length = message[offset];
            if (length == 0)
            {
                return offset + 1;
            }

            if ((length & 0xC0) == 0xC0)
            {
                return offset + 2; // a pointer ends the name in place
            }

            offset += 1 + length;
        }

        throw new InvalidDataException("The name in the DNS reply does not end.");
    }

    private static string ReadTxt(ReadOnlySpan<byte> data)
    {
        var text = new StringBuilder();
        int offset = 0;
        while (offset < data.Length)
        {
            int length = data[offset];
            text.Append(Encoding.ASCII.GetString(data.Slice(offset + 1, length)));
            offset += 1 + length;
        }

        return text.ToString();
    }

    private static string ReadCaa(ReadOnlySpan<byte> data)
    {
        byte flags = data[0];
        int tagLength = data[1];
        string tag = Encoding.ASCII.GetString(data.Slice(2, tagLength));
        string value = Encoding.ASCII.GetString(data[(2 + tagLength)..]);
        return $"{flags} {tag} \"{value}\"";
    }

    private static void AppendUInt16(List<byte> target, ushort value)
    {
        target.Add((byte)(value >> 8));
        target.Add((byte)value);
    }
}
