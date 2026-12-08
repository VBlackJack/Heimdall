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
using System.Net.Sockets;
using System.Text;

namespace Heimdall.Core.Security;

/// <summary>What a server answered to one hand-built TLS ClientHello.</summary>
public enum TlsHelloVerdict
{
    /// <summary>The server answered with a ServerHello for the offered version.</summary>
    Accepted,

    /// <summary>The server answered with an alert, or chose another version than the one offered.</summary>
    Refused,

    /// <summary>The server closed the connection without sending a byte.</summary>
    Closed,

    /// <summary>No TLS answer could be read: connection failure, timeout, or bytes that are not TLS.</summary>
    Unread,
}

/// <summary>The outcome of one ClientHello, with the version and suite the server chose when it accepted.</summary>
/// <param name="Verdict">What the server answered.</param>
/// <param name="ServerVersion">The version in the ServerHello, when one was read.</param>
/// <param name="CipherSuite">The cipher suite in the ServerHello, when one was read.</param>
public readonly record struct TlsHelloResult(TlsHelloVerdict Verdict, ushort? ServerVersion, ushort? CipherSuite)
{
    /// <summary>A result without a ServerHello.</summary>
    public static TlsHelloResult Of(TlsHelloVerdict verdict) => new(verdict, null, null);
}

/// <summary>
/// Sends a hand-built TLS ClientHello and reads only the server's first answer, without finishing a
/// handshake. The offer does not depend on this computer's TLS stack, so a version or a cipher suite
/// that Windows refuses to offer (SSL 3.0, TLS 1.0, TLS 1.1, RC4, 3DES, NULL, EXPORT) can still be
/// asked for, and the server's choice read.
/// </summary>
public static class TlsHelloProbe
{
    /// <summary>SSL 3.0 on the wire.</summary>
    public const ushort Ssl30 = 0x0300;

    /// <summary>TLS 1.0 on the wire.</summary>
    public const ushort Tls10 = 0x0301;

    /// <summary>TLS 1.1 on the wire.</summary>
    public const ushort Tls11 = 0x0302;

    /// <summary>TLS 1.2 on the wire.</summary>
    public const ushort Tls12 = 0x0303;

    private const byte ContentTypeAlert = 21;
    private const byte ContentTypeHandshake = 22;
    private const byte HandshakeTypeClientHello = 1;
    private const byte HandshakeTypeServerHello = 2;
    private const int RecordHeaderLength = 5;
    private const int RandomLength = 32;
    private const int MaxRecordLength = 16_384 + 2_048;

    /// <summary>TLS_EMPTY_RENEGOTIATION_INFO_SCSV, offered so a server that requires secure renegotiation answers.</summary>
    private const ushort RenegotiationScsv = 0x00FF;

    private const ushort ExtensionServerName = 0x0000;
    private const ushort ExtensionSupportedGroups = 0x000A;
    private const ushort ExtensionEcPointFormats = 0x000B;
    private const ushort ExtensionSignatureAlgorithms = 0x000D;

    /// <summary>x25519, secp256r1, secp384r1, secp521r1.</summary>
    private static readonly ushort[] SupportedGroups = [0x001D, 0x0017, 0x0018, 0x0019];

    /// <summary>ECDSA and RSA PKCS#1 with SHA-256/384/512, RSA-PSS, then the SHA-1 forms an old server may need.</summary>
    private static readonly ushort[] SignatureAlgorithms =
        [0x0403, 0x0503, 0x0603, 0x0804, 0x0805, 0x0806, 0x0401, 0x0501, 0x0601, 0x0203, 0x0201];

    /// <summary>
    /// The suites offered when only the protocol version is under test: what a server of the
    /// SSL 3.0 to TLS 1.1 era accepts, so a refusal means the version and not the suites.
    /// </summary>
    public static IReadOnlyList<ushort> VersionProbeSuites { get; } =
    [
        0xC014, 0xC013, 0xC00A, 0xC009, // ECDHE with AES-CBC
        0x0039, 0x0033,                 // DHE-RSA with AES-CBC
        0x0035, 0x002F,                 // RSA with AES-CBC
        0x000A, 0x0016,                 // 3DES
        0x0005, 0x0004,                 // RC4
    ];

    /// <summary>The weak suites a server must not accept, by IANA code point, with their IANA names.</summary>
    public static IReadOnlyDictionary<ushort, string> WeakSuites { get; } = new Dictionary<ushort, string>
    {
        [0x0004] = "TLS_RSA_WITH_RC4_128_MD5",
        [0x0005] = "TLS_RSA_WITH_RC4_128_SHA",
        [0xC011] = "TLS_ECDHE_RSA_WITH_RC4_128_SHA",
        [0xC007] = "TLS_ECDHE_ECDSA_WITH_RC4_128_SHA",
        [0x000A] = "TLS_RSA_WITH_3DES_EDE_CBC_SHA",
        [0x0016] = "TLS_DHE_RSA_WITH_3DES_EDE_CBC_SHA",
        [0x0013] = "TLS_DHE_DSS_WITH_3DES_EDE_CBC_SHA",
        [0xC012] = "TLS_ECDHE_RSA_WITH_3DES_EDE_CBC_SHA",
        [0xC008] = "TLS_ECDHE_ECDSA_WITH_3DES_EDE_CBC_SHA",
        [0x0009] = "TLS_RSA_WITH_DES_CBC_SHA",
        [0x0015] = "TLS_DHE_RSA_WITH_DES_CBC_SHA",
        [0x0012] = "TLS_DHE_DSS_WITH_DES_CBC_SHA",
        [0x0003] = "TLS_RSA_EXPORT_WITH_RC4_40_MD5",
        [0x0006] = "TLS_RSA_EXPORT_WITH_RC2_CBC_40_MD5",
        [0x0008] = "TLS_RSA_EXPORT_WITH_DES40_CBC_SHA",
        [0x0011] = "TLS_DHE_DSS_EXPORT_WITH_DES40_CBC_SHA",
        [0x0014] = "TLS_DHE_RSA_EXPORT_WITH_DES40_CBC_SHA",
        [0x0001] = "TLS_RSA_WITH_NULL_MD5",
        [0x0002] = "TLS_RSA_WITH_NULL_SHA",
        [0x003B] = "TLS_RSA_WITH_NULL_SHA256",
        [0xC006] = "TLS_ECDHE_ECDSA_WITH_NULL_SHA",
        [0xC010] = "TLS_ECDHE_RSA_WITH_NULL_SHA",
        [0x0018] = "TLS_DH_anon_WITH_RC4_128_MD5",
        [0x001B] = "TLS_DH_anon_WITH_3DES_EDE_CBC_SHA",
        [0x0034] = "TLS_DH_anon_WITH_AES_128_CBC_SHA",
        [0x003A] = "TLS_DH_anon_WITH_AES_256_CBC_SHA",
        [0x00A6] = "TLS_DH_anon_WITH_AES_128_GCM_SHA256",
        [0xC018] = "TLS_ECDH_anon_WITH_AES_128_CBC_SHA",
        [0xC019] = "TLS_ECDH_anon_WITH_AES_256_CBC_SHA",
    };

    /// <summary>
    /// Builds one TLS record holding a ClientHello for <paramref name="version"/> that offers
    /// <paramref name="suites"/> and nothing else. SSL 3.0 carries no extension; TLS adds the
    /// elliptic-curve extensions, and TLS 1.2 the signature algorithms. A server name is sent only
    /// when <paramref name="serverName"/> is a DNS name, never an address.
    /// </summary>
    public static byte[] BuildClientHello(ushort version, IReadOnlyList<ushort> suites, string? serverName = null)
    {
        ArgumentNullException.ThrowIfNull(suites);
        if (suites.Count == 0)
        {
            throw new ArgumentException("At least one cipher suite is required.", nameof(suites));
        }

        var body = new List<byte>(256);
        AppendUInt16(body, version);
        body.AddRange(RandomBytes());
        body.Add(0); // empty session id

        AppendUInt16(body, (ushort)((suites.Count + 1) * 2));
        foreach (ushort suite in suites)
        {
            AppendUInt16(body, suite);
        }
        AppendUInt16(body, RenegotiationScsv);

        body.Add(1); // one compression method
        body.Add(0); // null compression

        if (version > Ssl30)
        {
            var extensions = BuildExtensions(version, serverName);
            AppendUInt16(body, (ushort)extensions.Count);
            body.AddRange(extensions);
        }

        var handshake = new List<byte>(body.Count + 4) { HandshakeTypeClientHello };
        AppendUInt24(handshake, body.Count);
        handshake.AddRange(body);

        // The record layer of a ClientHello says TLS 1.0 at most: some servers drop a higher one.
        var record = new List<byte>(handshake.Count + RecordHeaderLength) { ContentTypeHandshake };
        AppendUInt16(record, version == Ssl30 ? Ssl30 : Tls10);
        AppendUInt16(record, (ushort)handshake.Count);
        record.AddRange(handshake);
        return [.. record];
    }

    /// <summary>
    /// Reads the server's first answer from the bytes received. <paramref name="received"/> is
    /// everything read before the connection closed or enough bytes were read.
    /// </summary>
    /// <param name="received">The bytes the server sent, from the first one.</param>
    /// <param name="requestedVersion">The version the ClientHello offered.</param>
    public static TlsHelloResult ParseServerReply(ReadOnlySpan<byte> received, ushort requestedVersion)
    {
        if (received.Length == 0)
        {
            return TlsHelloResult.Of(TlsHelloVerdict.Closed);
        }

        if (received.Length < RecordHeaderLength || received[1] != 0x03)
        {
            return TlsHelloResult.Of(TlsHelloVerdict.Unread);
        }

        byte contentType = received[0];
        int recordLength = BinaryPrimitives.ReadUInt16BigEndian(received.Slice(3, 2));
        ReadOnlySpan<byte> fragment = received[RecordHeaderLength..];
        if (recordLength > MaxRecordLength)
        {
            return TlsHelloResult.Of(TlsHelloVerdict.Unread);
        }

        if (contentType == ContentTypeAlert)
        {
            return TlsHelloResult.Of(TlsHelloVerdict.Refused);
        }

        if (contentType != ContentTypeHandshake)
        {
            return TlsHelloResult.Of(TlsHelloVerdict.Unread);
        }

        // type (1) + length (3) + version (2) + random (32) + session id length (1)
        const int fixedPrefix = 1 + 3 + 2 + RandomLength + 1;
        if (fragment.Length < fixedPrefix || fragment[0] != HandshakeTypeServerHello)
        {
            return TlsHelloResult.Of(TlsHelloVerdict.Unread);
        }

        ushort serverVersion = BinaryPrimitives.ReadUInt16BigEndian(fragment.Slice(4, 2));
        int sessionIdLength = fragment[fixedPrefix - 1];
        int suiteOffset = fixedPrefix + sessionIdLength;
        if (sessionIdLength > 32 || fragment.Length < suiteOffset + 2)
        {
            return TlsHelloResult.Of(TlsHelloVerdict.Unread);
        }

        ushort suite = BinaryPrimitives.ReadUInt16BigEndian(fragment.Slice(suiteOffset, 2));
        TlsHelloVerdict verdict = serverVersion == requestedVersion ? TlsHelloVerdict.Accepted : TlsHelloVerdict.Refused;
        return new TlsHelloResult(verdict, serverVersion, suite);
    }

    /// <summary>
    /// Connects to <paramref name="host"/>:<paramref name="port"/>, sends a ClientHello for
    /// <paramref name="version"/> offering <paramref name="suites"/>, and reads the first answer.
    /// A connection failure or a timeout is <see cref="TlsHelloVerdict.Unread"/>, never a refusal.
    /// </summary>
    public static async Task<TlsHelloResult> ProbeAsync(
        string host,
        int port,
        ushort version,
        IReadOnlyList<ushort> suites,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        byte[] hello = BuildClientHello(version, suites, IPAddress.TryParse(host, out _) ? null : host);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            using NetworkStream stream = tcp.GetStream();
            await stream.WriteAsync(hello, timeoutCts.Token).ConfigureAwait(false);

            byte[] received = await ReadFirstRecordAsync(stream, timeoutCts.Token).ConfigureAwait(false);
            return ParseServerReply(received, version);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TlsHelloResult.Of(TlsHelloVerdict.Unread);
        }
        catch (IOException)
        {
            // A reset right after the hello is how some servers refuse it; it says nothing certain.
            return TlsHelloResult.Of(TlsHelloVerdict.Unread);
        }
        catch (SocketException)
        {
            return TlsHelloResult.Of(TlsHelloVerdict.Unread);
        }
    }

    /// <summary>Reads the first record (header and as much of its fragment as a ServerHello needs).</summary>
    private static async Task<byte[]> ReadFirstRecordAsync(NetworkStream stream, CancellationToken ct)
    {
        var received = new List<byte>(512);
        var buffer = new byte[512];
        int wanted = RecordHeaderLength;
        while (received.Count < wanted)
        {
            int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            received.AddRange(buffer.AsSpan(0, read).ToArray());
            if (received.Count >= RecordHeaderLength && wanted == RecordHeaderLength)
            {
                int recordLength = (received[3] << 8) | received[4];
                if (received[0] != ContentTypeHandshake && received[0] != ContentTypeAlert)
                {
                    break;
                }

                // A ServerHello's suite is within its first 80 bytes; an alert is 2 bytes.
                wanted = RecordHeaderLength + Math.Min(recordLength, 80);
            }
        }

        return [.. received];
    }

    private static List<byte> BuildExtensions(ushort version, string? serverName)
    {
        var extensions = new List<byte>(128);

        if (!string.IsNullOrWhiteSpace(serverName))
        {
            byte[] name = Encoding.ASCII.GetBytes(serverName);
            var data = new List<byte>(name.Length + 5);
            AppendUInt16(data, (ushort)(name.Length + 3));
            data.Add(0); // host_name
            AppendUInt16(data, (ushort)name.Length);
            data.AddRange(name);
            AppendExtension(extensions, ExtensionServerName, data);
        }

        var groups = new List<byte>(SupportedGroups.Length * 2 + 2);
        AppendUInt16(groups, (ushort)(SupportedGroups.Length * 2));
        foreach (ushort group in SupportedGroups)
        {
            AppendUInt16(groups, group);
        }
        AppendExtension(extensions, ExtensionSupportedGroups, groups);

        AppendExtension(extensions, ExtensionEcPointFormats, [1, 0]); // uncompressed only

        if (version >= Tls12)
        {
            var algorithms = new List<byte>(SignatureAlgorithms.Length * 2 + 2);
            AppendUInt16(algorithms, (ushort)(SignatureAlgorithms.Length * 2));
            foreach (ushort algorithm in SignatureAlgorithms)
            {
                AppendUInt16(algorithms, algorithm);
            }
            AppendExtension(extensions, ExtensionSignatureAlgorithms, algorithms);
        }

        return extensions;
    }

    private static void AppendExtension(List<byte> target, ushort type, IReadOnlyCollection<byte> data)
    {
        AppendUInt16(target, type);
        AppendUInt16(target, (ushort)data.Count);
        target.AddRange(data);
    }

    private static byte[] RandomBytes()
    {
        var random = new byte[RandomLength];
        System.Security.Cryptography.RandomNumberGenerator.Fill(random);
        return random;
    }

    private static void AppendUInt16(List<byte> target, ushort value)
    {
        target.Add((byte)(value >> 8));
        target.Add((byte)value);
    }

    private static void AppendUInt24(List<byte> target, int value)
    {
        target.Add((byte)(value >> 16));
        target.Add((byte)(value >> 8));
        target.Add((byte)value);
    }
}
