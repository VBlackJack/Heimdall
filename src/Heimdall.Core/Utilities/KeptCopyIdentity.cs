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
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Logging;
using Heimdall.Core.Security;

namespace Heimdall.Core.Utilities;

/// <summary>
/// The identity of a kept editor copy: which remote file of which profile it is a copy of, as a
/// value that can sit in a marker file without naming the file.
/// </summary>
/// <remarks>
/// A keyed hash (HMAC-SHA256) under a per-user random secret, so the marker of a kept copy neither
/// reveals the remote path nor lets another account confirm a guess about it. The secret is created
/// on first use and stored protected for the current user (DPAPI, with entropy) under the data
/// root, next to the recovered-edit store.
/// <para>
/// A corrupt or foreign key file is never regenerated, since doing so would orphan every marker
/// made with the old secret: the identity stays unavailable (and callers write legacy markers)
/// until the owner deletes <see cref="SecretFileName"/> from the data root by hand.
/// </para>
/// <para>
/// Never throws: when the secret cannot be read or created the identity is unavailable (null), and
/// a caller then writes a legacy empty marker. Failures are logged with the exception type and its
/// HResult only: a path or a message carries the Windows account name or a remote path.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class KeptCopyIdentity
{
    /// <summary>The name of the protected secret file, directly under the data root.</summary>
    public const string SecretFileName = "kept-copy-identity.key";

    /// <summary>The purpose string that keys the DPAPI protection of the secret.</summary>
    public const string EntropyPurpose = "Heimdall.KeptCopyIdentity.v1";

    /// <summary>The size of the random secret, in bytes.</summary>
    public const int SecretLength = 32;

    /// <summary>
    /// How many times a first use or a read is attempted when the file is momentarily held by another
    /// process or thread (a sharing violation while a racing first use or a scanner has it open).
    /// </summary>
    private const int TransientAttempts = 6;

    /// <summary>The pause between two attempts, in milliseconds: the whole wait stays under 150 ms.</summary>
    private const int TransientRetryDelayMilliseconds = 25;

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(EntropyPurpose);

    private readonly string _dataRoot;

    /// <summary>Creates the identity source for one application data root.</summary>
    /// <param name="dataRoot">The resolved application data root (the <c>--data-dir</c> override included).</param>
    public KeptCopyIdentity(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        _dataRoot = dataRoot;
    }

    /// <summary>Computes the identity of a remote file of a profile.</summary>
    /// <remarks>
    /// The identity is a hash of exactly the strings given: the caller normalises them the same way
    /// every time (host lower-cased and without a port, the remote path in one canonical form), or
    /// the same file gets two identities. Compare identities with
    /// <see cref="CryptographicOperations.FixedTimeEquals(ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>
    /// on their bytes, not with string equality.
    /// </remarks>
    /// <returns>
    /// 64 lowercase hexadecimal characters, or null when an argument is null or the secret is unavailable.
    /// </returns>
    public string? Compute(string? profileId, string? host, string? remotePath)
    {
        if (profileId is null || host is null || remotePath is null)
        {
            return null;
        }

        byte[]? secret = TryGetOrCreateSecret();
        if (secret is null)
        {
            return null;
        }

        try
        {
            byte[] message = Encode(profileId, host, remotePath);
            byte[] mac = HMACSHA256.HashData(secret, message);
            return Convert.ToHexStringLower(mac);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            LogFailure(ex);
            return null;
        }
        finally
        {
            Array.Clear(secret);
        }
    }

    /// <summary>Each field as a 4-byte little-endian length then its UTF-8 bytes: no join can collide.</summary>
    private static byte[] Encode(string profileId, string host, string remotePath)
    {
        using MemoryStream stream = new();
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (string field in new[] { profileId, host, remotePath })
        {
            byte[] bytes = Encoding.UTF8.GetBytes(field);
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            stream.Write(length);
            stream.Write(bytes);
        }

        return stream.ToArray();
    }

    private byte[]? TryGetOrCreateSecret()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return GetOrCreateSecretOnce();
            }
            catch (Exception ex) when (attempt < TransientAttempts
                && ex is IOException or UnauthorizedAccessException)
            {
                // Another first use or a scanner holds the file for an instant: whoever won publishes
                // the key, so a short pause and another look finds it.
                Thread.Sleep(TransientRetryDelayMilliseconds);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
                or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                LogFailure(ex);
                return null;
            }
        }
    }

    private byte[]? GetOrCreateSecretOnce()
    {
        string path = Path.Combine(_dataRoot, SecretFileName);
        if (File.Exists(path))
        {
            return ReadSecret(path);
        }

        Directory.CreateDirectory(_dataRoot);
        byte[] fresh = RandomNumberGenerator.GetBytes(SecretLength);
        try
        {
            byte[] blob = ProtectedData.Protect(fresh, Entropy, DataProtectionScope.CurrentUser);
            PublishFirstWins(path, blob);
        }
        finally
        {
            Array.Clear(fresh);
        }

        // Whatever is on disk now is the secret: the first publisher won, so racing first uses agree.
        return ReadSecret(path);
    }

    /// <summary>
    /// Publishes the protected secret without ever replacing an existing one: it is written to an
    /// owner-only temporary file, then moved with no overwrite. When another first use got there
    /// first the move fails, the temporary file is removed, and the caller reads the winner's key.
    /// </summary>
    private static void PublishFirstWins(string path, byte[] blob)
    {
        string temp = path + ".tmp" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (FileStream stream = SecureFileWriter.CreateOwnerOnlyFileStream(temp))
            {
                stream.Write(blob);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: false);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Lost the race: the published key stays as it is.
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogFailure(ex);
            }
        }
    }

    private static byte[]? ReadSecret(string path)
    {
        // Shared with every other reader and with a rename, so a racing first use never blocks this read.
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] blob = new byte[checked((int)stream.Length)];
        stream.ReadExactly(blob);
        byte[] secret = ProtectedData.Unprotect(blob, Entropy, DataProtectionScope.CurrentUser);
        if (secret.Length != SecretLength)
        {
            Array.Clear(secret);
            FileLogger.Warn("The secret of the kept editor copy identity has an unexpected length; no identity is computed.");
            return null;
        }

        return secret;
    }

    private static void LogFailure(Exception ex)
        => FileLogger.Warn(
            $"The identity of a kept editor copy is unavailable ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
}
