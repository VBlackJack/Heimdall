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

namespace Heimdall.Sftp.Tests;

/// <summary>Removing a copied tree deletes the copied entries only, without following or recursing.</summary>
public sealed class SftpBrowserCopiedTreeDeleteTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ARefusedFile_KeepsItsFolder_AndTheOtherCopiesAreStillRemoved()
    {
        using ScriptedSftpTree server = Tree();
        server.Refused.Add("/src/proj/a.txt");

        RemoteCopiedTreeNotRemovedException failure = await Assert.ThrowsAsync<RemoteCopiedTreeNotRemovedException>(
            () => server.Browser.DeleteCopiedTreeAsync(
                    ["/src/proj/a.txt", "/src/proj/sub/b.txt"],
                    ["/src/proj", "/src/proj/sub"])
                .WaitAsync(Backstop));

        // The file, and the folder that still holds it.
        Assert.Equal(2, failure.RefusedCount);
        Assert.True(server.Exists("/src/proj/a.txt"));
        Assert.False(server.Exists("/src/proj/sub"));
        Assert.Empty(server.Commands);
    }

    [Fact]
    public async Task AFolderThatBecameALink_IsNeitherFollowedNorRemoved()
    {
        using ScriptedSftpTree server = Tree();
        server.AddLink("/src/proj/sub");

        await Assert.ThrowsAsync<RemoteCopiedTreeNotRemovedException>(
            () => server.Browser.DeleteCopiedTreeAsync([], ["/src/proj/sub"]).WaitAsync(Backstop));

        Assert.True(server.Exists("/src/proj/sub"));
        Assert.Empty(server.Commands);
    }

    [Fact]
    public async Task AFileAlreadyGone_CountsAsRemoved()
    {
        using ScriptedSftpTree server = Tree();

        await server.Browser.DeleteCopiedTreeAsync(["/src/proj/gone.txt", "/src/proj/a.txt"], [])
            .WaitAsync(Backstop);

        Assert.False(server.Exists("/src/proj/a.txt"));
    }

    [Fact]
    public async Task ATimeWithinTheListedSecond_IsUnchanged()
    {
        using ScriptedSftpTree server = Tree();

        await server.Browser.DeleteUnchangedCopiedTreeAsync(
                [new CopiedSourceFile("/src/proj/a.txt", 3, DateTime.UnixEpoch.AddMilliseconds(500))],
                [])
            .WaitAsync(Backstop);

        Assert.False(server.Exists("/src/proj/a.txt"));
    }

    [Fact]
    public async Task AProtectedRoot_StopsEverythingBeforeTheFirstRemoval()
    {
        using ScriptedSftpTree server = Tree();

        await Assert.ThrowsAnyAsync<Exception>(
            () => server.Browser.DeleteCopiedTreeAsync(["/src/proj/a.txt"], ["/"]).WaitAsync(Backstop));

        Assert.True(server.Exists("/src/proj/a.txt"));
    }

    // The folder is listed once, when its first file is removed: what happens to the second file
    // after that must still be seen.
    [Theory]
    [InlineData(12, 0)]
    [InlineData(3, 60)]
    public async Task AFileChangedWhileTheRemovalRuns_StaysWithItsFolder(long size, int secondsLater)
    {
        using ScriptedSftpTree server = Pair();
        server.Removed = path =>
        {
            if (path == "/src/proj/a.log")
            {
                server.AddFile("/src/proj/b.log", size, DateTime.UnixEpoch.AddSeconds(secondsLater));
            }
        };

        await Assert.ThrowsAsync<RemoteCopiedTreeNotRemovedException>(
            () => RemovePairAsync(server));

        Assert.False(server.Exists("/src/proj/a.log"));
        Assert.True(server.Exists("/src/proj/b.log"));
        Assert.True(server.Exists("/src/proj"));
    }

    [Fact]
    public async Task AFileReplacedByALinkWhileTheRemovalRuns_Stays()
    {
        using ScriptedSftpTree server = Pair();
        server.AddFile("/src/other.log", 3);
        server.Removed = path =>
        {
            if (path == "/src/proj/a.log")
            {
                server.AddLink("/src/proj/b.log");
                server.LinkTargets["/src/proj/b.log"] = "/src/other.log";
            }
        };

        await Assert.ThrowsAsync<RemoteCopiedTreeNotRemovedException>(
            () => RemovePairAsync(server));

        Assert.True(server.Exists("/src/proj/b.log"));
        Assert.True(server.Exists("/src/other.log"));
    }

    private static Task RemovePairAsync(ScriptedSftpTree server)
        => server.Browser.DeleteUnchangedCopiedTreeAsync(
                [
                    new CopiedSourceFile("/src/proj/a.log", 3, DateTime.UnixEpoch),
                    new CopiedSourceFile("/src/proj/b.log", 3, DateTime.UnixEpoch),
                ],
                ["/src/proj"])
            .WaitAsync(Backstop);

    private static ScriptedSftpTree Pair()
    {
        ScriptedSftpTree server = new();
        server.AddDirectory("/src");
        server.AddDirectory("/src/proj");
        server.AddFile("/src/proj/a.log", 3);
        server.AddFile("/src/proj/b.log", 3);
        return server;
    }

    private static ScriptedSftpTree Tree()
    {
        ScriptedSftpTree server = new();
        server.AddDirectory("/src");
        server.AddDirectory("/src/proj");
        server.AddFile("/src/proj/a.txt", 3);
        server.AddDirectory("/src/proj/sub");
        server.AddFile("/src/proj/sub/b.txt", 3);
        return server;
    }
}
