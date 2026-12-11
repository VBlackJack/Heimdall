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
using Heimdall.App.Services;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// The name a folder carries on the tab strip belongs to the folder: it goes with it when the
/// folder is renamed or moved, and is gone with it when the folder is deleted.
/// </summary>
public sealed class FolderTabGroupNameFollowsTheFolderTests : IAsyncLifetime
{
    private string _root = string.Empty;
    private ConfigManager _config = null!;

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "heimdall-tabname", Guid.NewGuid().ToString("N"));
        _config = new ConfigManager(_root);
        await _config.InitializeAsync();
        await _config.SaveServersAsync(
        [
            new ServerProfileDto { Id = "web", DisplayName = "web", Group = "Prod/VDM", RemoteServer = "web.example.test" },
            new ServerProfileDto { Id = "archive", DisplayName = "archive", Group = "Archive", RemoteServer = "archive.example.test" },
        ]);
        AppSettings settings = await _config.LoadSettingsAsync();
        settings.GroupDefaults["Prod/VDM"] = new GroupDefaultsDto { TabGroupName = "Prod desktops", Color = "#112233" };
        await _config.SaveSettingsAsync(settings);
    }

    public Task DisposeAsync()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task RenamingTheFolder_CarriesTheName()
    {
        FolderRenameResult result = await new FolderRenameService(_config).RenameAsync("Prod/VDM", "Desktops");

        Assert.Equal(FolderRenameStatus.Renamed, result.Status);
        GroupDefaultsDto moved = (await _config.LoadSettingsAsync()).GroupDefaults["Prod/Desktops"];
        Assert.Equal("Prod desktops", moved.TabGroupName);
        Assert.Equal("#112233", moved.Color);
        Assert.DoesNotContain("Prod/VDM", (await _config.LoadSettingsAsync()).GroupDefaults.Keys);
    }

    [Fact]
    public async Task MovingTheFolder_CarriesTheName()
    {
        FolderMoveResult result = await new FolderMoveService(_config).MoveAsync("Prod/VDM", "Archive");

        Assert.Equal(FolderMoveStatus.Moved, result.Status);
        Assert.Equal("Prod desktops", (await _config.LoadSettingsAsync()).GroupDefaults["Archive/VDM"].TabGroupName);
        Assert.DoesNotContain("Prod/VDM", (await _config.LoadSettingsAsync()).GroupDefaults.Keys);
    }

    [Fact]
    public async Task DeletingTheFolder_RemovesTheName()
    {
        FolderDeletionResult result = await new FolderDeletionService(_config).DeleteAsync("Prod/VDM", () => Task.CompletedTask);

        Assert.NotNull(result);
        Assert.DoesNotContain("Prod/VDM", (await _config.LoadSettingsAsync()).GroupDefaults.Keys);
    }
}
