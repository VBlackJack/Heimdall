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
using TwinShell.Core.Enums;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;

namespace TwinShell.Infrastructure.Tests;

/// <summary>
/// The shape of the template files that older builds of a team still read.
/// </summary>
/// <remarks>
/// The builds before <c>refuseOptionOrTraversal</c> refuse a whole template carrying a field their
/// schema does not know, so the field is written only where the refusal is on.
/// </remarks>
public sealed class JsonSyncServiceTemplateShapeTests
{
    private const string FieldName = "refuseOptionOrTraversal";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheOptionOrTraversalField_IsWrittenOnlyWhenSet(bool refuses)
    {
        string exportPath = Path.Combine(Path.GetTempPath(), "heimdall_template_shape_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportPath);
        try
        {
            await using TwinShellSyncFixture fixture = await TwinShellSyncFixture.CreateAsync();
            CommandTemplate template = new()
            {
                Id = "shape-template",
                PublicId = Guid.NewGuid(),
                Name = "Shape",
                Platform = Platform.Linux,
                CommandPattern = "ls {path}",
                Parameters =
                [
                    new TemplateParameter
                    {
                        Name = "path",
                        Label = "Path",
                        Type = "string",
                        RefuseOptionOrTraversal = refuses
                    }
                ]
            };
            await fixture.Templates.AddAsync(template);
            await fixture.Actions.AddAsync(new TwinShell.Core.Models.Action
            {
                Id = "shape-action",
                PublicId = Guid.NewGuid(),
                Title = "Shape",
                Category = "Shape",
                Platform = Platform.Linux,
                LinuxCommandTemplateId = template.Id,
                LinuxCommandTemplate = template,
                IsUserCreated = true
            });

            SyncExportResult result = await fixture.SyncService.ExportDataToYamlAsync(exportPath);

            result.Success.Should().BeTrue();
            string file = Directory.GetFiles(Path.Combine(exportPath, "templates"), "*.json").Should().ContainSingle().Which;
            File.ReadAllText(file).Contains(FieldName, StringComparison.Ordinal).Should().Be(refuses);
        }
        finally
        {
            Directory.Delete(exportPath, recursive: true);
        }
    }
}
