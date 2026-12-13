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
using System.Text.Json;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;

namespace Heimdall.Core.Tests;

[Collection("FileLogger")]
public sealed class ConfigManagerSchemaResilienceTests : IDisposable
{
    private readonly string _tempDirectory;
    private readonly string _logDirectory;
    private readonly ConfigManager _manager;

    public ConfigManagerSchemaResilienceTests()
    {
        _tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "Heimdall.Schema.Tests." + Guid.NewGuid().ToString("N"));
        _logDirectory = Path.Combine(_tempDirectory, "logs");
        Directory.CreateDirectory(Path.Combine(_tempDirectory, "config"));
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory);
        _manager = new ConfigManager(_tempDirectory);
    }

    public void Dispose()
    {
        FileLogger.Flush();
        FileLogger.SetEnabled(true);
        try
        {
            if (Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public async Task LoadSettingsAsync_ErrorDiagnostic_IsLoggedWithoutRefusal()
    {
        await WriteUtf8Async(
            _manager.SettingsPath,
            """
            {
              "sshGateways": [
                {
                  "id": "self-parent",
                  "name": "Self Parent",
                  "host": "gateway.example.test",
                  "port": 22,
                  "user": "ops",
                  "parentGatewayId": "self-parent"
                }
              ]
            }
            """);

        AppSettings settings = await _manager.LoadSettingsAsync();

        Assert.Equal("self-parent", Assert.Single(settings.SshGateways).ParentGatewayId);
        string logContent = ReadLogContent();
        Assert.Contains("[Error]", logContent, StringComparison.Ordinal);
        Assert.Contains(nameof(SshGatewayDto.ParentGatewayId), logContent, StringComparison.Ordinal);
    }

    // The server list was guarded and the gateway list was not, so either shape threw on load
    // and stopped the application at startup.
    [Theory]
    [InlineData("""{ "sshGateways": null }""")]
    [InlineData("""{ "sshGateways": [ null ] }""")]
    public async Task LoadSettingsAsync_NullGatewayListOrEntry_LoadsAnEmptyList(string json)
    {
        await WriteUtf8Async(_manager.SettingsPath, json);

        AppSettings settings = await _manager.LoadSettingsAsync();

        Assert.Empty(settings.SshGateways);
        await _manager.MergeSettingAsync(_ => { });
    }

    // Only the gateway list used to be guarded: each of these threw on load or at first use and
    // stopped the application at startup.
    [Theory]
    [InlineData("""{ "trustedHostKeysV2": null }""")]
    [InlineData("""{ "trustedHostKeys": null, "trustedHostKeysV2": { "h:22": { "fingerprint": "SHA256:a" } } }""")]
    [InlineData("""{ "trustedHostKeysV2": { "h:22": null } }""")]
    [InlineData("""{ "externalTools": null, "projects": [ null ], "groupDefaults": { "g": null } }""")]
    [InlineData("""{ "trustedRdpCertificates": { "host": [ null ] }, "scheduledTasks": null, "treeExpandedNodes": null }""")]
    public async Task LoadSettingsAsync_NullCollectionsOrEntries_LoadWithoutThrowing(string json)
    {
        await WriteUtf8Async(_manager.SettingsPath, json);

        AppSettings settings = await _manager.LoadSettingsAsync();

        Assert.NotNull(settings.TrustedHostKeysV2);
        Assert.DoesNotContain(settings.TrustedHostKeysV2.Values, entry => entry is null);
        Assert.NotNull(settings.ExternalTools);
        Assert.DoesNotContain(settings.Projects, project => project is null);
        Assert.All(settings.TrustedRdpCertificates.Values, list => Assert.DoesNotContain(list, entry => entry is null));
        await _manager.MergeSettingAsync(_ => { });
    }

    [Fact]
    public async Task LoadSettingsAsync_EveryCollectionNull_LoadsAndKeepsTheDefaultPresets()
    {
        var properties = typeof(AppSettings).GetProperties()
            .Where(property => property.CanWrite
                && property.Name != nameof(AppSettings.ExtensionData)
                && (property.PropertyType.IsArray
                    || typeof(System.Collections.IList).IsAssignableFrom(property.PropertyType)
                    || typeof(System.Collections.IDictionary).IsAssignableFrom(property.PropertyType)))
            .ToList();
        string json = "{ " + string.Join(", ", properties.Select(property => $"\"{JsonNamingPolicy.CamelCase.ConvertName(property.Name)}\": null")) + " }";
        await WriteUtf8Async(_manager.SettingsPath, json);

        AppSettings settings = await _manager.LoadSettingsAsync();

        Assert.All(properties, property => Assert.NotNull(property.GetValue(settings)));
        Assert.Equal(AppSettings.DefaultRdpResolutionPresets, settings.RdpResolutionPresets);
    }

    [Theory]
    [InlineData("""{ "vaultMigrationState": "SomeFutureState" }""")]
    [InlineData("""{ "credentialProviderType": 42 }""")]
    [InlineData("""{ "broadcastScope": "Everywhere", "sshAgentPreference": "Telepathy" }""")]
    [InlineData("""{ "sshCryptoPolicy": "Paranoid" }""")]
    public async Task LoadSettingsAsync_UnknownEnumValue_FallsBackInsteadOfFailingTheWholeFile(string json)
    {
        await WriteUtf8Async(_manager.SettingsPath, json);

        AppSettings settings = await _manager.LoadSettingsAsync();
        AppSettings defaults = new();

        Assert.Equal(defaults.VaultMigrationState, settings.VaultMigrationState);
        Assert.Equal(defaults.CredentialProviderType, settings.CredentialProviderType);
        Assert.Equal(defaults.BroadcastScope, settings.BroadcastScope);
        Assert.Equal(defaults.SshAgentPreference, settings.SshAgentPreference);
        Assert.Equal(defaults.SshCryptoPolicy, settings.SshCryptoPolicy);
        Assert.Contains("is not a known", ReadLogContent(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "sessionTabGroupNaming": "Everywhere" }""")]
    [InlineData("""{ "sessionTabGroupNaming": 42 }""")]
    [InlineData("""{ "sessionTabGroupNaming": true }""")]
    public async Task LoadSettingsAsync_UnknownSessionTabGroupNaming_ShowsTheFolderNameInsteadOfFailingTheFile(string json)
    {
        await WriteUtf8Async(_manager.SettingsPath, json);

        AppSettings settings = await _manager.LoadSettingsAsync();

        Assert.Equal(SessionTabGroupNaming.FolderName, settings.SessionTabGroupNaming);
        Assert.Contains("is not a known SessionTabGroupNaming", ReadLogContent(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadSettingsAsync_KnownSessionTabGroupNaming_RoundTripsByName()
    {
        await WriteUtf8Async(_manager.SettingsPath, """{ "sessionTabGroupNaming": "ParentsWhenAmbiguous" }""");

        AppSettings settings = await _manager.LoadSettingsAsync();
        await _manager.MergeSettingAsync(_ => { });
        string written = await File.ReadAllTextAsync(_manager.SettingsPath);

        Assert.Equal(SessionTabGroupNaming.ParentsWhenAmbiguous, settings.SessionTabGroupNaming);
        Assert.Contains("\"ParentsWhenAmbiguous\"", written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadSettingsAsync_KnownEnumNames_StillRoundTrip()
    {
        await WriteUtf8Async(
            _manager.SettingsPath,
            """{ "broadcastScope": "AllTabs", "credentialProviderType": "WindowsCredentialManager" }""");

        AppSettings settings = await _manager.LoadSettingsAsync();
        await _manager.MergeSettingAsync(_ => { });
        string written = await File.ReadAllTextAsync(_manager.SettingsPath);

        Assert.Equal(CredentialProviderKind.WindowsCredentialManager, settings.CredentialProviderType);
        Assert.Contains("\"WindowsCredentialManager\"", written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadSettingsAsync_LegacyTrustMissingFromV2_IsCarriedOver()
    {
        await WriteUtf8Async(
            _manager.SettingsPath,
            """
            {
              "trustedHostKeys": { "a:22": "SHA256:a", "b:22": "SHA256:b" },
              "trustedHostKeysV2": { "a:22": { "fingerprint": "SHA256:a" } }
            }
            """);

        AppSettings settings = await _manager.LoadSettingsAsync();

        // A trust written only to the legacy map after a v2 entry existed was dropped on load.
        Assert.Equal("SHA256:b", settings.TrustedHostKeysV2["b:22"].Fingerprint);
    }

    [Fact]
    public async Task LoadSettingsAsync_FutureValues_ArePreservedAndLoggedAsWarnings()
    {
        await WriteUtf8Async(
            _manager.SettingsPath,
            """
            {
              "schemaVersion": 2,
              "defaultTheme": "Blade",
              "sshDefaultMode": "FutureMode",
              "futureSettingsField": "preserve-me"
            }
            """);

        AppSettings settings = await _manager.LoadSettingsAsync();

        Assert.Equal("Blade", settings.DefaultTheme);
        Assert.Equal("FutureMode", settings.SshDefaultMode);
        Assert.Equal(
            "preserve-me",
            settings.ExtensionData["futureSettingsField"].GetString());
        string logContent = ReadLogContent();
        Assert.Contains("[Warning]", logContent, StringComparison.Ordinal);
        Assert.Contains(nameof(AppSettings.SshDefaultMode), logContent, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(AppSettings.DefaultTheme), logContent, StringComparison.Ordinal);
    }

    // The reported case: a hand-edited 240 s tunnel delay was warned about as "outside the valid
    // range" and then waited out in full. The load path keeps the value by contract (the two tests
    // above); what was wrong was the sentence, which read as a correction the loader never made.
    // Both halves are pinned here: the value survives, and the log says that it does.
    [Fact]
    public async Task LoadSettingsAsync_OutOfRangeValue_IsKeptAsWrittenAndTheLogSaysSo()
    {
        const int OutOfRangeDelayMs = 240000;
        await WriteUtf8Async(
            _manager.SettingsPath,
            $$"""
            {
              "tunnelEstablishmentDelayMs": {{OutOfRangeDelayMs}}
            }
            """);

        AppSettings settings = await _manager.LoadSettingsAsync();

        Assert.Equal(OutOfRangeDelayMs, settings.TunnelEstablishmentDelayMs);
        string logContent = ReadLogContent();
        Assert.Contains("[Warning]", logContent, StringComparison.Ordinal);
        Assert.Contains(nameof(AppSettings.TunnelEstablishmentDelayMs), logContent, StringComparison.Ordinal);
        Assert.Contains("the loader keeps it as written", logContent, StringComparison.Ordinal);
        Assert.DoesNotContain("valid range", logContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadServersAsync_UnknownConnectionType_LoadsAndWarns()
    {
        await WriteUtf8Async(
            _manager.ServersPath,
            """
            [
              {
                "id": "future-server",
                "displayName": "Future Server",
                "remoteServer": "future.example.test",
                "connectionType": "UNKNOWN"
              }
            ]
            """);

        ServerProfileDto server = Assert.Single(await _manager.LoadServersAsync());

        Assert.Equal("UNKNOWN", server.ConnectionType);
        string logContent = ReadLogContent();
        Assert.Contains("[Warning]", logContent, StringComparison.Ordinal);
        Assert.Contains(nameof(ServerProfileDto.ConnectionType), logContent, StringComparison.Ordinal);
        Assert.Contains("UNKNOWN", logContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveSettingsAsync_InvalidVault_IsRejectedWithoutChangingBytes()
    {
        await WriteUtf8Async(
            _manager.SettingsPath,
            """
            {
              "defaultTheme": "Original",
              "vaultEnabled": true,
              "vaultWrappedDek": ""
            }
            """);
        byte[] originalBytes = await File.ReadAllBytesAsync(_manager.SettingsPath);
        AppSettings settings = await _manager.LoadSettingsAsync();
        settings.DefaultTheme = "Changed";

        ConfigurationValidationException exception =
            await Assert.ThrowsAsync<ConfigurationValidationException>(
                () => _manager.SaveSettingsAsync(settings));

        Assert.Contains(nameof(AppSettings.VaultEnabled), exception.Message, StringComparison.Ordinal);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(_manager.SettingsPath));
    }

    [Fact]
    public async Task MergeSettingAsync_SelfParentGateway_IsRejectedWithoutChangingBytes()
    {
        await WriteUtf8Async(
            _manager.SettingsPath,
            """
            {
              "defaultTheme": "Original",
              "sshGateways": [
                {
                  "id": "gateway-1",
                  "name": "Gateway",
                  "host": "gateway.example.test",
                  "port": 22,
                  "user": "ops"
                }
              ]
            }
            """);
        byte[] originalBytes = await File.ReadAllBytesAsync(_manager.SettingsPath);

        ConfigurationValidationException exception =
            await Assert.ThrowsAsync<ConfigurationValidationException>(
                () => _manager.MergeSettingAsync(settings =>
                    settings.SshGateways[0].ParentGatewayId = "gateway-1"));

        Assert.Contains(nameof(SshGatewayDto.ParentGatewayId), exception.Message, StringComparison.Ordinal);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(_manager.SettingsPath));
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("inventory")]
    public async Task UnknownField_SurvivesLoadThenSave(string documentKind)
    {
        if (documentKind == "settings")
        {
            await WriteUtf8Async(
                _manager.SettingsPath,
                """
                {
                  "schemaVersion": 1,
                  "defaultTheme": "Original",
                  "futureSettingsField": {
                    "enabled": true,
                    "label": "preserve-me"
                  }
                }
                """);

            AppSettings settings = await _manager.LoadSettingsAsync();
            settings.DefaultTheme = "Changed";
            await _manager.SaveSettingsAsync(settings);

            using JsonDocument written = JsonDocument.Parse(
                await File.ReadAllTextAsync(_manager.SettingsPath));
            JsonElement unknown = written.RootElement.GetProperty("futureSettingsField");
            Assert.True(unknown.GetProperty("enabled").GetBoolean());
            Assert.Equal("preserve-me", unknown.GetProperty("label").GetString());
            return;
        }

        await WriteUtf8Async(
            _manager.ServersPath,
            """
            {
              "schemaVersion": 1,
              "futureInventoryField": {
                "format": "preserve-me"
              },
              "servers": [
                {
                  "id": "server-1",
                  "displayName": "Original",
                  "remoteServer": "server.example.test",
                  "futureProfileField": {
                    "mode": "preserve-me"
                  }
                }
              ]
            }
            """);

        List<ServerProfileDto> servers = await _manager.LoadServersAsync();
        servers[0].DisplayName = "Changed";
        await _manager.SaveServersAsync(servers);

        using JsonDocument inventory = JsonDocument.Parse(
            await File.ReadAllTextAsync(_manager.ServersPath));
        Assert.Equal(
            "preserve-me",
            inventory.RootElement
                .GetProperty("futureInventoryField")
                .GetProperty("format")
                .GetString());
        Assert.Equal(
            "preserve-me",
            inventory.RootElement
                .GetProperty("servers")[0]
                .GetProperty("futureProfileField")
                .GetProperty("mode")
                .GetString());
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("inventory")]
    public async Task NewerSchemaVersion_IsNotOverwrittenOnSave(string documentKind)
    {
        string path;
        if (documentKind == "settings")
        {
            path = _manager.SettingsPath;
            await WriteUtf8Async(
                path,
                """
                {
                  "schemaVersion": 2,
                  "defaultTheme": "Future",
                  "futureSettingsField": "preserve-me"
                }
                """);
            byte[] originalBytes = await File.ReadAllBytesAsync(path);
            AppSettings settings = await _manager.LoadSettingsAsync();
            settings.DefaultTheme = "Changed";

            ConfigurationSchemaVersionException exception =
                await Assert.ThrowsAsync<ConfigurationSchemaVersionException>(
                    () => _manager.SaveSettingsAsync(settings));

            Assert.Equal(2, exception.FoundVersion);
            Assert.Equal(AppSettings.CurrentSchemaVersion, exception.SupportedVersion);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(path));
            return;
        }

        path = _manager.ServersPath;
        await WriteUtf8Async(
            path,
            """
            {
              "schemaVersion": 2,
              "futureInventoryField": "preserve-me",
              "servers": [
                {
                  "id": "server-1",
                  "displayName": "Future",
                  "remoteServer": "server.example.test"
                }
              ]
            }
            """);
        byte[] inventoryBytes = await File.ReadAllBytesAsync(path);
        List<ServerProfileDto> servers = await _manager.LoadServersAsync();
        servers[0].DisplayName = "Changed";

        ConfigurationSchemaVersionException inventoryException =
            await Assert.ThrowsAsync<ConfigurationSchemaVersionException>(
                () => _manager.SaveServersAsync(servers));

        Assert.Equal(2, inventoryException.FoundVersion);
        Assert.Equal(
            ServerInventoryDocument.CurrentSchemaVersion,
            inventoryException.SupportedVersion);
        Assert.Equal(inventoryBytes, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("inventory")]
    public async Task CurrentSchemaVersion_RoundTripsNormally(string documentKind)
    {
        if (documentKind == "settings")
        {
            await _manager.SaveSettingsAsync(new AppSettings { DefaultTheme = "Current" });

            AppSettings settings = await _manager.LoadSettingsAsync();
            using JsonDocument written = JsonDocument.Parse(
                await File.ReadAllTextAsync(_manager.SettingsPath));

            Assert.Equal("Current", settings.DefaultTheme);
            Assert.Equal(
                AppSettings.CurrentSchemaVersion,
                written.RootElement.GetProperty("schemaVersion").GetInt32());
            return;
        }

        await _manager.SaveServersAsync(
        [
            new ServerProfileDto
            {
                Id = "server-1",
                DisplayName = "Current",
                RemoteServer = "server.example.test"
            }
        ]);

        List<ServerProfileDto> servers = await _manager.LoadServersAsync();
        using JsonDocument inventory = JsonDocument.Parse(
            await File.ReadAllTextAsync(_manager.ServersPath));

        Assert.Equal("Current", Assert.Single(servers).DisplayName);
        Assert.Equal(
            ServerInventoryDocument.CurrentSchemaVersion,
            inventory.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("inventory")]
    public async Task VersionlessDocument_LoadsAsCurrentSchema(string documentKind)
    {
        if (documentKind == "settings")
        {
            await WriteUtf8Async(
                _manager.SettingsPath,
                """
                {
                  "defaultTheme": "Legacy"
                }
                """);

            AppSettings settings = await _manager.LoadSettingsAsync();

            Assert.Equal("Legacy", settings.DefaultTheme);
            Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
            return;
        }

        await WriteUtf8Async(
            _manager.ServersPath,
            """
            [
              {
                "id": "server-1",
                "displayName": "Legacy",
                "remoteServer": "server.example.test"
              }
            ]
            """);

        List<ServerProfileDto> servers = await _manager.LoadServersAsync();

        Assert.Equal("Legacy", Assert.Single(servers).DisplayName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0")]
    [InlineData("{ \"defaultTheme\": ")]
    public async Task LoadSettingsAsync_UnreadableFile_LoadsTheLastGoodCopy(string damaged)
    {
        await WriteUtf8Async(_manager.SettingsPath, damaged);
        await WriteUtf8Async(ConfigManager.BackupPathFor(_manager.SettingsPath), """{ "defaultTheme": "Blade" }""");

        AppSettings settings = await _manager.LoadSettingsAsync();

        // A file left empty or zeroed by a power cut stopped the application at startup.
        Assert.Equal("Blade", settings.DefaultTheme);
        Assert.Contains("settings.json", _manager.DocumentsRecoveredFromBackup);
    }

    [Fact]
    public async Task LoadSettingsAsync_UnreadableFileAndNoBackup_StillFailsAsBefore()
    {
        await WriteUtf8Async(_manager.SettingsPath, "{ broken");

        await Assert.ThrowsAnyAsync<JsonException>(() => _manager.LoadSettingsAsync());
        Assert.Empty(_manager.DocumentsRecoveredFromBackup);
    }

    [Fact]
    public async Task EverySave_KeepsTheFileItReplacesAsTheBackup()
    {
        await WriteUtf8Async(_manager.SettingsPath, """{ "defaultTheme": "Before" }""");

        await _manager.MergeSettingAsync(settings => settings.DefaultTheme = "After");

        AppSettings saved = await _manager.LoadSettingsAsync();
        string backup = await File.ReadAllTextAsync(ConfigManager.BackupPathFor(_manager.SettingsPath));
        Assert.Equal("After", saved.DefaultTheme);
        Assert.Contains("Before", backup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SavingOverADamagedFile_NeverCopiesTheDamageOverTheGoodBackup()
    {
        string backupPath = ConfigManager.BackupPathFor(_manager.SettingsPath);
        await WriteUtf8Async(_manager.SettingsPath, "\0\0\0");
        await WriteUtf8Async(backupPath, """{ "defaultTheme": "Good" }""");

        await _manager.MergeSettingAsync(settings => settings.SshDefaultMode = "External");

        AppSettings saved = await _manager.LoadSettingsAsync();
        Assert.Equal("Good", saved.DefaultTheme);
        Assert.Equal("External", saved.SshDefaultMode);
        Assert.Contains("Good", await File.ReadAllTextAsync(backupPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadServersAsync_UnreadableFile_LoadsTheLastGoodCopy()
    {
        await WriteUtf8Async(_manager.ServersPath, "");
        await WriteUtf8Async(
            ConfigManager.BackupPathFor(_manager.ServersPath),
            """[ { "id": "s1", "displayName": "Kept", "connectionType": "SSH" } ]""");

        List<ServerProfileDto> servers = await _manager.LoadServersAsync();

        Assert.Equal("Kept", Assert.Single(servers).DisplayName);
        Assert.Contains("servers.json", _manager.DocumentsRecoveredFromBackup);
    }

    [Fact]
    public async Task InitializeAsync_MissingSettingsWithBackup_RestoresTheBackupAndKeepsIt()
    {
        string backupPath = ConfigManager.BackupPathFor(_manager.SettingsPath);
        await WriteUtf8Async(backupPath, """{ "defaultTheme": "Blade" }""");

        await _manager.InitializeAsync();
        AppSettings settings = await _manager.LoadSettingsAsync();

        // Started on defaults, the next save copied them over the only good copy.
        Assert.Equal("Blade", settings.DefaultTheme);
        Assert.Contains("settings.json", _manager.DocumentsRecoveredFromBackup);

        await _manager.MergeSettingAsync(saved => saved.SshDefaultMode = "External");
        await _manager.MergeSettingAsync(saved => saved.SshDefaultMode = "Embedded");
        Assert.Contains("Blade", await File.ReadAllTextAsync(backupPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadSettingsAsync_MissingFileWithBackup_LoadsTheLastGoodCopy()
    {
        await WriteUtf8Async(ConfigManager.BackupPathFor(_manager.SettingsPath), """{ "defaultTheme": "Blade" }""");

        AppSettings settings = await _manager.LoadSettingsAsync();

        Assert.Equal("Blade", settings.DefaultTheme);
        Assert.Contains("settings.json", _manager.DocumentsRecoveredFromBackup);
    }

    [Fact]
    public async Task InitializeAsync_MissingSettingsAndNoBackup_StartsOnDefaultsWithoutRecovery()
    {
        await _manager.InitializeAsync();

        Assert.True(File.Exists(_manager.SettingsPath));
        Assert.Empty(_manager.DocumentsRecoveredFromBackup);
    }

    [Fact]
    public async Task InitializeAsync_MissingServersWithBackup_RestoresTheBackup()
    {
        await WriteUtf8Async(
            ConfigManager.BackupPathFor(_manager.ServersPath),
            """[ { "id": "s1", "displayName": "Kept", "connectionType": "SSH" } ]""");

        await _manager.InitializeAsync();
        List<ServerProfileDto> servers = await _manager.LoadServersAsync();

        Assert.Equal("Kept", Assert.Single(servers).DisplayName);
        Assert.Contains("servers.json", _manager.DocumentsRecoveredFromBackup);
    }

    private static Task WriteUtf8Async(string path, string content) =>
        File.WriteAllTextAsync(path, content, new UTF8Encoding(false));

    private string ReadLogContent()
    {
        FileLogger.Flush();
        string logPath = Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log"));
        return File.ReadAllText(logPath);
    }
}
