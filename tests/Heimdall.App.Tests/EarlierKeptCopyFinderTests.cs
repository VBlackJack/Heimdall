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
using Heimdall.Core.Localization;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Tests;

/// <summary>
/// The lookup of an earlier kept copy of a file that is opened again, against a real store in a
/// temporary data root and real marked folders in a temporary edit root.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class EarlierKeptCopyFinderTests : IDisposable
{
    private const string Profile = "profile-earlier";
    private const string Host = "host-earlier.example.test";
    private const string RemotePath = "/srv/app/Earlier.conf";

    private static readonly string IdentityX = new('a', 64);
    private static readonly string IdentityY = new('b', 64);

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-earlier-copy-" + Guid.NewGuid().ToString("N"));

    private readonly RecoveredEditStore _store;
    private readonly string _editRoot;

    public EarlierKeptCopyFinderTests()
    {
        Directory.CreateDirectory(_root);
        _store = new RecoveredEditStore(_root);
        _editRoot = Path.Combine(_root, "edit");
        Directory.CreateDirectory(_editRoot);
    }

    public static TheoryData<RecoveredEditReason, bool> EveryReasonAndProcess()
    {
        TheoryData<RecoveredEditReason, bool> data = [];
        foreach (RecoveredEditReason reason in Enum.GetValues<RecoveredEditReason>())
        {
            data.Add(reason, true);
            data.Add(reason, false);
        }

        return data;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a temporary folder.
        }
    }

    [Theory]
    [MemberData(nameof(EveryReasonAndProcess))]
    public void AnEntryOfTheSameFile_IsFoundWhateverItsReasonAndProcess(RecoveredEditReason reason, bool ownProcess)
    {
        Guid own = Guid.NewGuid();
        Write(reason, ownProcess ? own : Guid.NewGuid(), Profile, Host, RemotePath);

        Assert.Equal(EarlierKeptCopy.InRecoveredEdits, Find(identity: null));
    }

    [Theory]
    [InlineData("other-profile", Host, RemotePath)]
    [InlineData(Profile, "other-host.example.test", RemotePath)]
    [InlineData(Profile, Host, "/srv/app/other.conf")]
    [InlineData(Profile, Host, "/srv/app/earlier.conf")]
    public void AnEntryOfAnotherProfileHostOrPath_IsNotFound(string profile, string host, string path)
    {
        Write(RecoveredEditReason.ExternalSaveNotSent, Guid.NewGuid(), profile, host, path);

        Assert.Equal(EarlierKeptCopy.None, Find(identity: null));
    }

    [Fact]
    public void AFolderMarkedWithTheSameIdentity_IsKeptOnThisComputer()
    {
        Mark(IdentityX);

        Assert.Equal(EarlierKeptCopy.KeptOnComputer, Find(IdentityX));
    }

    [Fact]
    public void ALegacyEmptyMarker_AnotherIdentityOrNoIdentity_IsNotFound()
    {
        Mark(null);
        Assert.Equal(EarlierKeptCopy.None, Find(IdentityX));
        Assert.Equal(EarlierKeptCopy.None, Find(identity: null));

        Mark(IdentityY);
        Assert.Equal(EarlierKeptCopy.None, Find(IdentityX));
        Assert.Equal(EarlierKeptCopy.None, Find(identity: null));
    }

    [Fact]
    public void AnEntryAndAFolderTogether_AreReportedAsTheEntry()
    {
        Write(RecoveredEditReason.ExternalSaveNotSent, Guid.NewGuid(), Profile, Host, RemotePath);
        Mark(IdentityX);

        Assert.Equal(EarlierKeptCopy.InRecoveredEdits, Find(IdentityX));
    }

    [Fact]
    public void TheNumberOfFoldersRead_IsBounded()
    {
        Mark(IdentityX);

        Assert.Equal(EarlierKeptCopy.None, Find(IdentityX, maxDirectories: 0));
        Assert.Equal(EarlierKeptCopy.KeptOnComputer, Find(IdentityX, maxDirectories: 4));
    }

    [Fact]
    public void ACancelledLookup_ReturnsNoneWithoutThrowing()
    {
        Mark(IdentityX);
        using CancellationTokenSource cancel = new();
        cancel.Cancel();

        Assert.Equal(EarlierKeptCopy.None, Find(IdentityX, ct: cancel.Token));
    }

    [Fact]
    public void AMissingRoot_ANoStore_AndAMarkerThatIsAFolder_AreNotFoundAndNeverThrow()
    {
        string missing = Path.Combine(_root, "no-such-root");
        Assert.Equal(
            EarlierKeptCopy.None,
            EarlierKeptCopyFinder.Find(_store, missing, IdentityX, Profile, Host, RemotePath, DateTimeOffset.UtcNow, 8, CancellationToken.None));

        Assert.Equal(
            EarlierKeptCopy.None,
            EarlierKeptCopyFinder.Find(null, _editRoot, IdentityX, Profile, Host, RemotePath, DateTimeOffset.UtcNow, 8, CancellationToken.None));

        string candidate = Path.Combine(_editRoot, Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(Path.Combine(candidate, EditorTempPaths.KeptMarkerFileName));
        Assert.Equal(EarlierKeptCopy.None, Find(IdentityX));
    }

    [Fact]
    public void TheNoticeIsClaimedOncePerProfileHostAndPath()
    {
        InlineEditRecovery recovery = new(
            _store,
            new NoDispatcher(),
            new LocalizationManager(),
            () => false,
            () => false);

        Assert.True(recovery.TryClaimEarlierCopyNotice(Profile, Host, RemotePath));
        Assert.False(recovery.TryClaimEarlierCopyNotice(Profile, Host, RemotePath));
        Assert.True(recovery.TryClaimEarlierCopyNotice(Profile, Host, "/srv/app/other.conf"));
        Assert.True(recovery.TryClaimEarlierCopyNotice("other-profile", Host, RemotePath));
        Assert.True(recovery.TryClaimEarlierCopyNotice(Profile, "other-host.example.test", RemotePath));
    }

    private EarlierKeptCopy Find(string? identity, int maxDirectories = 64, CancellationToken ct = default)
        => EarlierKeptCopyFinder.Find(_store, _editRoot, identity, Profile, Host, RemotePath, DateTimeOffset.UtcNow, maxDirectories, ct);

    private void Write(RecoveredEditReason reason, Guid process, string profile, string host, string path)
    {
        bool written = _store.TryWrite(
            new RecoveredEditRequest(
                "text",
                DateTimeOffset.UtcNow,
                process,
                reason,
                profile,
                "pane",
                host,
                path,
                Path.GetFileName(path),
                RecoveredEditEncodingKind.Utf8,
                ReadOnlyMemory<byte>.Empty,
                DecodedWithFallback: false),
            out _);
        Assert.True(written);
    }

    private void Mark(string? identity)
    {
        string directory = Path.Combine(_editRoot, Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        Assert.True(EditorTempPaths.TryMarkKept(directory, identity));
    }

    private sealed class NoDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => throw new NotSupportedException();

        public T Invoke<T>(Func<T> func) => throw new NotSupportedException();

        public Task InvokeAsync(Action action) => Task.CompletedTask;

        public Task InvokeAsync(Func<Task> action) => throw new NotSupportedException();

        public bool CheckAccess() => false;
    }
}
