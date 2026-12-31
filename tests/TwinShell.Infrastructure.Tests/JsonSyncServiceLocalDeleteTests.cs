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

using System.Text.Json.Nodes;
using FluentAssertions;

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
        string actionFile = Directory.GetFiles(
            Path.Combine(_folder, "actions"),
            $"*{_seed.Actions[0].PublicId:N}.json",
            SearchOption.AllDirectories).Single();
        JsonObject content = JsonNode.Parse(File.ReadAllText(actionFile))!.AsObject();
        content["updatedAt"] = DateTime.UtcNow.AddMinutes(1);
        File.WriteAllText(actionFile, content.ToJsonString());

        await _fixture.SyncService.ImportDataFromYamlAsync(_folder);
        _fixture.DbContext.ChangeTracker.Clear();

        (await _fixture.Actions.GetByPublicIdAsync(_seed.Actions[0].PublicId))!
            .WindowsCommandTemplate.Should().NotBeNull();
    }
}
