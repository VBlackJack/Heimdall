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
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;
using TwinShell.Infrastructure.Services;

namespace TwinShell.Infrastructure.Tests;

/// <summary>
/// A pull imports the folder before the export removes a deleted entry's file: an entry deleted
/// here must not come back from that file.
/// </summary>
public sealed class JsonSyncServiceLocalDeleteTests : IAsyncLifetime
{
    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "heimdall_local_delete_" + Guid.NewGuid().ToString("N"));

    private TwinShellSyncFixture _fixture = null!;
    private SeededSyncData _seed = null!;

    public async Task InitializeAsync()
    {
        _fixture = await TwinShellSyncFixture.CreateAsync();
        _seed = await _fixture.SeedAsync();
        (await _fixture.SyncService.ExportDataToYamlAsync(_folder)).Success.Should().BeTrue();
        _fixture.DbContext.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _fixture.DisposeAsync();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task DeletedEntries_AreNotImportedBack()
    {
        await _fixture.Actions.DeleteAsync(_seed.Actions[0].Id);
        await _fixture.Batches.DeleteAsync(_seed.Batch.Id);
        await _fixture.Categories.DeleteAsync(_seed.Category.Id);
        await _fixture.Templates.DeleteAsync(_seed.Template.Id);
        _fixture.DbContext.ChangeTracker.Clear();

        (await _fixture.SyncService.ImportDataFromYamlAsync(_folder)).Success.Should().BeTrue();

        (await _fixture.Actions.GetByPublicIdAsync(_seed.Actions[0].PublicId)).Should().BeNull();
        (await _fixture.Batches.GetByPublicIdAsync(_seed.Batch.PublicId)).Should().BeNull();
        (await _fixture.Categories.GetByPublicIdAsync(_seed.Category.PublicId)).Should().BeNull();
        (await _fixture.Templates.GetByPublicIdAsync(_seed.Template.PublicId)).Should().BeNull();
    }

    [Fact]
    public async Task AnActionEditedElsewhereAfterTheDelete_ComesBackWithItsCommand()
    {
        await _fixture.Actions.DeleteAsync(_seed.Actions[0].Id);
        await _fixture.Templates.DeleteAsync(_seed.Template.Id);
        _fixture.DbContext.ChangeTracker.Clear();
        string otherFolder = await ExportAnEditMadeElsewhereAsync(DateTime.UtcNow.AddMinutes(1));

        (await _fixture.SyncService.ImportDataFromYamlAsync(otherFolder)).Success.Should().BeTrue();
        _fixture.DbContext.ChangeTracker.Clear();

        (await _fixture.Actions.GetByPublicIdAsync(_seed.Actions[0].PublicId))!
            .WindowsCommandTemplate.Should().NotBeNull();
    }

    [Fact]
    public async Task AnActionDeletedMinutesAfterItsLastEdit_StaysDeleted()
    {
        TwinShell.Core.Models.Action edited = (await _fixture.Actions.GetByIdAsync(_seed.Actions[0].Id))!;
        edited.UpdatedAt = DateTime.UtcNow.AddMinutes(-5);
        await _fixture.Actions.UpdateAsync(edited);
        _fixture.DbContext.ChangeTracker.Clear();
        (await _fixture.SyncService.ExportDataToYamlAsync(_folder)).Success.Should().BeTrue();
        _fixture.DbContext.ChangeTracker.Clear();
        await _fixture.Actions.DeleteAsync(_seed.Actions[0].Id);
        _fixture.DbContext.ChangeTracker.Clear();

        (await _fixture.SyncService.ImportDataFromYamlAsync(_folder)).Success.Should().BeTrue();
        _fixture.DbContext.ChangeTracker.Clear();

        (await _fixture.Actions.GetByPublicIdAsync(_seed.Actions[0].PublicId)).Should().BeNull();
    }

    /// <summary>
    /// An import of an export file puts a deleted action back under its public ids, dated now:
    /// the folder's older copy must neither rewrite its command nor be pushed again.
    /// </summary>
    [Fact]
    public async Task AnActionDeletedThenImportedBack_KeepsItsCommandThroughTheNextSync()
    {
        const string RestoredPattern = "Get-ADUser -Identity {searchBase}";
        TwinShell.Core.Models.Action restored = (await _fixture.Actions.GetByIdAsync(_seed.Actions[0].Id))!;
        _fixture.DbContext.ChangeTracker.Clear();
        await _fixture.Actions.DeleteAsync(_seed.Actions[0].Id);
        _fixture.DbContext.ChangeTracker.Clear();
        restored.Id = "action-list-users-restored";
        restored.UpdatedAt = DateTime.UtcNow;
        restored.WindowsCommandTemplate!.CommandPattern = RestoredPattern;
        await _fixture.Actions.AddAsync(restored);
        _fixture.DbContext.ChangeTracker.Clear();

        SyncImportResult imported = await _fixture.SyncService.ImportDataFromYamlAsync(_folder);
        _fixture.DbContext.ChangeTracker.Clear();

        imported.Success.Should().BeTrue();
        (await _fixture.Templates.GetByPublicIdAsync(_seed.Template.PublicId))!
            .CommandPattern.Should().Be(RestoredPattern);
        imported.Conflicts.Should().Contain(c => c.EntityId == _seed.Actions[0].PublicId);
        (await _fixture.SyncService.ExportDataToYamlAsync(_folder)).Success.Should().BeTrue();
        Directory.GetFiles(Path.Combine(_folder, "templates"), "*.json")
            .Select(File.ReadAllText)
            .Should().ContainSingle()
            .Which.Should().Contain(RestoredPattern);
    }

    [Fact]
    public async Task ARunbookDeletedThenImportedBack_IsReportedAsKept()
    {
        const string RestoredName = "Identity Audit restored";
        CommandBatch restored = (await _fixture.Batches.GetByPublicIdAsync(_seed.Batch.PublicId))!;
        _fixture.DbContext.ChangeTracker.Clear();
        await _fixture.Batches.DeleteAsync(_seed.Batch.Id);
        _fixture.DbContext.ChangeTracker.Clear();
        restored.Name = RestoredName;
        restored.UpdatedAt = DateTime.UtcNow;
        await _fixture.Batches.AddAsync(restored);
        _fixture.DbContext.ChangeTracker.Clear();

        SyncImportResult imported = await _fixture.SyncService.ImportDataFromYamlAsync(_folder);
        _fixture.DbContext.ChangeTracker.Clear();

        imported.Success.Should().BeTrue();
        imported.Conflicts.Should().Contain(c => c.EntityId == _seed.Batch.PublicId);
        (await _fixture.Batches.GetByPublicIdAsync(_seed.Batch.PublicId))!.Name.Should().Be(RestoredName);
    }

    /// <summary>
    /// A second install takes the folder in, edits the first action at <paramref name="editedAt"/>
    /// and exports: the dates of that folder are written the way the product writes them.
    /// </summary>
    private async Task<string> ExportAnEditMadeElsewhereAsync(DateTime editedAt)
    {
        await using TwinShellSyncFixture other = await TwinShellSyncFixture.CreateAsync();
        (await other.SyncService.ImportDataFromYamlAsync(_folder)).Success.Should().BeTrue();
        other.DbContext.ChangeTracker.Clear();
        TwinShell.Core.Models.Action edited = (await other.Actions.GetByPublicIdAsync(_seed.Actions[0].PublicId))!;
        edited.UpdatedAt = editedAt;
        await other.Actions.UpdateAsync(edited);
        other.DbContext.ChangeTracker.Clear();
        string otherFolder = Path.Combine(_folder, "elsewhere");
        (await other.SyncService.ExportDataToYamlAsync(otherFolder)).Success.Should().BeTrue();
        return otherFolder;
    }

    /// <summary>
    /// A date read back from the database carries no kind: it is already UTC, so reading it as
    /// local time would move it by the offset of the machine.
    /// </summary>
    /// <remarks>
    /// On a machine set to UTC that move is zero, so this cannot fail there: a CI run on a
    /// UTC image does not protect this rule.
    /// </remarks>
    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    public void AsUtc_KeepsTheTicksOfADateThatIsNotLocal(DateTimeKind kind)
    {
        DateTime stored = new(2026, 7, 1, 14, 0, 0, kind);

        DateTime utc = JsonSyncService.AsUtc(stored);

        utc.Ticks.Should().Be(stored.Ticks);
        utc.Kind.Should().Be(DateTimeKind.Utc);
    }
}
