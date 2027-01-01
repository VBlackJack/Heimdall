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

namespace Heimdall.TestSupport;

/// <summary>
/// A loopback SSH server that presents a host certificate and drops the connection after the
/// client's answer to the key exchange reply: a client reaches its host key decision and never
/// authentication. Whether that answer was NEWKEYS says which way the decision went.
/// </summary>
/// <remarks>
/// With <c>acceptSignIn</c> it goes on: it accepts the first authentication request and then
/// answers nothing else, as a gateway whose destination is filtered leaves a channel open
/// request pending.
/// </remarks>
internal sealed class FakeSshCertificateServer : IDisposable
{
    private const string KexAlgorithm = "ecdh-sha2-nistp256";
    private const string HostKeyAlgorithm = "ecdsa-sha2-nistp256";
    private const string CertificateAlgorithm = "ecdsa-sha2-nistp256-cert-v01@openssh.com";
    private const string CurveName = "nistp256";
    private const string ServerBanner = "SSH-2.0-HeimdallTestServer";
    private const byte MsgServiceRequest = 5;
    private const byte MsgServiceAccept = 6;
    private const byte MsgUserAuthRequest = 50;
    private const byte MsgUserAuthSuccess = 52;
    private const string UserAuthService = "ssh-userauth";
    private const int CipherBlockLength = 16;
    private const int MacLength = 32;

    /// <summary>Packets each side sends before the keys are on: KEXINIT, the ECDH message, NEWKEYS.</summary>
    private const uint FirstEncryptedSequence = 3;

    private const byte MsgKexInit = 20;
    private const byte MsgNewKeys = 21;
    private const byte MsgKexEcdhInit = 30;
    private const byte MsgKexEcdhReply = 31;
    private const int PacketAlignment = 8;
    private const int MinimumPadding = 4;
    private const int CookieLength = 16;
    private const int CoordinateLength = 32;
    private const byte UncompressedPoint = 4;
    private static readonly TimeSpan ExchangeBudget = TimeSpan.FromSeconds(30);

    private readonly List<Task> _served = [];
    private volatile bool _newKeysReceived;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly ECDsa _hostKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly bool _acceptSignIn;

    /// <param name="certify">Issues the certificate of the server's plain host key.</param>
    /// <param name="acceptSignIn">Carries on after the key exchange and accepts the sign-in.</param>
    public FakeSshCertificateServer(Func<byte[], byte[]> certify, bool acceptSignIn = false)
    {
        _acceptSignIn = acceptSignIn;
        Certificate = certify(HostKeyBlob(_hostKey));
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    /// <summary>The certificate blob the server presents.</summary>
    public byte[] Certificate { get; }

    /// <summary>The SHA-256 fingerprint of the plain key the certificate certifies.</summary>
    public string Fingerprint => HostKeyFormats.ComputeSha256Fingerprint(HostKeyBlob(_hostKey));

    /// <summary>
    /// True when a client accepted the host key on any connection. Call once the client is done:
    /// it waits for every connection to end.
    /// </summary>
    public async Task<bool> ReceivedNewKeysAsync()
    {
        Task[] served;
        lock (_served)
        {
            served = [.. _served];
        }

        await Task.WhenAll(served).WaitAsync(ExchangeBudget).ConfigureAwait(false);
        return _newKeysReceived;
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

            lock (_served)
            {
                _served.Add(Task.Run(() => ServeAsync(client)));
            }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using CancellationTokenSource exchange = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                exchange.CancelAfter(ExchangeBudget);
                NetworkStream stream = client.GetStream();
                (byte[] secret, byte[] hash) = await ExchangeAsync(stream, exchange.Token).ConfigureAwait(false);
                byte[] answer = await ReadPacketAsync(stream, exchange.Token).ConfigureAwait(false);
                if (answer.Length > 0 && answer[0] == MsgNewKeys)
                {
                    _newKeysReceived = true;
                    if (_acceptSignIn)
                    {
                        await AcceptSignInAsync(stream, secret, hash, exchange.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
            {
                // A client that refuses the key drops the connection: the expected end.
            }
        }
    }

    private async Task<(byte[] Secret, byte[] Hash)> ExchangeAsync(NetworkStream stream, CancellationToken ct)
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
        byte[] hostKeyBlob = Certificate;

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
        byte[] raw = _hostKey.SignData(exchangeHash, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        byte[] signatureBlob = Concat(
            Str(Encoding.ASCII.GetBytes(HostKeyAlgorithm)),
            Str(Concat(Str(MPInt(raw[..CoordinateLength])), Str(MPInt(raw[CoordinateLength..])))));

        byte[] reply = Concat([MsgKexEcdhReply], Str(hostKeyBlob), Str(serverPoint), Str(signatureBlob));
        await WritePacketAsync(stream, reply, ct).ConfigureAwait(false);
        return (secret, exchangeHash);
    }

    private static async Task AcceptSignInAsync(
        NetworkStream stream,
        byte[] secret,
        byte[] hash,
        CancellationToken ct)
    {
        await WritePacketAsync(stream, [MsgNewKeys], ct).ConfigureAwait(false);

        byte[] Derive(char label, int length) =>
            SHA256.HashData(Concat(Str(MPInt(secret)), hash, [(byte)label], hash))[..length];

        using CounterModeCipher fromClient = new(Derive('C', CipherBlockLength), Derive('A', CipherBlockLength));
        using CounterModeCipher toClient = new(Derive('D', CipherBlockLength), Derive('B', CipherBlockLength));
        byte[] macKey = Derive('F', MacLength);
        uint sequence = FirstEncryptedSequence;

        async Task SendAsync(byte[] payload)
        {
            int padding = MinimumPadding;
            while ((sizeof(uint) + 1 + payload.Length + padding) % CipherBlockLength != 0)
            {
                padding++;
            }

            byte[] packet = new byte[sizeof(uint) + 1 + payload.Length + padding];
            BinaryPrimitives.WriteUInt32BigEndian(packet, (uint)(1 + payload.Length + padding));
            packet[sizeof(uint)] = (byte)padding;
            payload.CopyTo(packet, sizeof(uint) + 1);

            byte[] number = new byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32BigEndian(number, sequence++);
            byte[] mac = HMACSHA256.HashData(macKey, Concat(number, packet));
            toClient.Transform(packet);
            await stream.WriteAsync(Concat(packet, mac), ct).ConfigureAwait(false);
        }

        // The client's MAC is read and dropped: only the message number matters here.
        while (true)
        {
            byte[] first = new byte[CipherBlockLength];
            await stream.ReadExactlyAsync(first, ct).ConfigureAwait(false);
            fromClient.Transform(first);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(first);
            byte[] rest = new byte[sizeof(uint) + length - CipherBlockLength];
            await stream.ReadExactlyAsync(rest, ct).ConfigureAwait(false);
            fromClient.Transform(rest);
            await stream.ReadExactlyAsync(new byte[MacLength], ct).ConfigureAwait(false);

            byte message = first[sizeof(uint) + 1];
            if (message == MsgServiceRequest)
            {
                await SendAsync(Concat([MsgServiceAccept], Str(Encoding.ASCII.GetBytes(UserAuthService))))
                    .ConfigureAwait(false);
            }
            else if (message == MsgUserAuthRequest)
            {
                await SendAsync([MsgUserAuthSuccess]).ConfigureAwait(false);
            }
        }
    }

    /// <summary>AES in counter mode, one instance for each direction.</summary>
    private sealed class CounterModeCipher : IDisposable
    {
        private readonly Aes _aes = Aes.Create();
        private readonly byte[] _counter;

        public CounterModeCipher(byte[] key, byte[] counter)
        {
            _aes.Key = key;
            _counter = counter;
        }

        /// <summary>Transforms whole blocks in place.</summary>
        public void Transform(byte[] data)
        {
            for (int offset = 0; offset < data.Length; offset += CipherBlockLength)
            {
                byte[] stream = _aes.EncryptEcb(_counter, PaddingMode.None);
                for (int index = 0; index < CipherBlockLength; index++)
                {
                    data[offset + index] ^= stream[index];
                }

                for (int index = CipherBlockLength - 1; index >= 0 && ++_counter[index] == 0; index--)
                {
                }
            }
        }

        public void Dispose() => _aes.Dispose();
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
            KexAlgorithm, CertificateAlgorithm, "aes128-ctr", "aes128-ctr", "hmac-sha2-256", "hmac-sha2-256",
            "none", "none", string.Empty, string.Empty,
        ];
        List<byte[]> parts = new() { new[] { MsgKexInit }, RandomNumberGenerator.GetBytes(CookieLength) };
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
        StringBuilder line = new();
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
