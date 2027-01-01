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
using TwinShell.Core.Constants;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;
using TwinShell.Infrastructure.Services;
using static TwinShell.Infrastructure.Tests.GitSyncServiceCancellationTests;

namespace TwinShell.Infrastructure.Tests;

/// <summary>
/// What a full sync does and says after a pull that conflicted.
/// </summary>
/// <remarks>
/// The conflict branch pushed whatever the push option said, and the full sync then replaced its
/// sentence and dropped the conflicted files, so nobody was told the remote version was taken.
/// </remarks>
public sealed class GitSyncServiceConflictPushTests
{
    private const string ConflictedFile = "README.md";

    [Fact]
    public async Task AFullSyncThatConflicts_WithPushOn_SaysSo_AndExportsOnce()
    {
        using GitRepositoryFixture fixture = GitRepositoryFixture.Create();
        CreateDivergentHistory(fixture);
        int exports = 0;
        ControllableSyncService syncService = Exporting(() => exports++);
        using GitSyncService service = GitSyncTestSupport.Create(GitSyncTestSupport.Settings(fixture), syncService);

        GitOperationResult result = await service.FullSyncAsync();

        result.Success.Should().BeTrue();
        result.Message.Should().StartWith(MessageKeys.GitSyncResultMergeConflicts + GitSyncTestSupport.ArgumentSeparator);
        result.ConflictedFiles.Should().Equal(ConflictedFile);
        exports.Should().Be(1);
    }

    [Fact]
    public async Task AFullSyncThatConflicts_WithPushOff_PushesNothing_AndSaysSo()
    {
        using GitRepositoryFixture fixture = GitRepositoryFixture.Create();
        CreateDivergentHistory(fixture);
        int exports = 0;
        ControllableSyncService syncService = Exporting(() => exports++);
        UserSettings settings = GitSyncTestSupport.Settings(fixture);
        settings.GitAutoPush = false;
        using GitSyncService service = GitSyncTestSupport.Create(settings, syncService);
        string teammateTip = GitSyncTestSupport.Tip(fixture.BarePath, fixture.BranchName);

        GitOperationResult result = await service.FullSyncAsync();

        result.Success.Should().BeTrue();
        result.Message.Should().StartWith(
            MessageKeys.GitSyncResultMergeConflictsNotPushed + GitSyncTestSupport.ArgumentSeparator);
        result.ConflictedFiles.Should().Equal(ConflictedFile);
        exports.Should().Be(0);
        GitSyncTestSupport.Tip(fixture.BarePath, fixture.BranchName).Should().Be(teammateTip);
    }

    private static ControllableSyncService Exporting(System.Action exported)
        => new()
        {
            ExportHandler = (string folder, CancellationToken _) =>
            {
                exported();
                File.WriteAllText(Path.Combine(folder, "library.json"), "the library");
                return Task.FromResult(new SyncExportResult { Success = true, ActionsExported = 1 });
            }
        };

    private static void CreateDivergentHistory(GitRepositoryFixture fixture)
    {
        string otherPath = Path.Combine(fixture.RootPath, "teammate");
        Repository.Clone(fixture.BarePath, otherPath, new CloneOptions { BranchName = fixture.BranchName });
        using (Repository teammate = new(otherPath))
        {
            File.WriteAllText(Path.Combine(otherPath, ConflictedFile), "remote side");
            Commands.Stage(teammate, ConflictedFile);
            teammate.Commit("Teammate edit", Signature(), Signature());
            teammate.Network.Push(teammate.Network.Remotes["origin"], "refs/heads/" + fixture.BranchName, new PushOptions());
        }

        using Repository local = new(fixture.LocalPath);
        File.WriteAllText(Path.Combine(fixture.LocalPath, ConflictedFile), "local side");
        Commands.Stage(local, ConflictedFile);
        local.Commit("Local edit", Signature(), Signature());
    }

    private static Signature Signature()
        => new("TwinShell Tests", "twinshell-tests@example.local", DateTimeOffset.UtcNow);
}
