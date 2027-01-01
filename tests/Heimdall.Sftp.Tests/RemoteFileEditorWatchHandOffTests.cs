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

using Heimdall.Core.Utilities;
using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// The hand-off of a released copy whose editor may still save it: it goes to the keeper once, with
/// the state of the copy at release, and only when an editor may be left.
/// </summary>
public sealed class RemoteFileEditorWatchHandOffTests
{
    private const string RemotePath = "/srv/app/watched.txt";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACleanCloseWhoseEditorMayStillRun_HandsTheCopyOverOnce_WithItsStampAtRelease(bool isSudo)
    {
        using RemoteFileEditorKeeperTests.Rig rig = new();
        EditSession session = rig.AddSession(RemotePath, unsent: false, isSudo: isSudo);
        session.EditorMayOutliveProcess = true;
        FileInfo atRelease = new(session.LocalPath);

        rig.Editor.CloseEdit(RemotePath);

        ReleasedExternalCopy copy = Assert.Single(rig.Keeper.Watched);
        Assert.Equal(session.LocalPath, copy.LocalPath);
        Assert.Equal(RemotePath, copy.RemotePath);
        Assert.Equal(isSudo, copy.IsSudo);
        Assert.Equal(atRelease.Length, copy.BaselineLength);
        Assert.Equal(atRelease.LastWriteTimeUtc, copy.BaselineWriteUtc);
        Assert.Empty(rig.Keeper.Calls);
    }

    [Fact]
    public void AnUnsentCloseWhoseEditorMayStillRun_HandsTheCopyOverOnce_WithTheStampOfTheUnsentSave()
    {
        using RemoteFileEditorKeeperTests.Rig rig = new();
        EditSession session = rig.AddSession(RemotePath, unsent: true);
        session.EditorMayOutliveProcess = true;
        FileInfo atRelease = new(session.LocalPath);

        rig.Editor.CloseEdit(RemotePath);

        _ = Assert.Single(rig.Keeper.Calls);
        ReleasedExternalCopy copy = Assert.Single(rig.Keeper.Watched);
        Assert.Equal(session.LocalPath, copy.LocalPath);
        Assert.Equal(atRelease.Length, copy.BaselineLength);
        Assert.Equal(atRelease.LastWriteTimeUtc, copy.BaselineWriteUtc);
    }

    [Fact]
    public void AnUnsentCloseWhoseKeepFailed_StillHandsTheCopyOver_ButATooLargeOneDoesNot()
    {
        using RemoteFileEditorKeeperTests.Rig failed = new();
        failed.Keeper.Behavior = _ => new ExternalKeptCopyResult(ExternalKeptCopyStatus.Failed, null);
        failed.AddSession(RemotePath, unsent: true).EditorMayOutliveProcess = true;
        using RemoteFileEditorKeeperTests.Rig tooLarge = new();
        tooLarge.Keeper.Behavior = _ => new ExternalKeptCopyResult(ExternalKeptCopyStatus.TooLarge, null);
        tooLarge.AddSession(RemotePath, unsent: true).EditorMayOutliveProcess = true;

        failed.Editor.CloseEdit(RemotePath);
        tooLarge.Editor.CloseEdit(RemotePath);

        _ = Assert.Single(failed.Keeper.Watched);
        Assert.Empty(tooLarge.Keeper.Watched);
    }

    [Fact]
    public void ACloseWithNoEditorLeft_HandsNothingOver_CleanOrUnsent()
    {
        using RemoteFileEditorKeeperTests.Rig clean = new();
        clean.AddSession(RemotePath, unsent: false);
        using RemoteFileEditorKeeperTests.Rig unsent = new();
        unsent.AddSession(RemotePath, unsent: true);

        clean.Editor.CloseEdit(RemotePath);
        unsent.Editor.CloseEdit(RemotePath);

        Assert.Empty(clean.Keeper.Watched);
        Assert.Empty(unsent.Keeper.Watched);
    }

    [WindowsFact]
    public async Task AReopenSwapOfAHandOffEditor_HandsTheOldCopyOver()
    {
        string launcherDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-watch-launcher-{Guid.NewGuid():N}");
        Directory.CreateDirectory(launcherDirectory);
        string launcher = Path.Combine(launcherDirectory, "code.cmd");
        await File.WriteAllTextAsync(launcher, "@exit /b 0\r\n");
        using RemoteFileEditorKeeperTests.Rig rig = new(editorPath: launcher);
        string? oldCopy = null;
        string? newCopy = null;
        try
        {
            await rig.Editor.EditFileAsync(RemotePath);
            oldCopy = rig.Editor.ActiveSessionsForTesting[RemotePath].LocalPath;

            await rig.Editor.EditFileAsync(RemotePath);

            newCopy = rig.Editor.ActiveSessionsForTesting[RemotePath].LocalPath;
            ReleasedExternalCopy copy = Assert.Single(rig.Keeper.Watched);
            Assert.Equal(oldCopy, copy.LocalPath);
            Assert.NotEqual(newCopy, copy.LocalPath);
        }
        finally
        {
            rig.Editor.CloseEdit(RemotePath);
            DeleteDirectoryOf(oldCopy);
            DeleteDirectoryOf(newCopy);
            await DeleteLauncherDirectoryAsync(launcherDirectory);
        }
    }

    [Fact]
    public void AWatchThatThrows_DoesNotFailTheClose_NorTheMarker()
    {
        using RemoteFileEditorKeeperTests.Rig rig = new();
        rig.Editor.KeptCopyKeeper = new ThrowingWatchKeeper();
        EditSession session = rig.AddSession(RemotePath, unsent: false);
        session.EditorMayOutliveProcess = true;
        string directory = Path.GetDirectoryName(session.LocalPath)!;

        rig.Editor.CloseEdit(RemotePath);

        Assert.True(File.Exists(session.LocalPath));
        Assert.True(EditorTempPaths.IsMarkedKept(directory));
    }

    /// <summary>
    /// Removes the directory of the launcher script. The launcher process may still be running the
    /// script on a slow machine, which keeps the file open, so the removal is retried until it ends.
    /// </summary>
    private static async Task DeleteLauncherDirectoryAsync(string directory)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    throw;
                }

                await Task.Delay(50);
            }
        }
    }

    private static void DeleteDirectoryOf(string? path)
    {
        try
        {
            string? directory = path is null ? null : Path.GetDirectoryName(path);
            if (directory is not null && Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary directory left behind is harmless.
        }
    }

    private sealed class ThrowingWatchKeeper : IExternalKeptCopyKeeper
    {
        public string? ComputeIdentity(string remotePath) => null;

        public ExternalKeptCopyResult Keep(ExternalKeptCopyRequest request)
            => new(ExternalKeptCopyStatus.Failed, null);

        public void WatchReleased(ReleasedExternalCopy copy)
            => throw new InvalidOperationException("the watch could not start");
    }
}
