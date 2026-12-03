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

using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;

namespace Heimdall.Core.Tests;

/// <summary>
/// The identity a kept editor copy carries in its marker: a keyed hash under a protected per-user
/// secret, never the remote path, and a marker reader that trusts nothing it did not write.
/// </summary>
[SupportedOSPlatform("windows")]
[Collection("FileLogger")]
public sealed class KeptCopyIdentityTests : IDisposable
{
    private const string Hex64 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-kept-identity",
        Guid.NewGuid().ToString("N"));

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(),
        "heimdall-kept-identity-log",
        Guid.NewGuid().ToString("N"));

    public KeptCopyIdentityTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory);
    }

    [Fact]
    public void Compute_IsSixtyFourLowercaseHexCharacters()
    {
        string? identity = new KeptCopyIdentity(_root).Compute("profile", "host", "/etc/hosts");

        Assert.NotNull(identity);
        Assert.Equal(64, identity.Length);
        Assert.True(EditorTempPaths.IsWellFormedIdentity(identity));
        Assert.Equal(identity.ToLowerInvariant(), identity);
    }

    [Fact]
    public void Compute_FieldsThatJoinToTheSameText_GiveDifferentIdentities()
    {
        KeptCopyIdentity source = new(_root);

        string? first = source.Compute("a|b", "c", "d");
        string? second = source.Compute("a", "b|c", "d");
        string? third = source.Compute("a", "b", "c|d");

        Assert.NotNull(first);
        Assert.NotEqual(first, second);
        Assert.NotEqual(second, third);
        Assert.NotEqual(first, third);
    }

    [Fact]
    public void Compute_IsStableAcrossCallsAndAcrossInstancesOfOneDataRoot()
    {
        string? first = new KeptCopyIdentity(_root).Compute("p", "h", "/x");
        string? second = new KeptCopyIdentity(_root).Compute("p", "h", "/x");
        KeptCopyIdentity same = new(_root);
        string? third = same.Compute("p", "h", "/x");
        string? fourth = same.Compute("p", "h", "/x");

        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.Equal(first, third);
        Assert.Equal(first, fourth);
        Assert.NotEqual(first, same.Compute("p", "h", "/y"));
        Assert.NotEqual(first, same.Compute("q", "h", "/x"));
    }

    [Fact]
    public async Task Compute_ParallelFirstUsesOnAnEmptyRoot_AllYieldOneIdentity()
    {
        const int Rounds = 100;
        const int Racers = 12;

        for (int round = 0; round < Rounds; round++)
        {
            string root = Path.Combine(_root, "race-" + round);
            using Barrier start = new(Racers);

            Task<string?>[] racers = Enumerable.Range(0, Racers)
                .Select(_ => Task.Run(() =>
                {
                    KeptCopyIdentity source = new(root);
                    start.SignalAndWait();
                    return source.Compute("p", "h", "/x");
                }))
                .ToArray();

            string?[] identities = await Task.WhenAll(racers);

            Assert.All(identities, identity => Assert.True(identity is not null, ReadLog()));
            Assert.Single(identities.Distinct());
            Assert.Equal(identities[0], new KeptCopyIdentity(root).Compute("p", "h", "/x"));
            Assert.Empty(Directory.GetFiles(root, "*.tmp*"));
        }
    }

    [Fact]
    public void Compute_ASecondDataRoot_HasItsOwnSecret()
    {
        string other = Path.Combine(_root, "other");

        string? here = new KeptCopyIdentity(_root).Compute("p", "h", "/x");
        string? there = new KeptCopyIdentity(other).Compute("p", "h", "/x");

        Assert.NotNull(there);
        Assert.NotEqual(here, there);
    }

    [Fact]
    public void Compute_StoresTheSecretProtectedForTheCurrentUser_AndKeysTheHashWithIt()
    {
        string? identity = new KeptCopyIdentity(_root).Compute("p", "h", "/x");
        byte[] onDisk = File.ReadAllBytes(Path.Combine(_root, KeptCopyIdentity.SecretFileName));

        byte[] secret = ProtectedData.Unprotect(
            onDisk,
            Encoding.UTF8.GetBytes(KeptCopyIdentity.EntropyPurpose),
            DataProtectionScope.CurrentUser);

        Assert.Equal(KeptCopyIdentity.SecretLength, secret.Length);
        Assert.NotEqual(secret, onDisk);

        byte[] message = [];
        foreach (string field in new[] { "p", "h", "/x" })
        {
            byte[] bytes = Encoding.UTF8.GetBytes(field);
            message = [.. message, .. BitConverter.GetBytes(bytes.Length), .. bytes];
        }

        Assert.Equal(Convert.ToHexStringLower(HMACSHA256.HashData(secret, message)), identity);
    }

    [Fact]
    public void Compute_AnUnreadableSecret_IsNullAndDoesNotThrow()
    {
        File.WriteAllBytes(Path.Combine(_root, KeptCopyIdentity.SecretFileName), [1, 2, 3, 4]);

        string? identity = new KeptCopyIdentity(_root).Compute("p", "h", "/x");

        Assert.Null(identity);
        Assert.Equal(
            [1, 2, 3, 4],
            File.ReadAllBytes(Path.Combine(_root, KeptCopyIdentity.SecretFileName)));
    }

    [Fact]
    public void Compute_ASecretThatCannotBeCreated_IsNull_AndTheLogCarriesTypeAndHResultOnly()
    {
        // A file where the data root should be: creating the folder fails with a message that names the path.
        string blocker = Path.Combine(_root, "blocker-folder-name-xyz");
        File.WriteAllBytes(blocker, []);

        string? identity = new KeptCopyIdentity(blocker).Compute("p", "h", "/x");

        Assert.Null(identity);
        string log = ReadLog();
        Assert.Contains("HResult 0x", log, StringComparison.Ordinal);
        Assert.DoesNotContain("blocker-folder-name-xyz", log, StringComparison.Ordinal);
    }

    [Fact]
    public void Compute_ANullField_IsNull()
    {
        KeptCopyIdentity source = new(_root);

        Assert.Null(source.Compute(null, "h", "/x"));
        Assert.Null(source.Compute("p", null, "/x"));
        Assert.Null(source.Compute("p", "h", null));
    }

    [Fact]
    public void TryMarkKept_WithAnIdentity_WritesExactlyTheIdentity_AndItReadsBack()
    {
        string directory = NewDirectory("with-identity");

        Assert.True(EditorTempPaths.TryMarkKept(directory, Hex64));

        Assert.Equal(Hex64, File.ReadAllText(Path.Combine(directory, EditorTempPaths.KeptMarkerFileName)));
        Assert.Equal(Hex64, EditorTempPaths.TryReadIdentity(directory));
        Assert.True(EditorTempPaths.IsMarkedKept(directory));
    }

    [Theory]
    [InlineData("/home/alice/secret.txt")]
    [InlineData("C:\\Users\\alice\\secret.txt")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef")]
    [InlineData("")]
    public void TryMarkKept_AnIdentityThatIsNotSixtyFourLowercaseHex_WritesTheLegacyEmptyMarker(string identity)
    {
        string directory = NewDirectory("bad-identity");

        Assert.True(EditorTempPaths.TryMarkKept(directory, identity));

        Assert.Empty(File.ReadAllBytes(Path.Combine(directory, EditorTempPaths.KeptMarkerFileName)));
        Assert.Null(EditorTempPaths.TryReadIdentity(directory));
    }

    [Fact]
    public void TryMarkKept_WithoutAnIdentity_WritesTheLegacyEmptyMarker_ThatStillCountsAsKept()
    {
        string directory = NewDirectory("legacy");

        Assert.True(EditorTempPaths.TryMarkKept(directory));

        Assert.True(EditorTempPaths.IsMarkedKept(directory));
        Assert.Null(EditorTempPaths.TryReadIdentity(directory));
    }

    [Fact]
    public void IsMarkedKept_AnEmptyMarkerFileWrittenByAnOlderBuild_IsKept()
    {
        string directory = NewDirectory("old-build");
        File.WriteAllBytes(Path.Combine(directory, EditorTempPaths.KeptMarkerFileName), []);

        Assert.True(EditorTempPaths.IsMarkedKept(directory));
        Assert.Null(EditorTempPaths.TryReadIdentity(directory));
    }

    [Theory]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeg")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\r\n")]
    [InlineData("C:\\Users\\alice\\Documents\\a-remote-file-name-that-is-long-enough.txt....")]
    public void TryReadIdentity_GarbageInTheMarker_IsNull(string content)
    {
        string directory = NewDirectory("garbage");
        File.WriteAllText(Path.Combine(directory, EditorTempPaths.KeptMarkerFileName), content);

        Assert.Null(EditorTempPaths.TryReadIdentity(directory));
        Assert.True(EditorTempPaths.IsMarkedKept(directory));
    }

    [Fact]
    public void TryReadIdentity_BinaryOrHugeOrMissingOrFolderMarker_IsNullAndDoesNotThrow()
    {
        string binary = NewDirectory("binary");
        File.WriteAllBytes(Path.Combine(binary, EditorTempPaths.KeptMarkerFileName), new byte[64]);
        string huge = NewDirectory("huge");
        File.WriteAllBytes(Path.Combine(huge, EditorTempPaths.KeptMarkerFileName), new byte[1_000_000]);
        string folder = NewDirectory("folder");
        Directory.CreateDirectory(Path.Combine(folder, EditorTempPaths.KeptMarkerFileName));

        Assert.Null(EditorTempPaths.TryReadIdentity(binary));
        Assert.Null(EditorTempPaths.TryReadIdentity(huge));
        Assert.Null(EditorTempPaths.TryReadIdentity(folder));
        Assert.Null(EditorTempPaths.TryReadIdentity(NewDirectory("none")));
        Assert.Null(EditorTempPaths.TryReadIdentity(Path.Combine(_root, "missing")));
        Assert.Null(EditorTempPaths.TryReadIdentity(null));
    }

    [Fact]
    public void TryUnmark_RemovesTheMarker_AndIsHarmlessWhenThereIsNone()
    {
        string directory = NewDirectory("unmark");
        EditorTempPaths.TryMarkKept(directory, Hex64);

        Assert.True(EditorTempPaths.TryUnmark(directory));
        Assert.False(EditorTempPaths.IsMarkedKept(directory));
        Assert.Null(EditorTempPaths.TryReadIdentity(directory));
        Assert.True(EditorTempPaths.TryUnmark(directory));
        Assert.False(EditorTempPaths.TryUnmark(null));
    }

    [Fact]
    public void CreateWorkingDirectory_ARestrictionFailure_LogsTheTypeAndHResultNotTheMessage()
    {
        UnauthorizedAccessException denied = new("distinctive-denial-message-xyz");

        Assert.Throws<EditorWorkingDirectoryUnprotectedException>(
            () => EditorTempPaths.CreateWorkingDirectory(_ => throw denied));

        string log = ReadLog();
        Assert.Contains("UnauthorizedAccessException", log, StringComparison.Ordinal);
        Assert.Contains("HResult 0x", log, StringComparison.Ordinal);
        Assert.DoesNotContain("distinctive-denial-message-xyz", log, StringComparison.Ordinal);
    }

    private string NewDirectory(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string? logFile = Directory.GetFiles(_logDirectory, "heimdall_*.log").FirstOrDefault();
        return logFile is null ? string.Empty : File.ReadAllText(logFile);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        foreach (string directory in new[] { _root, _logDirectory })
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup of this test's own folder.
            }
        }
    }
}
