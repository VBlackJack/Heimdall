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

using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A hashed known_hosts row refused because its key is revoked is counted in the report, and the
/// import logs carry line numbers and counts only: no host, hashed token or fingerprint.
/// </summary>
[Collection(PlinkStderrLogCollection.Name)]
public sealed class KnownHostsImportRefusedRevokedAndLogTests : IDisposable
{
    private const string RevokedHost = "revoked-sentinel.example";
    private const string ConflictHost = "conflict-sentinel.example";
    private const string MatchedHost = "matched-sentinel.example";
    private const string PatternHost = "*.pattern-sentinel.example";

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), $"heimdall-kh-revoked-log-{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public KnownHostsImportRefusedRevokedAndLogTests()
    {
        Directory.CreateDirectory(_directory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_directory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    [Fact]
    public void ImportFile_AHashedRowWhoseKeyIsRevoked_IsCountedAsRefusedRevoked()
    {
        var key = Convert.ToBase64String(Blob("ssh-ed25519"));
        var path = Write(
            $"@revoked [{RevokedHost}]:2222 ssh-ed25519 {key}\n{HashedTokenOf($"[{RevokedHost}]:2222")} ssh-ed25519 {key}\n");
        var service = new HostKeyTrustService(new HostKeyStore());

        var report = new KnownHostsImporter(service).ImportFile(path);

        Assert.Equal(1, report.RefusedRevoked);
        Assert.Equal(0, report.Imported);
        Assert.Empty(report.Conflicts);
        Assert.Empty(service.GetAllEntries());
    }

    [Fact]
    public void ImportFile_WithoutARevokedKey_CountsNoRefusedRevoked()
    {
        var key = Convert.ToBase64String(Blob("ssh-ed25519"));
        var path = Write($"{MatchedHost} ssh-ed25519 {key}\n");

        var report = new KnownHostsImporter(new HostKeyTrustService(new HostKeyStore())).ImportFile(path);

        Assert.Equal(0, report.RefusedRevoked);
        Assert.Equal(1, report.Imported);
    }

    [Fact]
    public void ImportFile_LogsNoHostTokenOrFingerprint_ForARevokedRowAConflictAndAMatch()
    {
        var revokedKey = Blob("ssh-ed25519", 4);
        var storedKey = Blob("ssh-ed25519", 5);
        var otherKey = Blob("ssh-ed25519", 6);
        var matchedKey = Blob("ssh-ed25519", 7);
        var revokedToken = HashedTokenOf($"[{RevokedHost}]:2222");
        var store = new HostKeyStore();
        var service = new HostKeyTrustService(store);
        TrustStored(store, ConflictHost, storedKey);
        TrustStored(store, MatchedHost, matchedKey);
        var path = Write(
            $"@revoked [{RevokedHost}]:2222 ssh-ed25519 {Convert.ToBase64String(revokedKey)}\n"
            + $"{revokedToken} ssh-ed25519 {Convert.ToBase64String(revokedKey)}\n"
            + $"{ConflictHost} ssh-ed25519 {Convert.ToBase64String(otherKey)}\n"
            + $"{MatchedHost} ssh-ed25519 {Convert.ToBase64String(matchedKey)}\n"
            + $"{PatternHost} ssh-ed25519 {Convert.ToBase64String(matchedKey)}\n");

        var report = new KnownHostsImporter(service).ImportFile(path);

        FileLogger.Flush();
        var log = File.ReadAllText(Assert.Single(Directory.GetFiles(_directory, "heimdall_*.log")));
        Assert.Equal(1, report.RefusedRevoked);
        Assert.Single(report.Conflicts);
        Assert.Contains("known_hosts import", log, StringComparison.Ordinal);
        foreach (var forbidden in new[]
                 {
                     RevokedHost, ConflictHost, MatchedHost, "pattern-sentinel", "|1|", revokedToken,
                     "SHA256:",
                     HostKeyFormats.ComputeSha256Fingerprint(storedKey),
                     HostKeyFormats.ComputeSha256Fingerprint(otherKey),
                     HostKeyFormats.ComputeSha256Fingerprint(revokedKey),
                     HostKeyFormats.ComputeSha256Fingerprint(matchedKey),
                 })
        {
            Assert.DoesNotContain(forbidden, log, StringComparison.Ordinal);
        }
    }

    private static void TrustStored(HostKeyStore store, string host, byte[] blob)
        => store.TrustEntry(
            host,
            22,
            new HostKeyEntry(
                HostKeyFormats.ComputeSha256Fingerprint(blob),
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                "ssh-ed25519",
                HostKeySource.UserConfirmed)
            {
                PublicKeyBase64 = Convert.ToBase64String(blob)
            });

    private string Write(string content)
    {
        var path = Path.Combine(_directory, "known_hosts");
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }

    private static byte[] Blob(string type, byte tail = 4)
    {
        var name = Encoding.ASCII.GetBytes(type);
        return [0, 0, 0, (byte)name.Length, .. name, 1, 2, 3, tail];
    }

    private static string HashedTokenOf(string text)
    {
        byte[] salt = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }
}
