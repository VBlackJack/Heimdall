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
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Ssh;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace Heimdall.TestSupport;

/// <summary>A throwaway Ed25519 host certificate authority for tests.</summary>
internal sealed class TestHostAuthority
{
    private const uint HostCertificateType = 2;

    private readonly Ed25519PrivateKeyParameters _privateKey;

    public TestHostAuthority()
    {
        Ed25519KeyPairGenerator generator = new();
        generator.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        Org.BouncyCastle.Crypto.AsymmetricCipherKeyPair pair = generator.GenerateKeyPair();
        _privateKey = (Ed25519PrivateKeyParameters)pair.Private;
        PublicKey = PlainKey("ssh-ed25519", ((Ed25519PublicKeyParameters)pair.Public).GetEncoded());
    }

    public byte[] PublicKey { get; }

    public string Fingerprint => HostKeyFormats.ComputeSha256Fingerprint(PublicKey);

    public static byte[] NewEd25519HostKey() => PlainKey("ssh-ed25519", RandomNumberGenerator.GetBytes(32));

    /// <summary>A host certificate for a plain public key in SSH wire format.</summary>
    public byte[] Certify(
        byte[] hostKey,
        string principal,
        DateTimeOffset? validAfter = null,
        DateTimeOffset? validBefore = null,
        uint certificateType = HostCertificateType,
        string? criticalOption = null,
        bool tamperSignature = false,
        bool noPrincipal = false)
    {
        int typeLength = (int)BinaryPrimitives.ReadUInt32BigEndian(hostKey);
        string keyType = Encoding.ASCII.GetString(hostKey, sizeof(uint), typeLength);

        using MemoryStream body = new();
        Write(body, Encoding.ASCII.GetBytes(keyType + "-cert-v01@openssh.com"));
        Write(body, RandomNumberGenerator.GetBytes(32));

        // A certificate carries the key's own fields, in the same order, after the nonce.
        body.Write(hostKey.AsSpan(sizeof(uint) + typeLength));
        WriteUInt64(body, 7);
        WriteUInt32(body, certificateType);
        Write(body, "test-host"u8.ToArray());
        using (MemoryStream principals = new())
        {
            if (!noPrincipal)
            {
                Write(principals, Encoding.UTF8.GetBytes(principal));
            }

            Write(body, principals.ToArray());
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        WriteUInt64(body, (ulong)(validAfter ?? now.AddMinutes(-5)).ToUnixTimeSeconds());
        WriteUInt64(body, (ulong)(validBefore ?? now.AddHours(1)).ToUnixTimeSeconds());
        using (MemoryStream options = new())
        {
            if (criticalOption is not null)
            {
                Write(options, Encoding.ASCII.GetBytes(criticalOption));
                Write(options, []);
            }

            Write(body, options.ToArray());
        }

        Write(body, []);
        Write(body, []);
        Write(body, PublicKey);

        byte[] signed = body.ToArray();
        Ed25519Signer signer = new();
        signer.Init(true, _privateKey);
        signer.BlockUpdate(signed, 0, signed.Length);
        using MemoryStream signature = new();
        Write(signature, "ssh-ed25519"u8.ToArray());
        byte[] signatureBytes = signer.GenerateSignature();
        if (tamperSignature)
        {
            signatureBytes[0] ^= 0x01;
        }

        Write(signature, signatureBytes);
        Write(body, signature.ToArray());
        return body.ToArray();
    }

    private static byte[] PlainKey(string keyType, byte[] key)
    {
        using MemoryStream stream = new();
        Write(stream, Encoding.ASCII.GetBytes(keyType));
        Write(stream, key);
        return stream.ToArray();
    }

    private static void Write(Stream stream, byte[] value)
    {
        WriteUInt32(stream, (uint)value.Length);
        stream.Write(value);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteUInt64(Stream stream, ulong value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64BigEndian(buffer, value);
        stream.Write(buffer);
    }
}
