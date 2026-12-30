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
/// The sidebar of a new install opens at the width the window intends. The shipped file and the
/// type's own default said 220, under the minimum, so it opened at that minimum instead.
/// </summary>
public sealed class SidebarWidthDefaultTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-sidebar-width-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task ShippedSettingsAndTypeDefault_AreTheIntendedWidth()
    {
        string shipped = Path.Combine(AppContext.BaseDirectory, "config", "settings.default.json");
        Assert.True(File.Exists(shipped), $"settings.default.json not found at {shipped}");

        AppSettings fromFile = await LoadAsync(await File.ReadAllTextAsync(shipped));

        Assert.Equal(WindowUIState.DefaultSidebarWidth, fromFile.SidebarWidth);
        Assert.Equal(WindowUIState.DefaultSidebarWidth, new AppSettings().SidebarWidth);
    }

    [Fact]
    public async Task ASettingsFileWithoutTheWidth_ReadsTheIntendedWidth()
    {
        AppSettings settings = await LoadAsync("""{"defaultLocale":"en"}""");

        Assert.Equal(WindowUIState.DefaultSidebarWidth, settings.SidebarWidth);
    }

    [Theory]
    [InlineData(220)]
    [InlineData(300)]
    public async Task AStoredWidth_IsKept(int stored)
    {
        AppSettings settings = await LoadAsync($$"""{"sidebarWidth":{{stored}}}""");

        Assert.Equal(stored, settings.SidebarWidth);
    }

    private async Task<AppSettings> LoadAsync(string json)
    {
        ConfigManager manager = new(_root);
        await manager.InitializeAsync();
        await File.WriteAllTextAsync(manager.SettingsPath, json);
        return await manager.LoadSettingsAsync();
    }
}
