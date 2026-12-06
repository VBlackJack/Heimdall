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

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.Core.Configuration;
using Heimdall.Core.Utilities;

namespace Heimdall.Core.Tests;

/// <summary>
/// What the recovered-edit store keeps, how it protects it, and when it lets go. Every test runs
/// against a real temporary data root on the real file system and the real DPAPI.
/// </summary>
[SupportedOSPlatform("windows")]
[Collection("FileLogger")]
public sealed class RecoveredEditStoreTests : IDisposable
{
    private const string SecretText = "unsaved-secret-text-\u00e9\u4e2d";
    private const string HostMarker = "host-marker.example.test";
    private const string PathMarker = "/srv/path-marker/application.conf";
    private const string FileNameMarker = "file-marker.conf";
    private const string TitleMarker = "title-marker pane";
    private const string ProfileMarker = "profile-marker-id";
    private const int HeaderLength = 9;
    private const int MetaLengthOffset = 5;
    private const int DpapiFlagsOffset = 40;
    private const uint DpapiLocalMachineFlag = 0x4;

    private static readonly byte[] Utf16LeBom = [0xFF, 0xFE];

    private static readonly Regex EntryName = new(
        @"^[0-9a-f]{32}\.hrec\z",
        RegexOptions.CultureInvariant);

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-recovered-edit-tests",
        Guid.NewGuid().ToString("N"));

    private readonly Guid _processId = Guid.NewGuid();

    private string EditsDirectory => ApplicationDataPathResolver.GetRecoveredEditsDirectory(_root);

    private RecoveredEditStore NewStore() => new(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of a temporary folder.
        }
    }

    [Fact]
    public void RoundTrip_KeepsTheTextAndEveryField()
    {
        RecoveredEditStore store = NewStore();
        DateTimeOffset created = new(2026, 11, 30, 8, 15, 0, TimeSpan.Zero);

        Assert.True(store.TryWrite(Request(created: created), out string id));

        RecoveredEditEntry entry = Assert.Single(store.List(created));
        Assert.Equal(id, entry.Id);
        Assert.Equal(created, entry.CreatedUtc);
        Assert.Equal(_processId, entry.ProcessId);
        Assert.Equal(RecoveredEditReason.WorkspaceLocked, entry.Reason);
        Assert.Equal(ProfileMarker, entry.ProfileId);
        Assert.Equal(TitleMarker, entry.PaneTitle);
        Assert.Equal(HostMarker, entry.Host);
        Assert.Equal(PathMarker, entry.RemotePath);
        Assert.Equal(FileNameMarker, entry.FileName);
        Assert.Equal(RecoveredEditEncodingKind.Utf16LittleEndian, entry.EncodingKind);
        Assert.Equal(Utf16LeBom, entry.Preamble.ToArray());
        Assert.True(entry.DecodedWithFallback);
        Assert.False(entry.Offered);
        Assert.Equal(SecretText, store.TryReadText(id));
    }

    [Fact]
    public void RawFile_HoldsNeitherTheTextNorAnyMetadataValue_AndHasAnOpaqueName()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(), out _));

        string path = Assert.Single(Directory.GetFiles(EditsDirectory));
        Assert.Matches(EntryName, Path.GetFileName(path));
        byte[] raw = File.ReadAllBytes(path);

        foreach (string secret in new[] { SecretText, HostMarker, PathMarker, FileNameMarker, TitleMarker, ProfileMarker })
        {
            Assert.False(Contains(raw, Encoding.UTF8.GetBytes(secret)), "UTF-8 form of a value is in the file");
            Assert.False(Contains(raw, Encoding.Unicode.GetBytes(secret)), "UTF-16 form of a value is in the file");
        }
    }

    [Fact]
    public void Blobs_CannotBeDecryptedWithoutThePurposeEntropy()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(), out _));
        (byte[] meta, byte[] text) = SplitFile(Assert.Single(Directory.GetFiles(EditsDirectory)));

        Assert.ThrowsAny<CryptographicException>(
            () => ProtectedData.Unprotect(meta, null, DataProtectionScope.CurrentUser));
        Assert.ThrowsAny<CryptographicException>(
            () => ProtectedData.Unprotect(text, null, DataProtectionScope.CurrentUser));

        byte[] entropy = Encoding.UTF8.GetBytes(RecoveredEditStore.EntropyPurpose);
        Assert.Equal(
            SecretText,
            Encoding.UTF8.GetString(ProtectedData.Unprotect(text, entropy, DataProtectionScope.CurrentUser)));
    }

    [Fact]
    public void Blobs_AreProtectedForTheCurrentUser_NotTheMachine()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(), out _));
        (byte[] meta, byte[] text) = SplitFile(Assert.Single(Directory.GetFiles(EditsDirectory)));
        byte[] entropy = Encoding.UTF8.GetBytes(RecoveredEditStore.EntropyPurpose);

        // Unprotect ignores the scope it is given (the blob carries its own), so the proof is the
        // machine-scope flag inside the blob header. A blob protected on purpose with the machine
        // scope calibrates where that flag lives.
        byte[] machineScoped = ProtectedData.Protect([1], entropy, DataProtectionScope.LocalMachine);
        Assert.NotEqual(0u, ReadDpapiFlags(machineScoped) & DpapiLocalMachineFlag);
        Assert.Equal(0u, ReadDpapiFlags(meta) & DpapiLocalMachineFlag);
        Assert.Equal(0u, ReadDpapiFlags(text) & DpapiLocalMachineFlag);
    }

    [Fact]
    public void StrayTempFile_IsNeverListed_AndIsPurgedAfterAnHour()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(), out string keptId));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string young = Path.Combine(EditsDirectory, Guid.NewGuid().ToString("N") + RecoveredEditStore.TempExtension);
        string old = Path.Combine(EditsDirectory, Guid.NewGuid().ToString("N") + RecoveredEditStore.TempExtension);
        File.WriteAllText(young, "partial");
        File.WriteAllText(old, "partial");
        File.SetCreationTimeUtc(young, (now - TimeSpan.FromMinutes(59)).UtcDateTime);
        File.SetCreationTimeUtc(old, (now - TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1)).UtcDateTime);

        RecoveredEditEntry listed = Assert.Single(store.List(now));

        Assert.Equal(keptId, listed.Id);
        Assert.True(File.Exists(young), "a temporary file younger than an hour is kept");
        Assert.False(File.Exists(old), "a temporary file older than an hour is purged");
    }

    [Fact]
    public void Purge_JudgesATemporaryFileByCreationTime_NotByAWriteTimeMarkOfferedBackdated()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(), out _));
        string inFlight = Path.Combine(EditsDirectory, Guid.NewGuid().ToString("N") + RecoveredEditStore.TempExtension);
        File.WriteAllText(inFlight, "being published");
        File.SetLastWriteTimeUtc(inFlight, DateTime.UtcNow - TimeSpan.FromDays(3));

        Assert.Equal(0, store.Purge(DateTimeOffset.UtcNow));

        Assert.True(File.Exists(inFlight), "a file created just now is not a stray, whatever its write time");
    }

    [Fact]
    public void FailedWrite_LeavesAPreExistingTemporaryFileOfTheSameNameAlone()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(), out string id));
        string foreign = Path.Combine(EditsDirectory, id + RecoveredEditStore.TempExtension);
        File.WriteAllText(foreign, "not created by this write");

        Assert.False(store.TryWriteOrReplace(id, Request()));

        Assert.Equal("not created by this write", File.ReadAllText(foreign));
    }

    [Fact]
    public void OversizedMetadata_IsRefused_AndNothingIsLeftOnDisk()
    {
        RecoveredEditStore store = NewStore();
        string hugeTitle = new('t', 2 * 1024 * 1024);

        Assert.False(store.TryWrite(Request(paneTitle: hugeTitle), out string id));

        Assert.Equal(string.Empty, id);
        Assert.Empty(Directory.Exists(EditsDirectory) ? Directory.GetFiles(EditsDirectory) : []);
    }

    [Fact]
    public void TextWithALoneSurrogate_IsRefused_AndNothingIsLeftOnDisk()
    {
        RecoveredEditStore store = NewStore();

        Assert.False(store.TryWrite(Request(text: "before \uD800 after"), out _));

        Assert.Empty(Directory.Exists(EditsDirectory) ? Directory.GetFiles(EditsDirectory) : []);
        Assert.Equal(0, store.CountCached);
    }

    [Fact]
    public void Purge_RemovesEntriesPastSevenDays_KeepsYoungerOnes_AndIgnoresForeignFiles()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(), out string expiredId));
        Assert.True(store.TryWrite(Request(), out string keptId));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string expired = Path.Combine(EditsDirectory, expiredId + RecoveredEditStore.EntryExtension);
        string kept = Path.Combine(EditsDirectory, keptId + RecoveredEditStore.EntryExtension);
        string foreign = Path.Combine(EditsDirectory, "notes.txt");
        File.WriteAllText(foreign, "not ours");
        File.SetLastWriteTimeUtc(expired, (now - TimeSpan.FromDays(7) - TimeSpan.FromSeconds(1)).UtcDateTime);
        File.SetLastWriteTimeUtc(kept, (now - TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1)).UtcDateTime);
        File.SetLastWriteTimeUtc(foreign, (now - TimeSpan.FromDays(30)).UtcDateTime);

        int removed = store.Purge(now);

        Assert.Equal(1, removed);
        Assert.False(File.Exists(expired));
        Assert.True(File.Exists(kept));
        Assert.True(File.Exists(foreign), "a file that is not the store's own is never touched");
    }

    [Fact]
    public void Cap_AcceptsExactlyTheLimit_AndRefusesOneByteMore()
    {
        RecoveredEditStore store = NewStore();
        string atLimit = new('a', RecoveredEditStore.MaxEntryTextBytes);
        string overLimit = new('a', RecoveredEditStore.MaxEntryTextBytes + 1);

        Assert.True(store.TryWrite(Request(text: atLimit), out string id));
        Assert.False(store.TryWrite(Request(text: overLimit), out string refused));

        Assert.Equal(string.Empty, refused);
        Assert.Single(Directory.GetFiles(EditsDirectory));
        Assert.Equal(atLimit.Length, store.TryReadText(id)?.Length);
    }

    [Fact]
    public void TamperedBlob_IsSkippedAndCounted_AndReadingItReturnsNullWithoutThrowing()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(), out string goodId));
        Assert.True(store.TryWrite(Request(), out string badMetaId));
        Assert.True(store.TryWrite(Request(), out string badTextId));
        int metaLength = BitConverter.ToInt32(File.ReadAllBytes(EntryFile(badMetaId)), MetaLengthOffset);
        Flip(EntryFile(badMetaId), HeaderLength + metaLength - 8);
        string textTampered = EntryFile(badTextId);
        Flip(textTampered, (int)new FileInfo(textTampered).Length - 8);

        IReadOnlyList<RecoveredEditEntry> listed = store.List(DateTimeOffset.UtcNow);

        Assert.Contains(listed, entry => entry.Id == goodId);
        Assert.DoesNotContain(listed, entry => entry.Id == badMetaId);
        Assert.Contains(listed, entry => entry.Id == badTextId);
        Assert.Equal(1, store.UnreadableCount);
        Assert.Null(store.TryReadText(badTextId));
        Assert.Equal(SecretText, store.TryReadText(goodId));
    }

    [Fact]
    public void TryWriteOrReplace_ReplacesTheCallersOwnEntry_AndLeavesOthersAlone()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(text: "first"), out string ownId));
        Assert.True(store.TryWrite(Request(text: "other"), out string otherId));

        Assert.True(store.TryWriteOrReplace(ownId, Request(text: "second")));

        Assert.Equal(2, store.List(DateTimeOffset.UtcNow).Count);
        Assert.Equal("second", store.TryReadText(ownId));
        Assert.Equal("other", store.TryReadText(otherId));
        Assert.Equal(2, store.CountCached);
        Assert.Empty(Directory.GetFiles(EditsDirectory, "*" + RecoveredEditStore.TempExtension));
    }

    [Fact]
    public void TryWriteOrReplace_WithAnIdentifierThatIsNotOne_WritesNothing()
    {
        RecoveredEditStore store = NewStore();

        Assert.False(store.TryWriteOrReplace("not-an-id", Request()));
        Assert.False(store.TryWriteOrReplace(@"..\..\escape", Request()));

        Assert.False(Directory.Exists(EditsDirectory) && Directory.GetFileSystemEntries(EditsDirectory).Length > 0);
    }

    [Fact]
    public void MarkOffered_SurvivesANewStoreInstance_AndKeepsTheRetentionClock()
    {
        RecoveredEditStore store = NewStore();
        Assert.True(store.TryWrite(Request(), out string id));
        DateTime written = DateTime.UtcNow - TimeSpan.FromDays(3);
        File.SetLastWriteTimeUtc(EntryFile(id), written);

        Assert.True(store.MarkOffered(id));

        RecoveredEditEntry entry = Assert.Single(NewStore().List(DateTimeOffset.UtcNow));
        Assert.True(entry.Offered);
        Assert.Equal(SecretText, NewStore().TryReadText(id));
        Assert.Equal(written, File.GetLastWriteTimeUtc(EntryFile(id)), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void CountCached_TracksWritesDeletesAndPurges()
    {
        RecoveredEditStore store = NewStore();
        Assert.Equal(0, store.CountCached);

        Assert.True(store.TryWrite(Request(), out string first));
        Assert.True(store.TryWrite(Request(), out string second));
        Assert.Equal(2, store.CountCached);

        Assert.True(store.Delete(first));
        Assert.Equal(1, store.CountCached);

        File.SetLastWriteTimeUtc(EntryFile(second), (DateTimeOffset.UtcNow - TimeSpan.FromDays(8)).UtcDateTime);
        Assert.Equal(1, store.Purge(DateTimeOffset.UtcNow));
        Assert.Equal(0, store.CountCached);

        RecoveredEditStore fresh = NewStore();
        Assert.Equal(0, fresh.Purge(DateTimeOffset.UtcNow));
        Assert.Equal(0, fresh.CountCached);
    }

    private RecoveredEditRequest Request(
        string text = SecretText,
        DateTimeOffset? created = null,
        string paneTitle = TitleMarker) => new(
        text,
        created ?? DateTimeOffset.UtcNow,
        _processId,
        RecoveredEditReason.WorkspaceLocked,
        ProfileMarker,
        paneTitle,
        HostMarker,
        PathMarker,
        FileNameMarker,
        RecoveredEditEncodingKind.Utf16LittleEndian,
        Utf16LeBom,
        DecodedWithFallback: true);

    private string EntryFile(string id) => Path.Combine(EditsDirectory, id + RecoveredEditStore.EntryExtension);

    private static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;

    private static (byte[] Meta, byte[] Text) SplitFile(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        Assert.Equal("HMRE", Encoding.ASCII.GetString(file, 0, 4));
        Assert.Equal(1, file[4]);
        int metaLength = BitConverter.ToInt32(file, MetaLengthOffset);
        return (file[HeaderLength..(HeaderLength + metaLength)], file[(HeaderLength + metaLength)..]);
    }

    private static uint ReadDpapiFlags(byte[] blob) => BitConverter.ToUInt32(blob, DpapiFlagsOffset);

    private static void Flip(string path, int offset)
    {
        byte[] file = File.ReadAllBytes(path);
        file[offset] ^= 0xFF;
        File.WriteAllBytes(path, file);
    }
}
