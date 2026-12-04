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
using Heimdall.App.Services;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// The keeper that stores the staged copy of an external-editor file in the recovered-edits
/// store, over a real temporary data root, the real DPAPI and the real file system.
/// </summary>
[SupportedOSPlatform("windows")]
[Collection("ExternalToolLaunchFileLogger")]
public sealed class ExternalKeptCopyKeeperTests : IDisposable
{
    private const string ProfileId = "profile-keeper";
    private const string HostName = "host-keeper.example.test";
    private const string PaneTitle = "pane keeper";
    private const string RemotePath = "/srv/app/keeper-copy.conf";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-external-keeper-" + Guid.NewGuid().ToString("N"));

    private readonly Guid _processId = Guid.NewGuid();
    private readonly string _logDirectory;
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public ExternalKeptCopyKeeperTests()
    {
        Directory.CreateDirectory(_root);
        _logDirectory = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a temporary folder.
        }
    }

    [Fact]
    public void ACopyHeldOpenByItsEditor_IsStillRead()
    {
        RecoveredEditStore store = new(_root);
        ExternalKeptCopyKeeper keeper = NewKeeper(store);
        string path = WriteStaged("saved text");

        // The editor keeps its handle: a writer sharing read and write, as an editor does.
        using FileStream held = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        ExternalKeptCopyResult result = keeper.Keep(Request(path));

        Assert.Equal(ExternalKeptCopyStatus.Stored, result.Status);
        Assert.Equal("saved text", store.TryReadText(result.EntryId!));
    }

    [Fact]
    public void ACopyHeldByAReaderThatSharesDelete_IsStillRead()
    {
        RecoveredEditStore store = new(_root);
        ExternalKeptCopyKeeper keeper = NewKeeper(store);
        string path = WriteStaged("saved text");

        using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        ExternalKeptCopyResult result = keeper.Keep(Request(path));

        Assert.Equal(ExternalKeptCopyStatus.Stored, result.Status);
    }

    [Fact]
    public void TheLimit_IsInclusive_AndRefusesBeforeReadingAnythingLarger()
    {
        RecoveredEditStore store = new(_root);
        ExternalKeptCopyKeeper keeper = NewKeeper(store, maxBytes: 10);

        ExternalKeptCopyResult over = keeper.Keep(Request(WriteStagedBytes(new byte[11])));
        Assert.Equal(ExternalKeptCopyStatus.TooLarge, over.Status);
        Assert.Empty(store.List(DateTimeOffset.UtcNow));

        ExternalKeptCopyResult exact = keeper.Keep(Request(WriteStagedBytes(new byte[10])));
        Assert.Equal(ExternalKeptCopyStatus.Stored, exact.Status);
        _ = Assert.Single(store.List(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ALatin1CopyThatIsLongerInUtf8_IsMeasuredInUtf8()
    {
        RecoveredEditStore store = new(_root);
        ExternalKeptCopyKeeper keeper = NewKeeper(store, maxBytes: 8);

        // Six bytes on disk, twelve once the store holds them as UTF-8.
        ExternalKeptCopyResult result = keeper.Keep(Request(WriteStagedBytes([0xE9, 0xE9, 0xE9, 0xE9, 0xE9, 0xE9])));

        Assert.Equal(ExternalKeptCopyStatus.TooLarge, result.Status);
        Assert.Empty(store.List(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void TheIdentity_IsTheOneTheViewComputesFromItsProfileHostAndThePath()
    {
        KeptCopyIdentity identity = new(_root);
        ExternalKeptCopyKeeper keeper = new(
            new RecoveredEditStore(_root),
            identity,
            _processId,
            () => new ExternalKeeperContext(ProfileId, HostName, PaneTitle));

        string? computed = keeper.ComputeIdentity(RemotePath);

        Assert.NotNull(computed);
        Assert.Equal(identity.Compute(ProfileId, HostName, RemotePath), computed);
        Assert.NotEqual(identity.Compute(HostName, ProfileId, RemotePath), computed);
    }

    [Fact]
    public void WithNoIdentityService_ThereIsNoIdentity()
    {
        ExternalKeptCopyKeeper keeper = new(
            new RecoveredEditStore(_root),
            identity: null,
            _processId,
            () => new ExternalKeeperContext(ProfileId, HostName, PaneTitle));

        Assert.Null(keeper.ComputeIdentity(RemotePath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEntry_CarriesTheProcessTheReasonAndTheFileNameOnly(bool isSudo)
    {
        RecoveredEditStore store = new(_root);
        ExternalKeptCopyKeeper keeper = NewKeeper(store);
        string path = WriteStaged("one");

        ExternalKeptCopyResult first = keeper.Keep(Request(path, isSudo: isSudo));
        ExternalKeptCopyResult second = keeper.Keep(Request(path, isSudo: isSudo));

        Assert.Equal(ExternalKeptCopyStatus.Stored, first.Status);
        Assert.Equal(ExternalKeptCopyStatus.Stored, second.Status);
        IReadOnlyList<RecoveredEditEntry> entries = store.List(DateTimeOffset.UtcNow);
        Assert.Equal(2, entries.Count);
        foreach (RecoveredEditEntry entry in entries)
        {
            Assert.Equal(_processId, entry.ProcessId);
            Assert.Equal(RecoveredEditReason.ExternalSaveNotSent, entry.Reason);
            Assert.Equal("keeper-copy.conf", entry.FileName);
            Assert.Equal(RemotePath, entry.RemotePath);
            Assert.Equal(ProfileId, entry.ProfileId);
            Assert.Equal(HostName, entry.Host);
            Assert.Equal(PaneTitle, entry.PaneTitle);
        }
    }

    [Fact]
    public void AValidReplacementId_ReplacesTheEntryAndResetsItsOfferedFlag_AnInvalidOneMakesANewEntry()
    {
        RecoveredEditStore store = new(_root);
        ExternalKeptCopyKeeper keeper = NewKeeper(store);
        string path = WriteStaged("first");
        ExternalKeptCopyResult first = keeper.Keep(Request(path));
        string id = first.EntryId!;
        Assert.True(store.MarkOffered(id));
        File.WriteAllText(path, "second");

        ExternalKeptCopyResult replaced = keeper.Keep(Request(path, replaceEntryId: id));

        Assert.Equal(id, replaced.EntryId);
        RecoveredEditEntry only = Assert.Single(store.List(DateTimeOffset.UtcNow));
        Assert.False(only.Offered);
        Assert.Equal("second", store.TryReadText(id));

        ExternalKeptCopyResult invalid = keeper.Keep(Request(path, replaceEntryId: "not-an-entry-id"));

        Assert.Equal(ExternalKeptCopyStatus.Stored, invalid.Status);
        Assert.NotEqual(id, invalid.EntryId);
        Assert.Equal(2, store.List(DateTimeOffset.UtcNow).Count);
    }

    [Fact]
    public void AFailedKeep_LogsNeitherAPathNorAMessage()
    {
        RecoveredEditStore store = new(_root);
        ExternalKeptCopyKeeper keeper = NewKeeper(store);
        string missing = Path.Combine(_root, "local-marker-dir", "local-marker-file.txt");

        ExternalKeptCopyResult result = keeper.Keep(Request(missing, remotePath: "/srv/remote-marker/remote-marker.conf"));

        Assert.Equal(ExternalKeptCopyStatus.Failed, result.Status);
        string log = ReadLog();
        Assert.Contains("DirectoryNotFoundException", log, StringComparison.Ordinal);
        Assert.DoesNotContain("local-marker", log, StringComparison.Ordinal);
        Assert.DoesNotContain("remote-marker", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Could not find", log, StringComparison.Ordinal);
        Assert.Empty(store.List(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void TakeLastStored_IsTrueOnTheThreadThatKept_OnceOnly_AndFalseOnAnotherThread()
    {
        ExternalKeptCopyKeeper keeper = NewKeeper(new RecoveredEditStore(_root));
        _ = keeper.Keep(Request(WriteStaged("text")));

        bool otherThread = true;
        Thread reader = new(() => otherThread = keeper.TakeLastStored());
        reader.Start();
        reader.Join();

        Assert.False(otherThread, "another thread never inherits a keep it did not make");
        Assert.True(keeper.TakeLastStored());
        Assert.False(keeper.TakeLastStored(), "the answer is reset by the read");
    }

    private ExternalKeptCopyKeeper NewKeeper(RecoveredEditStore store, long maxBytes = RecoveredEditStore.MaxEntryTextBytes)
        => new(
            store,
            new KeptCopyIdentity(_root),
            _processId,
            () => new ExternalKeeperContext(ProfileId, HostName, PaneTitle),
            maxBytes);

    private static ExternalKeptCopyRequest Request(
        string localPath,
        bool isSudo = false,
        string? replaceEntryId = null,
        string remotePath = RemotePath)
        => new(localPath, remotePath, isSudo, replaceEntryId, EditorMayStillRun: false, ExternalKeepTrigger.Released);

    private string WriteStaged(string text)
    {
        string path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, text);
        return path;
    }

    private string WriteStagedBytes(byte[] bytes)
    {
        string path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string logFile = Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log"));
        using FileStream stream = new(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
