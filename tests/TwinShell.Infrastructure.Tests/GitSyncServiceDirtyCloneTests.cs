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

using FluentAssertions;
using LibGit2Sharp;
using TwinShell.Core.Interfaces;
using TwinShell.Infrastructure.Services;
using static TwinShell.Infrastructure.Tests.GitSyncServiceCancellationTests;

namespace TwinShell.Infrastructure.Tests;

/// <summary>
/// A pull starts from a clean managed clone.
/// </summary>
/// <remarks>
/// A sync stopped during the export left half-written files in the clone. The next pull that had
/// to write the same files failed, and the export that would have committed them never ran.
/// </remarks>
public sealed class GitSyncServiceDirtyCloneTests
{
    private const string TrackedFile = "README.md";

    private const string EntryFile = "actions/entry.json";

    private const string TombstoneFile = "_deleted.json";

    private const string ForeignFile = "notes.txt";

    [Fact]
    public async Task APull_OverTheLeftoversOfAStoppedExport_Succeeds_AndKeepsForeignFiles()
    {
        using GitRepositoryFixture fixture = GitRepositoryFixture.Create();
        PushTeammateChange(fixture);
        Write(fixture.LocalPath, TrackedFile, "half written");
        Write(fixture.LocalPath, EntryFile, "half written");
        Write(fixture.LocalPath, TombstoneFile, "half written");
        Write(fixture.LocalPath, ForeignFile, "not the export's");
        using GitSyncService service = GitSyncTestSupport.Create(
            GitSyncTestSupport.Settings(fixture), new ControllableSyncService());

        GitOperationResult result = await service.PullAndImportAsync();

        result.Success.Should().BeTrue(result.ErrorDetails);
        Read(fixture, TrackedFile).Should().Be("remote side");
        Read(fixture, EntryFile).Should().Be("remote side");
        Read(fixture, TombstoneFile).Should().Be("remote side");
        Read(fixture, ForeignFile).Should().Be("not the export's");
    }

    // Stopped between the stage and the commit: the leftovers are in the index.
    [Fact]
    public async Task APull_OverAStagedAndNeverCommittedExport_Succeeds()
    {
        using GitRepositoryFixture fixture = GitRepositoryFixture.Create();
        PushTeammateChange(fixture);
        Write(fixture.LocalPath, TrackedFile, "half written");
        Write(fixture.LocalPath, EntryFile, "half written");
        using (Repository local = new(fixture.LocalPath))
        {
            Commands.Stage(local, "*");
        }

        using GitSyncService service = GitSyncTestSupport.Create(
            GitSyncTestSupport.Settings(fixture), new ControllableSyncService());

        GitOperationResult result = await service.PullAndImportAsync();

        result.Success.Should().BeTrue(result.ErrorDetails);
        Read(fixture, TrackedFile).Should().Be("remote side");
        Read(fixture, EntryFile).Should().Be("remote side");
    }

    private static void PushTeammateChange(GitRepositoryFixture fixture)
    {
        string otherPath = Path.Combine(fixture.RootPath, "teammate");
        Repository.Clone(fixture.BarePath, otherPath, new CloneOptions { BranchName = fixture.BranchName });
        using Repository teammate = new(otherPath);
        foreach (string file in new[] { TrackedFile, EntryFile, TombstoneFile })
        {
            Write(otherPath, file, "remote side");
            Commands.Stage(teammate, file);
        }

        Signature signature = new("TwinShell Tests", "twinshell-tests@example.local", DateTimeOffset.UtcNow);
        teammate.Commit("Teammate edit", signature, signature);
        teammate.Network.Push(teammate.Network.Remotes["origin"], "refs/heads/" + fixture.BranchName, new PushOptions());
    }

    private static void Write(string root, string file, string content)
    {
        string path = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Read(GitRepositoryFixture fixture, string file)
        => File.ReadAllText(Path.Combine(fixture.LocalPath, file));
}
