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

using System.Text;
using Heimdall.Core.Models;
using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A staging name (.part, .bak) never goes past 255 bytes, whatever the length of the final name.
/// </summary>
public sealed class StagingFileNameTests
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string Component(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    private static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);

    [Fact]
    public void ANameThatFitsExactlyIsKeptAndOneByteMoreIsShortened()
    {
        string fits = new('a', 255 - 38);
        string tooLong = new('a', 255 - 38 + 1);

        string kept = StagingFileName.Build(fits, ".part");
        string shortened = StagingFileName.Build(tooLong, ".part");

        Assert.Equal(255, Bytes(kept));
        Assert.StartsWith(fits + ".", kept, StringComparison.Ordinal);
        Assert.DoesNotContain('~', kept);
        Assert.Contains('~', shortened);
        Assert.True(Bytes(shortened) <= 255);
    }

    [Fact]
    public void TheLimitIsMeasuredInUtf8BytesNotCharacters()
    {
        string name = new('\u00e9', 120);

        string staged = StagingFileName.Build(name, ".part");

        Assert.True(Bytes(staged) <= 255, $"{Bytes(staged)} bytes");
        Assert.Contains('~', staged);
    }

    [Fact]
    public void ACutNeverSplitsACharacter()
    {
        // 207 ASCII bytes leave room for 1 more byte only: the 4-byte emoji must be dropped whole.
        string name = new string('a', 207) + "\U0001F600" + new string('b', 40);

        string staged = StagingFileName.Build(name, ".part");

        string decoded = StrictUtf8.GetString(StrictUtf8.GetBytes(staged));
        Assert.Equal(staged, decoded);
        Assert.True(Bytes(staged) <= 255);
        Assert.StartsWith(new string('a', 207) + "~", staged, StringComparison.Ordinal);

        // And a cut that lands exactly after a whole emoji keeps it.
        string emojiRun = string.Concat(Enumerable.Repeat("\U0001F600", 60));
        string stagedEmoji = StagingFileName.Build(emojiRun, ".part");
        Assert.Equal(stagedEmoji, StrictUtf8.GetString(StrictUtf8.GetBytes(stagedEmoji)));
        Assert.True(Bytes(stagedEmoji) <= 255);
    }

    [Fact]
    public void TwoLongNamesWithTheSameBeginningKeepDifferentStagingNames()
    {
        string prefix = new('a', 230);

        string first = StagingFileName.Build(prefix + "-one", ".part");
        string second = StagingFileName.Build(prefix + "-two", ".part");

        string firstStem = first[..first.IndexOf('.')];
        string secondStem = second[..second.IndexOf('.')];
        Assert.NotEqual(firstStem, secondStem);
        Assert.Equal(StagingFileName.TryShortenStem(prefix + "-one", ".part"), firstStem);
    }

    [Fact]
    public void OnlyTheLastComponentIsShortenedAndTheDirectoryIsKept()
    {
        string longName = new('n', 300);

        string remote = StagingFileName.BuildRemotePath("/srv/app/" + longName, ".part");
        string local = AtomicLocalFile.CreateTempPath(Path.Combine(Path.GetTempPath(), "dir", longName));

        Assert.StartsWith("/srv/app/", remote, StringComparison.Ordinal);
        Assert.True(Bytes(Component(remote)) <= 255);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "dir"), Path.GetDirectoryName(local));
        Assert.True(Bytes(Path.GetFileName(local)) <= 255);
    }

    [Fact]
    public void EveryBuilderShortensALongName()
    {
        string longName = new('z', 250);

        string[] staged =
        [
            Path.GetFileName(AtomicLocalFile.CreateTempPath(Path.Combine(Path.GetTempPath(), longName))),
            Component(SftpAtomicUpload.CreateRemoteTempPath("/srv/" + longName)),
            Component(FtpBrowser.CreateUploadTempRemotePath("/srv/" + longName)),
            Component(FtpBackupResidue.CreateBackupPath("/srv/" + longName)),
        ];

        foreach (string name in staged)
        {
            Assert.True(Bytes(name) <= 255, name);
            Assert.Contains('~', name);
        }

        Assert.EndsWith(".part", staged[0], StringComparison.Ordinal);
        Assert.EndsWith(".part", staged[1], StringComparison.Ordinal);
        Assert.EndsWith(".part", staged[2], StringComparison.Ordinal);
        Assert.EndsWith(".bak", staged[3], StringComparison.Ordinal);
    }

    [Fact]
    public void AShortenedBackupNameIsRecognisedAndItsPresentOriginalIsFound()
    {
        string original = new('q', 240);
        string residueName = Component(FtpBackupResidue.CreateBackupPath("/srv/" + original));

        IReadOnlyList<FtpBackupResidueFinding> found = FtpBackupResidue.Classify(
            [Entry(original), Entry(residueName)],
            [original, residueName]);
        IReadOnlyList<FtpBackupResidueFinding> orphan = FtpBackupResidue.Classify(
            [Entry(residueName)],
            [residueName]);

        Assert.True(Assert.Single(found).OriginalIsPresent);
        Assert.False(Assert.Single(orphan).OriginalIsPresent);
    }

    [Fact]
    public void AWriteAndCommitOfALongNameLandsUnderTheExactName()
    {
        string directory = Path.Combine(Path.GetTempPath(), "Heimdall", "StagingFileNameTests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);
        try
        {
            string finalPath = Path.Combine(directory, new string('l', 250));

            string temp = AtomicLocalFile.CreateTempPath(finalPath);
            File.WriteAllText(temp, "payload");
            AtomicLocalFile.Commit(temp, finalPath);

            Assert.Equal("payload", File.ReadAllText(finalPath));
            Assert.False(File.Exists(temp));
            Assert.Equal(new string('l', 250), Path.GetFileName(Directory.GetFiles(directory).Single()));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static SftpFileInfo Entry(string name) => new(
        name,
        $"/srv/{name}",
        RemoteEntryKind.File,
        Size: 0,
        LastModified: DateTime.UnixEpoch,
        Permissions: "rw-r--r--",
        Owner: "0",
        Group: "0");
}
