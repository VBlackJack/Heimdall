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

using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

public sealed class AtomicLocalFileTests : IDisposable
{
    private readonly string _testDirectory;

    public AtomicLocalFileTests()
    {
        _testDirectory = Path.Combine(
            Path.GetTempPath(),
            "Heimdall",
            "AtomicLocalFileTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDirectory);
    }

    /// <remarks>
    /// On Windows an antivirus scanner, the search indexer or a preview handler holds a
    /// freshly written file, or the one about to be replaced, for a moment; a single
    /// unretried move turned that moment into a discarded download.
    /// </remarks>
    [Fact]
    public async Task Commit_RetriesWhileTheDestinationIsBrieflyHeld()
    {
        string finalPath = Path.Combine(_testDirectory, "held.txt");
        string tempPath = AtomicLocalFile.CreateTempPath(finalPath);
        File.WriteAllText(finalPath, "original");
        File.WriteAllText(tempPath, "downloaded");

        using (FileStream hold = new(finalPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Task commit = Task.Run(() => AtomicLocalFile.Commit(tempPath, finalPath));
            await Task.Delay(TimeSpan.FromMilliseconds(120));
            hold.Dispose();
            await commit;
        }

        Assert.Equal("downloaded", File.ReadAllText(finalPath));
        Assert.False(File.Exists(tempPath));
    }

    [Fact]
    public void Commit_ReplacesExistingFinalFile_WithTempContent()
    {
        string finalPath = Path.Combine(_testDirectory, "download.txt");
        string tempPath = AtomicLocalFile.CreateTempPath(finalPath);
        File.WriteAllText(finalPath, "original");
        File.WriteAllText(tempPath, "replacement");

        AtomicLocalFile.Commit(tempPath, finalPath);

        Assert.Equal("replacement", File.ReadAllText(finalPath));
        Assert.False(File.Exists(tempPath));
    }

    /// <remarks>
    /// The state Windows leaves when a replacement cannot be renamed after the replaced file has
    /// been removed: no target, and the complete new content still under its temporary name.
    /// </remarks>
    [Fact]
    public void Replace_WhoseTargetIsGone_PublishesTheCompleteCopy()
    {
        string finalPath = Path.Combine(_testDirectory, "download.txt");
        string tempPath = AtomicLocalFile.CreateTempPath(finalPath);
        File.WriteAllText(tempPath, "replacement");

        AtomicLocalFile.Replace(tempPath, finalPath);

        Assert.Equal("replacement", File.ReadAllText(finalPath));
        Assert.Equal([finalPath], Directory.GetFiles(_testDirectory));
    }

    [Fact]
    public void Replace_LeavesNoSetAsideCopyBehind()
    {
        string finalPath = Path.Combine(_testDirectory, "download.txt");
        string tempPath = AtomicLocalFile.CreateTempPath(finalPath);
        File.WriteAllText(finalPath, "original");
        File.WriteAllText(tempPath, "replacement");

        AtomicLocalFile.Replace(tempPath, finalPath);

        Assert.Equal("replacement", File.ReadAllText(finalPath));
        Assert.Equal([finalPath], Directory.GetFiles(_testDirectory));
    }

    /// <remarks>
    /// Windows can fail a replacement after it has moved the existing file to its set-aside name
    /// (ReplaceFile error 1177). The restore then has to happen even for a cancelled copy.
    /// </remarks>
    [Fact]
    public void Replace_CancelledWhileTheTargetIsSetAside_RestoresItBeforeStopping()
    {
        (string finalPath, string tempPath) = Replacement();
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        int restores = 0;

        Assert.ThrowsAny<OperationCanceledException>(() => AtomicLocalFile.Replace(
            tempPath,
            finalPath,
            cancelled.Token,
            SetAsideThenFail,
            (from, to) =>
            {
                if (to == finalPath && restores++ == 0)
                {
                    throw new IOException("held");
                }

                File.Move(from, to);
            },
            File.Delete));

        Assert.Equal("original", File.ReadAllText(finalPath));
        Assert.Equal(
            new[] { finalPath, tempPath }.Order(),
            Directory.GetFiles(_testDirectory).Order());
    }

    [Fact]
    public void Replace_WhosePreviousVersionCannotBeRestored_PublishesTheNewContent_AndNamesTheKeptFile()
    {
        (string finalPath, string tempPath) = Replacement();
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        string? kept = AtomicLocalFile.Replace(
            tempPath,
            finalPath,
            cancelled.Token,
            SetAsideThenFail,
            (from, to) =>
            {
                if (from.EndsWith(".bak", StringComparison.Ordinal))
                {
                    throw new IOException("held");
                }

                File.Move(from, to);
            },
            File.Delete);

        Assert.Equal("replacement", File.ReadAllText(finalPath));
        Assert.NotNull(kept);
        Assert.Equal("original", File.ReadAllText(kept));
    }

    [Fact]
    public void Replace_ThatCanFillTheTargetWithNothing_KeepsBothFiles_AndNamesThem()
    {
        (string finalPath, string tempPath) = Replacement();

        LocalReplaceStrandedException stranded = Assert.Throws<LocalReplaceStrandedException>(
            () => AtomicLocalFile.Replace(
                tempPath,
                finalPath,
                CancellationToken.None,
                SetAsideThenFail,
                (_, _) => throw new IOException("held"),
                File.Delete));

        Assert.Equal(finalPath, stranded.FinalPath);
        Assert.Equal(tempPath, stranded.StagedPath);
        Assert.NotNull(stranded.PreviousPath);
        Assert.Equal("original", File.ReadAllText(stranded.PreviousPath));
        Assert.Equal("replacement", File.ReadAllText(tempPath));
        Assert.Contains(stranded.PreviousPath, stranded.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Replace_WhoseSetAsideCopyIsBrieflyHeld_RemovesItOnALaterAttempt()
    {
        (string finalPath, string tempPath) = Replacement();
        int deletes = 0;

        string? kept = AtomicLocalFile.Replace(
            tempPath,
            finalPath,
            CancellationToken.None,
            File.Replace,
            File.Move,
            path =>
            {
                if (deletes++ == 0)
                {
                    throw new UnauthorizedAccessException("held");
                }

                File.Delete(path);
            });

        Assert.Null(kept);
        Assert.Equal([finalPath], Directory.GetFiles(_testDirectory));
    }

    [Fact]
    public void Replace_WhoseSetAsideCopyCannotBeRemoved_ReturnsItsName()
    {
        (string finalPath, string tempPath) = Replacement();

        string? kept = AtomicLocalFile.Replace(
            tempPath,
            finalPath,
            CancellationToken.None,
            File.Replace,
            File.Move,
            _ => throw new UnauthorizedAccessException("mapped"));

        Assert.Equal("replacement", File.ReadAllText(finalPath));
        Assert.NotNull(kept);
        Assert.Equal("original", File.ReadAllText(kept));
    }

    private (string FinalPath, string TempPath) Replacement()
    {
        string finalPath = Path.Combine(_testDirectory, "download.txt");
        string tempPath = AtomicLocalFile.CreateTempPath(finalPath);
        File.WriteAllText(finalPath, "original");
        File.WriteAllText(tempPath, "replacement");
        return (finalPath, tempPath);
    }

    private static void SetAsideThenFail(string source, string destination, string backup)
    {
        File.Move(destination, backup);
        throw new IOException("the replacement could not be renamed");
    }

    // Only Windows refuses to replace a file that is held open.
    [WindowsFact]
    public void Replace_DoesNotWaitToRetryOnceCancelled()
    {
        string finalPath = Path.Combine(_testDirectory, "held.txt");
        string tempPath = AtomicLocalFile.CreateTempPath(finalPath);
        File.WriteAllText(finalPath, "original");
        File.WriteAllText(tempPath, "replacement");
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        using (FileStream hold = new(finalPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<OperationCanceledException>(
                () => AtomicLocalFile.Replace(tempPath, finalPath, cancelled.Token));
        }

        Assert.Equal("original", File.ReadAllText(finalPath));
    }

    [Fact]
    public void Rollback_PreservesExistingFinalFileAndRemovesTempFile()
    {
        string finalPath = Path.Combine(_testDirectory, "download.txt");
        string tempPath = AtomicLocalFile.CreateTempPath(finalPath);
        File.WriteAllText(finalPath, "original");
        File.WriteAllText(tempPath, "partial");

        AtomicLocalFile.Rollback(tempPath);

        Assert.Equal("original", File.ReadAllText(finalPath));
        Assert.False(File.Exists(tempPath));
    }

    [Fact]
    public void CreateTempPath_ReturnsPathInSameDirectoryAsFinalPath()
    {
        string finalPath = Path.Combine(_testDirectory, "download.txt");

        string tempPath = AtomicLocalFile.CreateTempPath(finalPath);

        Assert.Equal(
            Path.GetFullPath(_testDirectory),
            Path.GetFullPath(Path.GetDirectoryName(tempPath) ?? string.Empty));
    }

    [Fact]
    public void Rollback_MissingTempPath_DoesNotThrow()
    {
        string tempPath = Path.Combine(_testDirectory, "missing.part");

        Exception? exception = Record.Exception(() => AtomicLocalFile.Rollback(tempPath));

        Assert.Null(exception);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
        catch
        {
            // Test cleanup should not mask assertions.
        }
    }
}
