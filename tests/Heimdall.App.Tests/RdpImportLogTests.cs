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

using System.IO;
using Heimdall.App.Services.Import;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;

namespace Heimdall.App.Tests;

/// <summary>
/// The .rdp import log says which file was applied and how, never the profile's display name nor
/// whether the file held a saved password.
/// </summary>
[Collection(ConnectionNamesInLogCollection.Name)]
public sealed class RdpImportLogTests : IDisposable
{
    private const string ProfileName = "payroll-db01.contoso.example";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"heimdall-rdp-import-log-{Guid.NewGuid():N}");

    public RdpImportLogTests()
    {
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(Path.Combine(_root, "logs"), flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    [Fact]
    public async Task ARenamedImport_LogsNeitherTheProfileNameNorThePasswordBlob()
    {
        ConfigManager configManager = new(_root);
        await configManager.SaveServersAsync(
            [new ServerProfileDto { Id = "saved", DisplayName = ProfileName, ConnectionType = "RDP", RemoteServer = "old" }]);
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        RdpImportService service = new(configManager, localizer);

        // A generic file name makes the proposed profile name the address the file connects to.
        string path = Path.Combine(_root, "Default.rdp");
        await File.WriteAllTextAsync(path, $"full address:s:{ProfileName}\r\npassword 51:b:0102");
        RdpImportPreview preview = await service.PreviewAsync([path], CancellationToken.None);
        RdpImportPreviewEntry entry = Assert.Single(preview.Entries);
        Assert.Equal(ProfileName, entry.ProposedName);
        Assert.True(entry.HasPasswordBlob);

        RdpImportResult result = await service.ApplyAsync(
            preview,
            new RdpImportSelection
            {
                Entries =
                [
                    new RdpImportSelectionEntry
                    {
                        SourceFilePath = path,
                        IsSelected = true,
                        ConflictResolution = RdpConflictResolution.AutoRename
                    }
                ]
            },
            CancellationToken.None);

        Assert.Equal(1, result.RenamedCount);
        FileLogger.Flush();
        string log = string.Concat(Directory.GetFiles(Path.Combine(_root, "logs")).Select(File.ReadAllText));
        Assert.Contains("[RdpImport] Default.rdp renamed", log, StringComparison.Ordinal);
        Assert.DoesNotContain(ProfileName, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passwordBlob", log, StringComparison.OrdinalIgnoreCase);
    }
}
