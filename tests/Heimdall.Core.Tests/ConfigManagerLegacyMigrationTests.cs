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

using System.Text;
using Heimdall.Core.Configuration;

namespace Heimdall.Core.Tests;

/// <summary>
/// The data of the old install folder layout is copied once: a file deleted since does not come
/// back, and a good backup wins over the old copy.
/// </summary>
public sealed class ConfigManagerLegacyMigrationTests : IDisposable
{
    private const string LegacySettings = """{"defaultLocale":"fr"}""";
    private const string LegacyServers = """[{"id":"legacy","displayName":"Legacy"}]""";
    private const string SessionSnapshotName = "session-snapshot.json";

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "heimdall-legacy-" + Guid.NewGuid().ToString("N"));

    private string InstallRoot => Path.Combine(_root, "install");

    private string DataRoot => Path.Combine(_root, "data");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task DeletedFiles_StayDeleted_OnTheNextStart()
    {
        WriteLegacy("config", "settings.json", LegacySettings);
        WriteLegacy("config", "servers.json", LegacyServers);
        WriteLegacy("config", SessionSnapshotName, "{}");
        WriteLegacy(AppConstants.MacrosDirectoryName, "macro.json", "{}");
        await new ConfigManager(InstallRoot, DataRoot).InitializeAsync();
        string snapshot = Path.Combine(DataRoot, SessionSnapshotName);
        string macro = Path.Combine(ApplicationDataPathResolver.GetMacrosDirectory(DataRoot), "macro.json");
        Assert.True(File.Exists(snapshot));
        Assert.True(File.Exists(macro));
        File.Delete(snapshot);
        File.Delete(macro);

        await new ConfigManager(InstallRoot, DataRoot).InitializeAsync();

        Assert.False(File.Exists(snapshot), "The deleted session snapshot came back.");
        Assert.False(File.Exists(macro), "The deleted macro came back.");
    }

    [Fact]
    public async Task AnInstallAlreadyInUse_IsNotCopiedOverAgain()
    {
        WriteLegacy(AppConstants.MacrosDirectoryName, "macro.json", "{}");
        Directory.CreateDirectory(DataRoot);
        await File.WriteAllTextAsync(Path.Combine(DataRoot, "settings.json"), "{}", Utf8NoBom);

        await new ConfigManager(InstallRoot, DataRoot).InitializeAsync();

        Assert.False(File.Exists(
            Path.Combine(ApplicationDataPathResolver.GetMacrosDirectory(DataRoot), "macro.json")));
    }

    [Fact]
    public async Task AMissingDocument_IsRestoredFromItsBackup_NotFromTheOldCopy()
    {
        const string NewerSettings = """{"defaultLocale":"es"}""";
        WriteLegacy("config", "settings.json", LegacySettings);
        Directory.CreateDirectory(DataRoot);
        await File.WriteAllTextAsync(Path.Combine(DataRoot, "settings.json.bak"), NewerSettings, Utf8NoBom);

        ConfigManager manager = new(InstallRoot, DataRoot);
        await manager.InitializeAsync();

        Assert.Equal(NewerSettings, await File.ReadAllTextAsync(manager.SettingsPath));
    }

    [Fact]
    public async Task AFirstCopyThatStoppedPartWay_IsCompletedAtTheNextStart()
    {
        WriteLegacy("config", "settings.json", LegacySettings);
        WriteLegacy("config", "servers.json", LegacyServers);
        WriteLegacy(AppConstants.MacrosDirectoryName, "macro.json", "{}");
        string macros = ApplicationDataPathResolver.GetMacrosDirectory(DataRoot);
        Directory.CreateDirectory(DataRoot);

        // A file where the macros directory belongs stops the copy after the runtime files.
        await File.WriteAllTextAsync(macros, "", Utf8NoBom);
        await Assert.ThrowsAnyAsync<IOException>(() => new ConfigManager(InstallRoot, DataRoot).InitializeAsync());
        File.Delete(macros);

        ConfigManager manager = new(InstallRoot, DataRoot);
        await manager.InitializeAsync();

        Assert.Equal(LegacySettings, await File.ReadAllTextAsync(manager.SettingsPath));
        Assert.Equal(LegacyServers, await File.ReadAllTextAsync(manager.ServersPath));
        Assert.True(File.Exists(Path.Combine(macros, "macro.json")));
    }

    [Fact]
    public async Task AMarkerThatCannotBeWritten_DoesNotStopTheStart()
    {
        WriteLegacy("config", "settings.json", LegacySettings);

        // A directory where the marker belongs refuses the write, as a read-only data root would.
        Directory.CreateDirectory(Path.Combine(DataRoot, AppConstants.LegacyDataMigratedMarkerFileName));

        ConfigManager manager = new(InstallRoot, DataRoot);
        await manager.InitializeAsync();

        Assert.Equal(LegacySettings, await File.ReadAllTextAsync(manager.SettingsPath));
    }

    private void WriteLegacy(string directory, string fileName, string content)
    {
        string target = Path.Combine(InstallRoot, directory);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, fileName), content, Utf8NoBom);
    }
}
