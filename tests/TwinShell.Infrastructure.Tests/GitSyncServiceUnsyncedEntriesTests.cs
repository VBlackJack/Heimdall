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
using TwinShell.Core.Constants;
using TwinShell.Core.Interfaces;
using TwinShell.Infrastructure.Services;
using Fixture = TwinShell.Infrastructure.Tests.GitSyncServiceCancellationTests.GitRepositoryFixture;

namespace TwinShell.Infrastructure.Tests;

/// <summary>An entry a sync could not take in or send out is said in the result, by count and name.</summary>
public sealed class GitSyncServiceUnsyncedEntriesTests
{
    private const string RefusedFile = "refused.json";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASync_WithARefusedFile_WarnsAboutIt(bool autoPush)
    {
        using Fixture fixture = Fixture.Create();
        await using TwinShellSyncFixture library = await TwinShellSyncFixture.CreateAsync();
        string actions = Path.Combine(fixture.LocalPath, "actions");
        Directory.CreateDirectory(actions);
        File.WriteAllText(Path.Combine(actions, RefusedFile), "{ \"id\": \"not-an-action\" }");
        TwinShell.Core.Models.UserSettings settings = GitSyncTestSupport.Settings(fixture);
        settings.GitAutoPush = autoPush;
        using GitSyncService service = GitSyncTestSupport.Create(settings, library.SyncService);

        GitOperationResult result = await service.FullSyncAsync();

        result.Success.Should().BeTrue(result.ErrorDetails);
        result.Warnings.Should().Equal(
            MessageKeys.GitSyncResultEntriesNotSynced + "|1|" + RefusedFile);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASync_WhosePushFails_StillNamesWhatDidNotGoEitherWay(bool refusedByServer)
    {
        using Fixture fixture = Fixture.Create();
        using RefusingGitServer server = new(
            fixture.BranchName,
            GitSyncTestSupport.Tip(fixture.BarePath, fixture.BranchName));
        using (LibGit2Sharp.Repository repository = new(fixture.LocalPath))
        {
            // Fetched from the bare repository, pushed somewhere that does not take it.
            repository.Config.Set(
                "remote.origin.pushurl",
                refusedByServer ? server.Url : Path.Combine(fixture.RootPath, "unreachable.git"));
        }

        GitSyncServiceCancellationTests.ControllableSyncService syncService = GitSyncTestSupport.ExportingSyncService();
        syncService.ImportHandler = (string _, CancellationToken _) => Task.FromResult(
            new SyncImportResult { Success = true, UnsyncedEntries = { RefusedFile } });
        Func<string, CancellationToken, Task<SyncExportResult>> export = syncService.ExportHandler!;
        syncService.ExportHandler = async (string folder, CancellationToken token) =>
        {
            SyncExportResult exported = await export(folder, token);
            exported.UnsyncedEntries.Add("kept-back.json");
            return exported;
        };
        using GitSyncService service = GitSyncTestSupport.Create(GitSyncTestSupport.Settings(fixture), syncService);

        GitOperationResult result = await service.FullSyncAsync();

        result.Success.Should().BeFalse();
        result.Warnings.Should().Contain(
        [
            MessageKeys.GitSyncResultEntriesNotSynced + "|1|" + RefusedFile,
            MessageKeys.GitSyncResultEntriesNotSynced + "|1|kept-back.json",
        ]);
    }

    [Fact]
    public async Task ASync_WithOnlyInformativeWarnings_DoesNotWarn()
    {
        using Fixture fixture = Fixture.Create();
        await using TwinShellSyncFixture library = await TwinShellSyncFixture.CreateAsync();
        await library.SeedAsync();
        using GitSyncService service = GitSyncTestSupport.Create(
            GitSyncTestSupport.Settings(fixture),
            library.SyncService);
        (await service.FullSyncAsync()).Success.Should().BeTrue();
        library.DbContext.ChangeTracker.Clear();
        TwinShell.Core.Models.Action kept = (await library.Actions.GetByIdAsync("action-list-users"))!;
        kept.UpdatedAt = DateTime.UtcNow;
        await library.Actions.UpdateAsync(kept);
        library.DbContext.ChangeTracker.Clear();

        GitOperationResult result = await service.FullSyncAsync();

        result.Success.Should().BeTrue(result.ErrorDetails);
        result.Conflicts.Should().NotBeEmpty("the newer local copy is kept, which is not a failure");
        result.Warnings.Should().BeEmpty();
    }
}
