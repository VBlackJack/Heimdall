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
using TwinShell.Core.Models;
using ActionModel = TwinShell.Core.Models.Action;

namespace TwinShell.Infrastructure.Tests;

/// <summary>
/// An action received through the sync folder keeps its command, and no install writes the
/// shared action file back without it.
/// </summary>
public sealed class JsonSyncServiceTemplateLinkTests
{
    private const string TemplateReference = "windowsTemplateId";

    [Fact]
    public async Task AnImportedAction_KeepsItsCommand_AndTheNextExportKeepsItsReference()
    {
        await using Library library = await Library.CreateAsync();

        (await library.Second.SyncService.ImportDataFromYamlAsync(library.Folder)).Success.Should().BeTrue();

        (await library.LoadAsync(library.Second)).WindowsCommandTemplate!.CommandPattern
            .Should().Be(library.Seed.Template.CommandPattern);

        (await library.Second.SyncService.ExportDataToYamlAsync(library.Folder)).Success.Should().BeTrue();
        library.ReadActionFile()[TemplateReference]!.GetValue<Guid>().Should().Be(library.Seed.Template.PublicId);

        await using TwinShellSyncFixture third = await TwinShellSyncFixture.CreateAsync();
        await third.SyncService.ImportDataFromYamlAsync(library.Folder);
        (await library.LoadAsync(third)).WindowsCommandTemplate.Should().NotBeNull();
    }

    [Fact]
    public async Task AnActionStoredWithoutItsLink_IsRepairedByTheNextImport()
    {
        await using Library library = await Library.CreateAsync();
        await library.Second.SyncService.ImportDataFromYamlAsync(library.Folder);
        ActionModel stripped = await library.LoadAsync(library.Second);
        stripped.WindowsCommandTemplateId = null;
        stripped.WindowsCommandTemplate = null;
        await library.Second.Actions.UpdateAsync(stripped);

        await library.Second.SyncService.ImportDataFromYamlAsync(library.Folder);

        (await library.LoadAsync(library.Second)).WindowsCommandTemplate.Should().NotBeNull();
    }

    [Fact]
    public async Task AStrippedFileOfTheSameTime_DoesNotEraseTheLocalLink()
    {
        await using Library library = await Library.CreateAsync();
        library.StripTemplateReference();

        await library.First.SyncService.ImportDataFromYamlAsync(library.Folder);

        (await library.LoadAsync(library.First)).WindowsCommandTemplate.Should().NotBeNull();
    }

    [Fact]
    public async Task ATemplateThatCannotBeResolved_KeepsTheLocalLink_AndIsReported()
    {
        await using Library library = await Library.CreateAsync();
        Guid unknown = Guid.NewGuid();
        library.EditActionFile(file =>
        {
            file[TemplateReference] = unknown;
            file["updatedAt"] = library.Seed.Actions[0].UpdatedAt.AddDays(1);
        });

        SyncImportResultAssert(await library.First.SyncService.ImportDataFromYamlAsync(library.Folder));

        (await library.LoadAsync(library.First)).WindowsCommandTemplate!.PublicId
            .Should().Be(library.Seed.Template.PublicId);

        static void SyncImportResultAssert(TwinShell.Core.Interfaces.SyncImportResult result)
            => result.Warnings.Should().Contain(w => w.Contains("template", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ANewerLocalCopy_IsNotCountedAsUnsynced_ForTheTemplateItsFileNames()
    {
        await using Library library = await Library.CreateAsync();
        library.EditActionFile(file =>
        {
            file[TemplateReference] = Guid.NewGuid();
            file["updatedAt"] = library.Seed.Actions[0].UpdatedAt.AddDays(-1);
        });

        var result = await library.First.SyncService.ImportDataFromYamlAsync(library.Folder);

        result.Conflicts.Should().Contain(conflict => conflict.EntityId == library.Seed.Actions[0].PublicId);
        result.UnsyncedEntries.Should().BeEmpty();
    }

    [Fact]
    public async Task AnActionImportedWithoutItsTemplate_DoesNotStripTheSharedFile()
    {
        await using Library library = await Library.CreateAsync();
        foreach (string templateFile in Directory.GetFiles(Path.Combine(library.Folder, "templates"), "*.json"))
        {
            File.Delete(templateFile);
        }

        await library.Second.SyncService.ImportDataFromYamlAsync(library.Folder);
        await library.Second.SyncService.ExportDataToYamlAsync(library.Folder);

        library.ReadActionFile()[TemplateReference]!.GetValue<Guid>().Should().Be(library.Seed.Template.PublicId);
    }

    /// <summary>A first install's export, and a second, empty one.</summary>
    private sealed class Library : IAsyncDisposable
    {
        private Library(TwinShellSyncFixture first, TwinShellSyncFixture second, SeededSyncData seed, string folder)
        {
            First = first;
            Second = second;
            Seed = seed;
            Folder = folder;
        }

        internal TwinShellSyncFixture First { get; }

        internal TwinShellSyncFixture Second { get; }

        internal SeededSyncData Seed { get; }

        internal string Folder { get; }

        internal static async Task<Library> CreateAsync()
        {
            TwinShellSyncFixture first = await TwinShellSyncFixture.CreateAsync();
            TwinShellSyncFixture second = await TwinShellSyncFixture.CreateAsync();
            SeededSyncData seed = await first.SeedAsync();
            string folder = Path.Combine(Path.GetTempPath(), "heimdall_template_link_" + Guid.NewGuid().ToString("N"));
            (await first.SyncService.ExportDataToYamlAsync(folder)).Success.Should().BeTrue();
            return new Library(first, second, seed, folder);
        }

        internal async Task<ActionModel> LoadAsync(TwinShellSyncFixture fixture)
        {
            fixture.DbContext.ChangeTracker.Clear();
            return (await fixture.Actions.GetByPublicIdAsync(Seed.Actions[0].PublicId))!;
        }

        internal JsonObject ReadActionFile()
            => JsonNode.Parse(File.ReadAllText(ActionFilePath()))!.AsObject();

        internal void EditActionFile(Action<JsonObject> edit)
        {
            string path = ActionFilePath();
            JsonObject file = ReadActionFile();
            edit(file);
            File.WriteAllText(path, file.ToJsonString());
        }

        internal void StripTemplateReference()
            => EditActionFile(file => file.Remove(TemplateReference));

        private string ActionFilePath()
            => Directory.GetFiles(
                Path.Combine(Folder, "actions"),
                $"*{Seed.Actions[0].PublicId:N}.json",
                SearchOption.AllDirectories).Single();

        public async ValueTask DisposeAsync()
        {
            await First.DisposeAsync();
            await Second.DisposeAsync();
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, recursive: true);
            }
        }
    }
}
