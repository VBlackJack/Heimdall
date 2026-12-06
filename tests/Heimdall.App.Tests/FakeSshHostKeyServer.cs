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
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A loopback SSH server that goes as far as the host key of the key exchange (ecdh-sha2-nistp256
/// with an ecdsa-sha2-nistp256 host key) and then drops the connection. A client therefore reaches
/// its host key decision and never gets as far as authentication, which is what a scanner test
/// needs: the decision is observable, the connection count proves no further pair was attempted,
/// and SSH.NET semantics guarantee the decision precedes authentication.
/// </summary>
internal sealed class FakeSshHostKeyServer : IDisposable
{
    private const string KexAlgorithm = "ecdh-sha2-nistp256";
    private const string HostKeyAlgorithm = "ecdsa-sha2-nistp256";
    private const string CurveName = "nistp256";
    private const string ServerBanner = "SSH-2.0-HeimdallTestServer";
    private const byte MsgKexInit = 20;
    private const byte MsgKexEcdhInit = 30;
    private const byte MsgKexEcdhReply = 31;
    private const int PacketAlignment = 8;
    private const int MinimumPadding = 4;
    private const int CookieLength = 16;
    private const int CoordinateLength = 32;
    private const byte UncompressedPoint = 4;
    private static readonly TimeSpan LingerAfterReply = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ExchangeBudget = TimeSpan.FromSeconds(30);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private ECDsa _hostKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private int _connections;

    public FakeSshHostKeyServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    /// <summary>How many TCP connections the server has accepted.</summary>
    public int Connections => Volatile.Read(ref _connections);

    /// <summary>The SHA-256 fingerprint of the host key the server presents now.</summary>
    public string Fingerprint => HostKeyFormats.ComputeSha256Fingerprint(HostKeyBlob(_hostKey));

    /// <summary>The key type the server presents.</summary>
    public string Algorithm => HostKeyAlgorithm;

    /// <summary>Makes the server present a different host key from the next connection on.</summary>
    public void RotateHostKey()
    {
        ECDsa previous = Interlocked.Exchange(ref _hostKey, ECDsa.Create(ECCurve.NamedCurves.nistP256));
        previous.Dispose();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            _acceptLoop.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The accept loop ends with the listener.
        }

        _cts.Dispose();
        _hostKey.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            Interlocked.Increment(ref _connections);
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var exchange = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                exchange.CancelAfter(ExchangeBudget);
                NetworkStream stream = client.GetStream();
                await ExchangeAsync(stream, exchange.Token).ConfigureAwait(false);
                await Task.Delay(LingerAfterReply, _cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
            {
                // A client that refuses the key drops the connection: the expected end.
            }
        }
    }

    private async Task ExchangeAsync(NetworkStream stream, CancellationToken ct)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(ServerBanner + "\r\n"), ct).ConfigureAwait(false);
        string clientBanner = await ReadLineAsync(stream, ct).ConfigureAwait(false);

        byte[] serverInit = BuildKexInit();
        await WritePacketAsync(stream, serverInit, ct).ConfigureAwait(false);
        byte[] clientInit = await ReadPacketAsync(stream, ct).ConfigureAwait(false);
        if (clientInit.Length == 0 || clientInit[0] != MsgKexInit)
        {
            throw new InvalidDataException("Expected a key exchange init.");
        }

        byte[] ecdhInit = await ReadPacketAsync(stream, ct).ConfigureAwait(false);
        if (ecdhInit.Length == 0 || ecdhInit[0] != MsgKexEcdhInit)
        {
            throw new InvalidDataException("Expected an ECDH init.");
        }

        byte[] clientPoint = ReadString(ecdhInit, 1);
        ECDsa hostKey = _hostKey;
        byte[] hostKeyBlob = HostKeyBlob(hostKey);

        using ECDiffieHellman ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        ECPoint serverPublic = ephemeral.ExportParameters(false).Q;
        byte[] serverPoint = EncodePoint(serverPublic);
        using ECDiffieHellman peer = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = clientPoint[1..(1 + CoordinateLength)],
                Y = clientPoint[(1 + CoordinateLength)..],
            },
        });
        byte[] secret = ephemeral.DeriveRawSecretAgreement(peer.PublicKey);

        byte[] hashInput = Concat(
            Str(Encoding.ASCII.GetBytes(clientBanner)),
            Str(Encoding.ASCII.GetBytes(ServerBanner)),
            Str(clientInit),
            Str(serverInit),
            Str(hostKeyBlob),
            Str(clientPoint),
            Str(serverPoint),
            Str(MPInt(secret)));
        byte[] exchangeHash = SHA256.HashData(hashInput);
        byte[] raw = hostKey.SignData(exchangeHash, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        byte[] signatureBlob = Concat(
            Str(Encoding.ASCII.GetBytes(HostKeyAlgorithm)),
            Str(Concat(Str(MPInt(raw[..CoordinateLength])), Str(MPInt(raw[CoordinateLength..])))));

        byte[] reply = Concat([MsgKexEcdhReply], Str(hostKeyBlob), Str(serverPoint), Str(signatureBlob));
        await WritePacketAsync(stream, reply, ct).ConfigureAwait(false);
    }

    private static byte[] HostKeyBlob(ECDsa key)
    {
        return Concat(
            Str(Encoding.ASCII.GetBytes(HostKeyAlgorithm)),
            Str(Encoding.ASCII.GetBytes(CurveName)),
            Str(EncodePoint(key.ExportParameters(false).Q)));
    }

    private static byte[] EncodePoint(ECPoint point) => Concat([UncompressedPoint], point.X!, point.Y!);

    private static byte[] BuildKexInit()
    {
        string[] lists =
        [
            KexAlgorithm, HostKeyAlgorithm, "aes128-ctr", "aes128-ctr", "hmac-sha2-256", "hmac-sha2-256",
            "none", "none", string.Empty, string.Empty,
        ];
        var parts = new List<byte[]> { new[] { MsgKexInit }, RandomNumberGenerator.GetBytes(CookieLength) };
        parts.AddRange(lists.Select(static name => Str(Encoding.ASCII.GetBytes(name))));
        parts.Add([0]);
        parts.Add(new byte[sizeof(uint)]);
        return Concat([.. parts]);
    }

    private static byte[] MPInt(byte[] unsignedBigEndian)
    {
        int start = 0;
        while (start < unsignedBigEndian.Length && unsignedBigEndian[start] == 0)
        {
            start++;
        }

        byte[] trimmed = unsignedBigEndian[start..];
        return trimmed.Length > 0 && (trimmed[0] & 0x80) != 0 ? Concat([0], trimmed) : trimmed;
    }

    private static byte[] Str(byte[] value)
    {
        byte[] result = new byte[sizeof(uint) + value.Length];
        BinaryPrimitives.WriteUInt32BigEndian(result, (uint)value.Length);
        value.CopyTo(result, sizeof(uint));
        return result;
    }

    private static byte[] ReadString(byte[] data, int offset)
    {
        uint length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
        return data[(offset + sizeof(uint))..(offset + sizeof(uint) + (int)length)];
    }

    private static byte[] Concat(params byte[][] parts)
    {
        return [.. parts.SelectMany(static part => part)];
    }

    private static async Task WritePacketAsync(NetworkStream stream, byte[] payload, CancellationToken ct)
    {
        int padding = MinimumPadding;
        while ((1 + payload.Length + padding) % PacketAlignment != 0)
        {
            padding++;
        }

        byte[] packet = new byte[sizeof(uint) + 1 + payload.Length + padding];
        BinaryPrimitives.WriteUInt32BigEndian(packet, (uint)(1 + payload.Length + padding));
        packet[sizeof(uint)] = (byte)padding;
        payload.CopyTo(packet, sizeof(uint) + 1);
        await stream.WriteAsync(packet, ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadPacketAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] header = new byte[sizeof(uint) + 1];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
        int padding = header[sizeof(uint)];
        byte[] body = new byte[(int)length - 1];
        await stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return body[..(body.Length - padding)];
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var line = new StringBuilder();
        byte[] one = new byte[1];
        while (true)
        {
            await stream.ReadExactlyAsync(one, ct).ConfigureAwait(false);
            if (one[0] == (byte)'\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            line.Append((char)one[0]);
        }
    }
}
