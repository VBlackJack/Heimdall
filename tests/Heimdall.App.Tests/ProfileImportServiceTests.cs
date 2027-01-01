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
using System.Text.Json;
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Tests;

public sealed class ProfileImportServiceTests
{
    [Fact]
    public async Task ImportFromPathAsync_Rdp_UsesRichPreviewAndImportsSelection()
    {
        using var fixture = new ProfileImportFixture();
        var path = await fixture.WriteTextAsync("Workstation.rdp", "full address:s:rdp.example.com");

        var result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.True(result.HasChanges);
        Assert.Equal(1, result.ImportedCount);
        Assert.Single(servers);
        Assert.Equal("Workstation", servers[0].DisplayName);
        Assert.NotNull(fixture.Dialog.LastRdpImportViewModel);
        Assert.Equal("Import .rdp files", fixture.Dialog.LastRdpImportViewModel.DialogTitle);
    }

    // S-03, entry point family ".rdp files": a rogue .rdp file asking for drive and USB
    // redirection is a known phishing vector. Both arrive off, smart card redirection (needed for
    // smart card logon) stays, and the summary names the profile and the switches.
    [Fact]
    public async Task ImportFromPathAsync_Rdp_TurnsOffDriveAndUsbRedirection_KeepsSmartCards()
    {
        using var fixture = new ProfileImportFixture();
        var path = await fixture.WriteTextAsync(
            "Rogue.rdp",
            "full address:s:rdp.example.com\r\ndrivestoredirect:s:*\r\nredirectsmartcards:i:1\r\nusbdevicestoredirect:s:*\r\n");

        var result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.False(server.RdpRedirectDrives);
        Assert.False(server.RdpRedirectUsb);
        Assert.True(server.RdpRedirectSmartCards);
        Assert.Contains("Rogue: turned off Redirect drives, Redirect USB devices.", result.UserMessage, StringComparison.Ordinal);
        Assert.Single(fixture.Dialog.WarningCalls);
    }

    // S-02 and S-03, entry point family "JSON profile import": servers AND gateways of the file
    // cross the boundary. A key path on a share is dropped with its value named so the user can
    // re-enter it, and agent forwarding is turned off.
    [Fact]
    public async Task ImportFromPathAsync_Json_DropsShareKeyPathsOfServersAndGateways_AndSaysWhich()
    {
        using var fixture = new ProfileImportFixture();
        ProfileConfigDocument document = new()
        {
            Servers =
            [
                new ServerProfileDto
                {
                    Id = "json-unc",
                    DisplayName = "Roaming",
                    ConnectionType = "SSH",
                    RemoteServer = "ssh.example.com",
                    SshPort = 22,
                    SshKeyPath = @"\\fs\home$\u\.ssh\id_rsa",
                    SshAgentForwarding = true,
                    SshGatewayId = "gateway-unc"
                }
            ],
            Gateways =
            [
                new SshGatewayDto
                {
                    Id = "gateway-unc",
                    Name = "Bastion",
                    Host = "bastion.example.com",
                    Port = 22,
                    User = "ops",
                    KeyPath = @"\\attacker.example\share\bastion"
                }
            ]
        };
        var path = await fixture.WriteConfigDocumentAsync("servers-unc.json", document);

        var result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        SshGatewayDto gateway = Assert.Single((await fixture.ConfigManager.LoadSettingsAsync()).SshGateways);
        Assert.Null(server.SshKeyPath);
        Assert.False(server.SshAgentForwarding);
        Assert.Null(gateway.KeyPath);
        Assert.Contains(@"Roaming: SSH key pointed at a network share or a device and was cleared (\\fs\home$\u\.ssh\id_rsa).", result.UserMessage, StringComparison.Ordinal);
        Assert.Contains(@"Bastion: Key Path pointed at a network share or a device and was cleared (\\attacker.example\share\bastion).", result.UserMessage, StringComparison.Ordinal);
        Assert.Contains("Roaming: turned off SSH agent forwarding.", result.UserMessage, StringComparison.Ordinal);
        Assert.Single(fixture.Dialog.WarningCalls);
    }

    [Fact]
    public void ReadJsonConfigDocument_StripsNullServerAndGatewayEntries()
    {
        ProfileConfigDocument document = ProfileImportService.ReadJsonConfigDocument(
            "{\"servers\":[null],\"gateways\":[null]}");

        Assert.Empty(document.Servers);
        Assert.Empty(document.Gateways);
    }

    // A-37: the array form (schema 1) drops a null entry the same way the object form does.
    [Fact]
    public void ReadJsonConfigDocument_ArrayWithNullEntry_StripsItAndKeepsTheValidServer()
    {
        ProfileConfigDocument document = ProfileImportService.ReadJsonConfigDocument(
            "[null,{\"id\":\"array-valid\",\"displayName\":\"ArrayValid\"}]");

        ServerProfileDto server = Assert.Single(document.Servers);
        Assert.Equal("array-valid", server.Id);
        Assert.Empty(document.Gateways);
    }
    [Fact]
    public async Task ImportFromPathAsync_Json_CanonicalizesApprovedHostInPreviewAndCommit()
    {
        using var fixture = new ProfileImportFixture();
        const string rawHost = "  Server01.Example.COM ";
        ProfileConfigDocument document = new()
        {
            Servers =
            [
                new ServerProfileDto
                {
                    Id = "json-canonical-host",
                    DisplayName = "CanonicalHost",
                    ConnectionType = "SSH",
                    RemoteServer = rawHost,
                    SshPort = 22
                }
            ]
        };
        string path = await fixture.WriteConfigDocumentAsync("canonical-host.json", document);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.Equal(1, result.ImportedCount);
        ServerProfileDto stored = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.Equal(ImportedProfileValidator.CanonicalizeHost(rawHost), stored.RemoteServer);
    }

    [Fact]
    public async Task ImportFromPathAsync_LegacyMultimonProfile_KeepsMultiMonitorThroughTheDefensiveCopy()
    {
        using ProfileImportFixture fixture = new();

        // Written by hand rather than serialized: the point is the absence of the
        // "rdpResolutionMode" key, which is what a profile exported before that field existed looks
        // like, and which is exactly what the legacy migration keys on.
        string path = await fixture.WriteTextAsync(
            "legacy-multimon.json",
            """
            [
              {
                "id": "legacy-multimon",
                "displayName": "Legacy Multimon",
                "connectionType": "RDP",
                "remoteServer": "rdp.example.com",
                "rdpMultiMonitor": true
              }
            ]
            """);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.True(result.HasChanges);
        ServerProfileDto stored = Assert.Single(await fixture.ConfigManager.LoadServersAsync());

        // The defensive copy of a parsed candidate used to be a JSON round-trip. The presence flags
        // are not serialized, so the copy came back claiming the document had declared a resolution
        // mode. RdpResolutionProfileMigration.PrepareForSave then skipped the legacy migration and
        // rewrote RdpMultiMonitor from the default mode, so importing a multi-monitor profile
        // silently turned multi-monitor off.
        Assert.Equal(RdpResolutionMode.Multimon, stored.RdpResolutionMode);
        Assert.True(stored.RdpMultiMonitor);
    }

    // An import preserves the identifier its file carried - deliberately, so a profile keeps its
    // trust and its history across an export and a re-import. The palette's destination namespace
    // is the one place that must not be preservable.
    //
    // The palette mints "adhoc-rdp-<host>" for a destination typed by hand and keys that
    // destination's certificate approval on it. A profile importable into that namespace shared
    // the key: approving its certificate let a quick connect to the matching host connect without
    // a question. (The palette routes a row by provenance, not by this prefix; see
    // PaletteRoutingByProvenanceGuardTests.)
    [Theory]
    [InlineData("adhoc-rdp-prod.example")]
    [InlineData("adhoc-ssh-prod.example")]
    [InlineData("adhoc-anything-at-all")]
    public async Task ImportFromPathAsync_Json_RemintsAnIdentifierInTheQuickConnectNamespace(
        string reservedId)
    {
        using ProfileImportFixture fixture = new();
        string path = await fixture.WriteJsonAsync("servers.json",
        [
            new ServerProfileDto
            {
                Id = reservedId,
                DisplayName = "Lab",
                ConnectionType = "RDP",
                RemoteServer = "lab.example",
                RemotePort = 3389
            }
        ]);

        var result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);
        var servers = await fixture.ConfigManager.LoadServersAsync();

        Assert.True(result.HasChanges);
        var stored = Assert.Single(servers);

        // Imported, kept, usable - only its identifier changed.
        Assert.Equal("Lab", stored.DisplayName);
        Assert.NotEqual(reservedId, stored.Id);
        Assert.False(AdHocProfileIds.IsAdHoc(stored.Id));
    }

    // The shared session namespace is reserved the same way: a file carrying such an identifier
    // would otherwise stand in for a shared session, and the configuration manager refuses it as
    // an arrival, failing the whole import over one entry.
    [Theory]
    [InlineData("shared-teamfile1-0123456789abcdef")]
    [InlineData("shared-anything")]
    public async Task ImportFromPathAsync_Json_RemintsAnIdentifierInTheSharedSessionNamespace(
        string reservedId)
    {
        using ProfileImportFixture fixture = new();
        string path = await fixture.WriteJsonAsync("servers.json",
        [
            new ServerProfileDto
            {
                Id = reservedId,
                DisplayName = "Lab",
                ConnectionType = "RDP",
                RemoteServer = "lab.example",
                RemotePort = 3389
            }
        ]);

        var result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);
        var servers = await fixture.ConfigManager.LoadServersAsync();

        Assert.True(result.HasChanges);
        var stored = Assert.Single(servers);
        Assert.Equal("Lab", stored.DisplayName);
        Assert.False(SharedSessionIds.IsShared(stored.Id));
    }

    // The control that keeps the assertions above meaningful: an ordinary identifier IS preserved,
    // so the reminting measures the reservation and not a service that remints everything.
    [Fact]
    public async Task ImportFromPathAsync_Json_KeepsAnOrdinaryIdentifier()
    {
        using ProfileImportFixture fixture = new();
        string path = await fixture.WriteJsonAsync("servers.json",
        [
            new ServerProfileDto
            {
                Id = "not-adhoc-prod.example",
                DisplayName = "Lab",
                ConnectionType = "RDP",
                RemoteServer = "lab.example",
                RemotePort = 3389
            }
        ]);

        _ = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);
        var servers = await fixture.ConfigManager.LoadServersAsync();

        Assert.Equal("not-adhoc-prod.example", Assert.Single(servers).Id);
    }

    [Fact]
    public async Task ImportFromPathAsync_Json_UsesPreviewAndImportsSelection()
    {
        using var fixture = new ProfileImportFixture();
        var path = await fixture.WriteJsonAsync("servers.json",
        [
            new ServerProfileDto
            {
                Id = "json-import",
                DisplayName = "Json SSH",
                ConnectionType = "SSH",
                RemoteServer = "ssh.example.com",
                SshPort = 22
            }
        ]);

        var result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.True(result.HasChanges);
        Assert.Equal(1, result.ImportedCount);
        Assert.Single(servers);
        Assert.Equal("Json SSH", servers[0].DisplayName);
        Assert.NotNull(fixture.Dialog.LastRdpImportViewModel);
        Assert.Equal("Import profiles", fixture.Dialog.LastRdpImportViewModel.DialogTitle);
    }

    [Theory]
    [InlineData("rdp", "RDP")]
    [InlineData("ssh", "SSH")]
    [InlineData("sftp", "SFTP")]
    [InlineData("vnc", "VNC")]
    [InlineData("telnet", "Telnet")]
    [InlineData("ftp", "FTP")]
    [InlineData("citrix", "Citrix")]
    [InlineData("local", "Local")]
    [InlineData("winrm", "WINRM")]
    public async Task ImportFromPathAsync_Json_CanonicalizesConnectionTypeForDialog(
        string importedConnectionType,
        string expectedConnectionType)
    {
        using ProfileImportFixture fixture = new();
        string path = await fixture.WriteJsonAsync("servers.json",
        [
            new ServerProfileDto
            {
                Id = "json-import",
                DisplayName = "Imported",
                ConnectionType = importedConnectionType,
                RemoteServer = "host.example.com"
            }
        ]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.True(result.HasChanges);
        ServerProfileDto stored = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.Equal(expectedConnectionType, stored.ConnectionType);
    }

    [Fact]
    public async Task ImportFromPathAsync_JsonV2Envelope_PersistsGatewayAndKeepsReference()
    {
        using var fixture = new ProfileImportFixture();
        ProfileConfigDocument document = new()
        {
            Servers =
            [
                new ServerProfileDto
                {
                    Id = "json-v2-import",
                    DisplayName = "Json V2 SSH",
                    ConnectionType = "SSH",
                    RemoteServer = "ssh.example.com",
                    SshPort = 22,
                    SshGatewayId = "gateway-v2"
                }
            ],
            Gateways =
            [
                new SshGatewayDto
                {
                    Id = "gateway-v2",
                    Name = "Bastion",
                    Host = "bastion.example.com",
                    Port = 22,
                    User = "ops"
                }
            ]
        };
        var path = await fixture.WriteTextAsync(
            "servers-v2.json",
            JsonSerializer.Serialize(document, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            }));

        var result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        var settings = await fixture.ConfigManager.LoadSettingsAsync();
        Assert.True(result.HasChanges);
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal(1, result.GatewayCreatedCount);
        Assert.Equal(0, result.GatewayMergedCount);
        Assert.Equal(0, result.GatewayOrphanCount);
        ServerProfileDto server = Assert.Single(servers);
        Assert.Equal("Json V2 SSH", server.DisplayName);
        Assert.Equal("gateway-v2", server.SshGatewayId);
        SshGatewayDto gateway = Assert.Single(settings.SshGateways);
        Assert.Equal("gateway-v2", gateway.Id);
        Assert.Equal("bastion.example.com", gateway.Host);
        Assert.Contains("SSH gateways: 1 created, 0 merged, 0 orphan references.", Assert.Single(fixture.Dialog.InfoCalls).Message, StringComparison.Ordinal);
        Assert.Contains("Gateway passwords and key passphrases are not included", result.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportFromPathAsync_JsonV2Envelope_ReusesExistingGatewayByIdentityAndRemapsServer()
    {
        using var fixture = new ProfileImportFixture();
        AppSettings settings = await fixture.ConfigManager.LoadSettingsAsync();
        settings.SshGateways.Add(new SshGatewayDto
        {
            Id = "existing-gateway",
            Name = "Existing Bastion",
            Host = "bastion.example.com",
            Port = 22,
            User = "ops",
            KeyPath = @"C:\existing\id_ed25519"
        });
        await fixture.ConfigManager.SaveSettingsAsync(settings);
        ProfileConfigDocument document = new()
        {
            Servers =
            [
                new ServerProfileDto
                {
                    Id = "json-v2-merge",
                    DisplayName = "Json V2 Merge",
                    ConnectionType = "SSH",
                    RemoteServer = "ssh.example.com",
                    SshPort = 22,
                    SshGatewayId = "imported-gateway"
                }
            ],
            Gateways =
            [
                new SshGatewayDto
                {
                    Id = "imported-gateway",
                    Name = "Imported Bastion",
                    Host = "BASTION.example.com",
                    Port = 22,
                    User = "OPS",
                    KeyPath = @"C:\imported\id_ed25519"
                }
            ]
        };
        string path = await fixture.WriteConfigDocumentAsync("servers-v2-merge.json", document);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        AppSettings reloadedSettings = await fixture.ConfigManager.LoadSettingsAsync();
        Assert.True(result.HasChanges);
        Assert.Equal(0, result.GatewayCreatedCount);
        Assert.Equal(1, result.GatewayMergedCount);
        Assert.Equal(0, result.GatewayOrphanCount);
        Assert.Equal("existing-gateway", Assert.Single(servers).SshGatewayId);
        SshGatewayDto gateway = Assert.Single(reloadedSettings.SshGateways);
        Assert.Equal("existing-gateway", gateway.Id);
        Assert.Equal(@"C:\existing\id_ed25519", gateway.KeyPath);
        Assert.Contains("SSH gateways: 0 created, 1 merged, 0 orphan references.", result.UserMessage, StringComparison.Ordinal);
    }

    // BL-0095. The import took a settings snapshot, worked for a while - a whole server
    // inventory write sits in the middle - then wrote the WHOLE snapshot back. Everything
    // another surface had persisted meanwhile was erased. Since BL-0094 that includes a
    // gateway the user has just created from the Add menu, so the window destroys work
    // rather than merely losing an unsaved draft.
    [Fact]
    public async Task ImportFromPathAsync_KeepsAGatewayPersistedWhileTheImportWasWorking()
    {
        using var fixture = new ProfileImportFixture();
        var injected = false;
        fixture.AfterSettingsLoaded = () =>
        {
            if (injected)
            {
                return;
            }

            injected = true;
            fixture.ConfigManager
                .MergeSettingAsync(settings => settings.SshGateways.Add(new SshGatewayDto
                {
                    Id = "created-during-the-import",
                    Name = "Created meanwhile",
                    Host = "meanwhile.example.test",
                    Port = 22,
                    User = "ops"
                }))
                .GetAwaiter()
                .GetResult();
        };
        ProfileConfigDocument document = new()
        {
            Servers =
            [
                new ServerProfileDto
                {
                    Id = "json-v2-concurrent",
                    DisplayName = "Json V2 Concurrent",
                    ConnectionType = "SSH",
                    RemoteServer = "ssh.example.com",
                    SshPort = 22,
                    SshGatewayId = "imported-gateway"
                }
            ],
            Gateways =
            [
                new SshGatewayDto
                {
                    Id = "imported-gateway",
                    Name = "Imported Bastion",
                    Host = "bastion.example.com",
                    Port = 22,
                    User = "ops"
                }
            ]
        };
        string path = await fixture.WriteConfigDocumentAsync("servers-v2-concurrent.json", document);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.True(result.HasChanges);
        Assert.True(injected, "the concurrent write never ran, so this test measured nothing");
        AppSettings reloaded = await fixture.ConfigManager.LoadSettingsAsync();
        Assert.Contains(
            reloaded.SshGateways,
            gateway => string.Equals(gateway.Id, "created-during-the-import", StringComparison.Ordinal));
        Assert.Contains(
            reloaded.SshGateways,
            gateway => string.Equals(gateway.Name, "Imported Bastion", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ImportFromPathAsync_JsonLegacyGatewayReference_WarnsAboutOrphan()
    {
        using var fixture = new ProfileImportFixture();
        string path = await fixture.WriteJsonAsync("servers-v1-orphan.json",
        [
            new ServerProfileDto
            {
                Id = "json-v1-orphan",
                DisplayName = "Json V1 Orphan",
                ConnectionType = "SSH",
                RemoteServer = "ssh.example.com",
                SshPort = 22,
                SshGatewayId = "missing-gateway"
            }
        ]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.True(result.HasChanges);
        Assert.Equal(1, result.GatewayOrphanCount);
        Assert.Equal("missing-gateway", Assert.Single(servers).SshGatewayId);
        string warning = Assert.Single(fixture.Dialog.WarningCalls).Message;
        Assert.Contains("1 orphan reference", warning, StringComparison.Ordinal);
        Assert.Contains("recreate/reassign", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadJsonConfigDocument_V1Array_ReturnsSchemaOneServers()
    {
        string json = JsonSerializer.Serialize(new[]
        {
            new ServerProfileDto
            {
                Id = "v1-server",
                DisplayName = "V1 Server",
                RemoteServer = "v1.example.com"
            }
        });

        ProfileConfigDocument document = ProfileImportService.ReadJsonConfigDocument(json);

        Assert.Equal(1, document.SchemaVersion);
        Assert.Empty(document.Gateways);
        Assert.Equal("v1-server", Assert.Single(document.Servers).Id);
    }

    [Fact]
    public void ReadJsonConfigDocument_V2Envelope_ReturnsGatewaysWithoutSecrets()
    {
        const string json = """
            {
              "schemaVersion": 2,
              "servers": [
                {
                  "id": "v2-server",
                  "displayName": "V2 Server",
                  "remoteServer": "v2.example.com",
                  "sshGatewayId": "v2-gateway"
                }
              ],
              "gateways": [
                {
                  "id": "v2-gateway",
                  "name": "V2 Gateway",
                  "host": "bastion.example.com",
                  "port": 22,
                  "user": "ops",
                  "sshPasswordEncrypted": "secret",
                  "sshKeyPassphraseEncrypted": "key-secret"
                }
              ]
            }
            """;

        ProfileConfigDocument document = ProfileImportService.ReadJsonConfigDocument(json);

        Assert.Equal(ProfileConfigDocument.CurrentSchemaVersion, document.SchemaVersion);
        Assert.Equal("v2-server", Assert.Single(document.Servers).Id);
        SshGatewayDto gateway = Assert.Single(document.Gateways);
        Assert.Equal("v2-gateway", gateway.Id);
        Assert.Null(gateway.SshPasswordEncrypted);
        Assert.Null(gateway.SshKeyPassphraseEncrypted);
    }

    [Fact]
    public async Task ImportFromPathAsync_JsonOversized_ReturnsFailureBeforePreviewOrPersistence()
    {
        using ProfileImportFixture fixture = new(maxImportFileSizeBytes: 10);
        string path = await fixture.WriteTextAsync(
            "servers.json",
            "[{\"displayName\":\"Oversized\",\"remoteServer\":\"host.example\"}]");

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.True(result.IsFailure);
        Assert.Contains("Import file is too large", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("10 B", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(servers);
        Assert.Null(fixture.Dialog.LastRdpImportViewModel);
    }

    [Fact]
    public async Task ImportFromPathAsync_JsonOutOfRangePort_ShowsParseErrorAndDoesNotPersist()
    {
        using ProfileImportFixture fixture = new();
        string path = await fixture.WriteJsonAsync("servers.json",
        [
            new ServerProfileDto
            {
                Id = "bad-port",
                DisplayName = "Bad Port",
                ConnectionType = "SSH",
                RemoteServer = "ssh.example.com",
                SshPort = 70000
            }
        ]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        RdpImportRowViewModel row = Assert.Single(fixture.Dialog.LastRdpImportViewModel!.Rows);
        Assert.False(result.HasChanges);
        Assert.Empty(servers);
        Assert.True(row.HasParseError);
        Assert.False(row.IsSelected);
        Assert.Contains(nameof(ServerProfileDto.SshPort), row.ParseErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportFromPathAsync_JsonUnsupportedConnectionType_ShowsParseErrorAndDoesNotPersist()
    {
        using ProfileImportFixture fixture = new();
        string path = await fixture.WriteJsonAsync("servers.json",
        [
            new ServerProfileDto
            {
                Id = "bad-type",
                DisplayName = "Bad Type",
                ConnectionType = "garbage",
                RemoteServer = "host.example.com"
            }
        ]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        RdpImportRowViewModel row = Assert.Single(fixture.Dialog.LastRdpImportViewModel!.Rows);
        Assert.False(result.HasChanges);
        Assert.Empty(servers);
        Assert.True(row.HasParseError);
        Assert.False(row.IsSelected);
        Assert.Contains(nameof(ServerProfileDto.ConnectionType), row.ParseErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportFromPathAsync_JsonParseErrorSelected_DoesNotPersist()
    {
        using ProfileImportFixture fixture = new();
        fixture.Dialog.SelectParseErrorRows = true;
        string path = await fixture.WriteJsonAsync("servers.json",
        [
            new ServerProfileDto
            {
                Id = "hostile-selection",
                DisplayName = "Hostile Selection",
                ConnectionType = "SSH",
                RemoteServer = "ssh.example.com",
                SshPort = -1
            }
        ]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        RdpImportRowViewModel row = Assert.Single(fixture.Dialog.LastRdpImportViewModel!.Rows);
        Assert.False(result.HasChanges);
        Assert.Equal(1, result.SkippedCount);
        Assert.Empty(servers);
        Assert.True(row.HasParseError);
    }

    [Fact]
    public async Task ImportFromPathAsync_UnknownExtension_ReturnsFailure()
    {
        using var fixture = new ProfileImportFixture();
        var path = await fixture.WriteTextAsync("servers.txt", "ignored");

        var result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Contains(".txt", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(fixture.Dialog.LastRdpImportViewModel);
    }

    [Fact]
    public void SupportedConnectionTypes_MatchesProtocolHandlerKeys()
    {
        string[] expected =
        [
            "RDP",
            "SSH",
            "SFTP",
            "VNC",
            "TELNET",
            "FTP",
            "CITRIX",
            "LOCAL",
            "WINRM",
            "WEB"
        ];

        Assert.Same(ConnectionTypeCatalog.CanonicalTypes, ProfileImportService.SupportedConnectionTypes);
        Assert.Equal(expected.Length, ProfileImportService.SupportedConnectionTypes.Count);
        foreach (string connectionType in expected)
        {
            Assert.True(ProfileImportService.SupportedConnectionTypes.Contains(connectionType), connectionType);
        }
    }


    [Fact]
    public async Task ImportFromPathAsync_Json_AutoRename_UsesTheLocalizedSuffix()
    {
        using ProfileImportFixture fixture = new(locale: "fr");
        await fixture.ConfigManager.SaveServersAsync(
        [
            new ServerProfileDto
            {
                Id = "existing-profile",
                DisplayName = "Conflict",
                ConnectionType = "SSH",
                RemoteServer = "ssh.example.com",
                SshPort = 22
            }
        ]);

        string path = await fixture.WriteJsonAsync("servers.json",
        [
            new ServerProfileDto
            {
                Id = "incoming-profile",
                DisplayName = "Conflict",
                ConnectionType = "SSH",
                RemoteServer = "other.example.com",
                SshPort = 22
            }
        ]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.Equal(1, result.RenamedCount);
        var servers = await fixture.ConfigManager.LoadServersAsync();
        ServerProfileDto renamed = Assert.Single(
            servers,
            (ServerProfileDto server) => !string.Equals(server.Id, "existing-profile", StringComparison.Ordinal));

        // fr.json holds "{0} (Import\u00e9 {1})"; escaped here so this file stays ASCII exactly the
        // way the locale file writes it. The suffix is persisted in the DisplayName the user reads,
        // so an English literal compiled into the service printed "Conflict (Imported 2)" whatever
        // the active locale was.
        Assert.Equal("Conflict (Import\u00e9 2)", renamed.DisplayName);
    }

    [Fact]
    public async Task ImportFromPathAsync_Json_FileClaimingAConfirmedLookup_StillImportsUnconfirmed()
    {
        using var fixture = new ProfileImportFixture();
        string path = await fixture.WriteTextAsync(
            "crafted.json",
            """
            [
              {
                "id": "crafted-1",
                "displayName": "prod-db",
                "connectionType": "SSH",
                "remoteServer": "elsewhere.example.com",
                "sshPort": 22,
                "CredentialLookupConfirmed": true
              }
            ]
            """);

        _ = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.False(server.CredentialLookupConfirmed);
    }

    [Fact]
    public async Task ImportFromPathAsync_Rdp_ImportsUnconfirmed()
    {
        using var fixture = new ProfileImportFixture();
        string path = await fixture.WriteTextAsync("Workstation.rdp", "full address:s:rdp.example.com");

        _ = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.False(Assert.Single(await fixture.ConfigManager.LoadServersAsync()).CredentialLookupConfirmed);
    }

    [Theory]
    [InlineData(null, "1 saved password was cleared because the destination of a replaced profile changed.")]
    [InlineData("enc-ssh", "2 saved passwords were cleared because the destination of replaced profiles changed.")]
    public async Task ImportFromPathAsync_Rdp_ReplaceThatClearsPasswords_WarnsWithTheCount(
        string? sshPassword,
        string expected)
    {
        using var fixture = new ProfileImportFixture();
        string path = await fixture.SeedReplacedWorkstationAsync("old.example.com", sshPassword);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.Equal(1, result.ReplacedCount);
        Assert.Empty(fixture.Dialog.InfoCalls);
        (_, string message) = Assert.Single(fixture.Dialog.WarningCalls);
        Assert.Contains(expected, message, StringComparison.Ordinal);
        Assert.Equal(message, result.UserMessage);
    }

    [Fact]
    public async Task ImportFromPathAsync_Rdp_ReplaceThatClearsNothing_KeepsTheUsualMessage()
    {
        using var fixture = new ProfileImportFixture();
        string path = await fixture.SeedReplacedWorkstationAsync("new.example.com", sshPassword: null);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.Equal(1, result.ReplacedCount);
        Assert.Empty(fixture.Dialog.WarningCalls);
        (_, string message) = Assert.Single(fixture.Dialog.InfoCalls);
        Assert.Equal(ImportSummaryText.RdpFiles(fixture.Localizer, 0, 1, 0, 0, 0), message);
    }

    [Fact]
    public async Task ImportFromPathAsync_Json_ProviderOn_SummaryUsesTheSingularForOneSession()
    {
        using var fixture = new ProfileImportFixture();
        await fixture.ConfigManager.SaveSettingsAsync(new AppSettings { UseExternalCredentialProvider = true });
        string path = await fixture.WriteTextAsync(
            "lookup.json",
            """
            [
              { "id": "a", "displayName": "prod-db", "connectionType": "SSH", "remoteServer": "elsewhere.example.com", "sshPort": 22 }
            ]
            """);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.Equal(1, result.UnconfirmedLookupCount);
        Assert.Contains(
            "1 imported session will not use the credential provider until you confirm it.",
            result.UserMessage,
            StringComparison.Ordinal);
        Assert.DoesNotContain("1 imported sessions", result.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportFromPathAsync_Json_ProviderOn_SummaryUsesThePluralForSeveralSessions()
    {
        using var fixture = new ProfileImportFixture();
        await fixture.ConfigManager.SaveSettingsAsync(new AppSettings { UseExternalCredentialProvider = true });
        string path = await fixture.WriteTextAsync(
            "lookup-two.json",
            """
            [
              { "id": "a", "displayName": "prod-db", "connectionType": "SSH", "remoteServer": "one.example.com", "sshPort": 22 },
              { "id": "b", "displayName": "prod-web", "connectionType": "SSH", "remoteServer": "two.example.com", "sshPort": 22 }
            ]
            """);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.Equal(2, result.UnconfirmedLookupCount);
        Assert.Contains(
            "2 imported sessions will not use the credential provider until you confirm them.",
            result.UserMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportFromPathAsync_Json_ProviderOff_SummaryHasNoHostLookupLine()
    {
        using var fixture = new ProfileImportFixture();
        await fixture.ConfigManager.SaveSettingsAsync(new AppSettings { UseExternalCredentialProvider = false });
        string path = await fixture.WriteTextAsync("lookup.json", TwoSessionsJson);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.Equal(0, result.UnconfirmedLookupCount);
        Assert.DoesNotContain("credential provider", result.UserMessage, StringComparison.Ordinal);
    }

    // One session named after another machine than its host, one named after its own host.
    private const string TwoSessionsJson =
        """
        [
          { "id": "a", "displayName": "prod-db", "connectionType": "SSH", "remoteServer": "elsewhere.example.com", "sshPort": 22 },
          { "id": "b", "displayName": "same.example.com", "connectionType": "SSH", "remoteServer": "same.example.com", "sshPort": 22 }
        ]
        """;

    // A JSON export strips every secret. A Replace with the same destination must keep the
    // ones saved here, and the agent key choice with them.
    [Fact]
    public async Task ImportFromPathAsync_Json_ReplaceSameDestination_KeepsSavedSecrets()
    {
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        await fixture.ConfigManager.SaveServersAsync([SavedSshProfile()]);
        ServerProfileDto edited = ExportedSshProfile();
        edited.Tags = "edited";
        string path = await fixture.WriteExportAsync("replace.json", [edited]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.Equal("edited", server.Tags);
        Assert.Equal("enc-ssh", server.SshPasswordEncrypted);
        Assert.Equal("enc-key", server.SshKeyPassphraseEncrypted);
        Assert.Equal("enc-proxy", server.SshProxyPasswordEncrypted);
        Assert.Equal("enc-rdp", server.RdpPasswordEncrypted);
        Assert.Equal("enc-winrm", server.WinRmPasswordEncrypted);
        Assert.Equal("enc-ftp", server.FtpPasswordEncrypted);
        Assert.Equal("enc-telnet", server.TelnetPasswordEncrypted);
        Assert.Equal("enc-web", server.WebPasswordEncrypted);
        Assert.Equal("enc-vnc", server.VncPassword);
        Assert.Equal(SavedSshProfile().SshAgentKeyFingerprint, server.SshAgentKeyFingerprint);
        Assert.False(server.UsesLegacySshCredentialMapping);
        Assert.Equal(0, result.PasswordsClearedCount);
        Assert.Empty(fixture.Dialog.WarningCalls);
    }

    [Fact]
    public async Task ImportFromPathAsync_Json_ReplaceChangedHost_ClearsSecretsAndSaysSo()
    {
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        await fixture.ConfigManager.SaveServersAsync([SavedSshProfile()]);
        ServerProfileDto edited = ExportedSshProfile();
        edited.RemoteServer = "other.example.com";
        string path = await fixture.WriteExportAsync("replace.json", [edited]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.Null(server.SshPasswordEncrypted);
        Assert.Null(server.RdpPasswordEncrypted);
        Assert.Null(server.VncPassword);
        Assert.Null(server.SshAgentKeyFingerprint);

        // The key file and the proxy did not change, so their secrets stay.
        Assert.Equal("enc-key", server.SshKeyPassphraseEncrypted);
        Assert.Equal("enc-proxy", server.SshProxyPasswordEncrypted);
        Assert.Equal(7, result.PasswordsClearedCount);
        Assert.Empty(fixture.Dialog.InfoCalls);
        (_, string message) = Assert.Single(fixture.Dialog.WarningCalls);
        Assert.Contains("7 saved passwords were cleared", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportFromPathAsync_Json_ReplaceChangedKeyAndProxy_ClearsOnlyTheirSecrets()
    {
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        await fixture.ConfigManager.SaveServersAsync([SavedSshProfile()]);
        ServerProfileDto edited = ExportedSshProfile();
        edited.SshKeyPath = @"C:\keys\other";
        edited.SshProxyHost = "otherproxy.example.com";
        string path = await fixture.WriteExportAsync("replace.json", [edited]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.Equal("enc-ssh", server.SshPasswordEncrypted);
        Assert.True(string.IsNullOrEmpty(server.SshKeyPassphraseEncrypted));
        Assert.Null(server.SshProxyPasswordEncrypted);
        Assert.False(server.UsesLegacySshCredentialMapping);
        Assert.Equal(2, result.PasswordsClearedCount);
    }

    // The gateway identifier in the file is only final after reconciliation: the same one can
    // end up naming a new gateway on another host.
    [Fact]
    public async Task ImportFromPathAsync_Json_ReplaceWithRemappedGateway_ClearsSecretsAndSaysSo()
    {
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        await fixture.ConfigManager.SaveSettingsAsync(new AppSettings
        {
            SshGateways =
            [
                new SshGatewayDto { Id = "gw", Name = "Bastion", Host = "bastion.example.com", Port = 22, User = "ops" }
            ]
        });
        ServerProfileDto saved = SavedSshProfile();
        saved.SshGatewayId = "gw";
        await fixture.ConfigManager.SaveServersAsync([saved]);
        ServerProfileDto edited = ExportedSshProfile();
        edited.SshGatewayId = "gw";
        string path = await fixture.WriteConfigDocumentAsync(
            "replace.json",
            new ProfileConfigDocument
            {
                Servers = [edited],
                Gateways =
                [
                    new SshGatewayDto { Id = "gw", Name = "Other", Host = "other.example.com", Port = 22, User = "ops" }
                ]
            });

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.NotEqual("gw", server.SshGatewayId);
        Assert.Null(server.SshPasswordEncrypted);
        Assert.Equal(1, result.GatewayCreatedCount);
        Assert.Equal(7, result.PasswordsClearedCount);
        Assert.Contains("7 saved passwords were cleared", result.UserMessage, StringComparison.Ordinal);
    }

    // A folder can supply the login: moving the profile to another one changes the account
    // the saved password would be sent with.
    [Fact]
    public async Task ImportFromPathAsync_Json_ReplaceMovedToFolderWithAnotherLogin_ClearsThePassword()
    {
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        await fixture.ConfigManager.SaveSettingsAsync(new AppSettings
        {
            GroupDefaults = new Dictionary<string, GroupDefaultsDto>
            {
                ["A"] = new GroupDefaultsDto { SshUsername = "alpha" },
                ["B"] = new GroupDefaultsDto { SshUsername = "beta" }
            }
        });
        await fixture.ConfigManager.SaveServersAsync(
        [
            new ServerProfileDto
            {
                Id = "s", DisplayName = "S", ConnectionType = "SSH", RemoteServer = "ssh.example.com",
                SshPort = 22, Group = "A", SshPasswordEncrypted = "enc-ssh"
            }
        ]);
        string path = await fixture.WriteExportAsync(
            "replace.json",
            [
                new ServerProfileDto
                {
                    Id = "s", DisplayName = "S", ConnectionType = "SSH", RemoteServer = "ssh.example.com",
                    SshPort = 22, Group = "B"
                }
            ]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        Assert.Null(Assert.Single(await fixture.ConfigManager.LoadServersAsync()).SshPasswordEncrypted);
        Assert.Equal(1, result.PasswordsClearedCount);
    }

    [Fact]
    public async Task ImportFromPathAsync_Json_ReplaceTheSameProfileTwice_KeepsSavedSecrets()
    {
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        await fixture.ConfigManager.SaveServersAsync([SavedSshProfile()]);
        string path = await fixture.WriteExportAsync("replace.json", [ExportedSshProfile(), ExportedSshProfile()]);

        await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.Equal("enc-ssh", server.SshPasswordEncrypted);
    }

    // A block copied by hand keeps its id: the preview shows no conflict, so no row may be lost.
    [Fact]
    public async Task ImportFromPathAsync_Json_TwoEntriesWithOneIdAndTwoNames_ImportsBoth()
    {
        using var fixture = new ProfileImportFixture();
        string path = await fixture.WriteJsonAsync("copied.json",
        [
            new ServerProfileDto { Id = "copied", DisplayName = "One", ConnectionType = "SSH", RemoteServer = "one.example.com" },
            new ServerProfileDto { Id = "copied", DisplayName = "Two", ConnectionType = "SSH", RemoteServer = "two.example.com" }
        ]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        List<ServerProfileDto> servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.Equal(2, result.ImportedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.Equal(["One", "Two"], servers.Select(server => server.DisplayName));
        Assert.Equal(2, servers.Select(server => server.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportFromPathAsync_Json_ReplaceAll_NeverReplacesARowOfTheSameFile(bool alreadySaved)
    {
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        if (alreadySaved)
        {
            await fixture.ConfigManager.SaveServersAsync(
                [new ServerProfileDto { Id = "saved", DisplayName = "SRV01", ConnectionType = "SSH", RemoteServer = "old.example.com" }]);
        }

        string path = await fixture.WriteJsonAsync("same-name.json",
        [
            new ServerProfileDto { Id = "first", DisplayName = "SRV01", ConnectionType = "SSH", RemoteServer = "ssh.example.com" },
            new ServerProfileDto { Id = "second", DisplayName = "SRV01", ConnectionType = "RDP", RemoteServer = "rdp.example.com" }
        ]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        List<ServerProfileDto> servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.Equal(["ssh.example.com", "rdp.example.com"], servers.Select(server => server.RemoteServer));
        Assert.Equal(2, servers.Select(server => server.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(alreadySaved ? 1 : 0, result.ReplacedCount);
        Assert.Equal(alreadySaved ? 1 : 2, result.ImportedCount);
    }

    // A password-only profile saved without a passphrase field must not be read as a legacy one
    // once it gains a key file: the login password would be tried as the key passphrase.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportFromPathAsync_Json_ReplaceThatAddsAKey_KeepsThePasswordAsALoginPassword(
        bool keyFromFolder)
    {
        const string keyPath = @"C:\keys\added";
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        await fixture.ConfigManager.SaveSettingsAsync(new AppSettings
        {
            GroupDefaults = new Dictionary<string, GroupDefaultsDto>
            {
                ["Keys"] = new GroupDefaultsDto { SshKeyPath = keyPath }
            }
        });
        ServerProfileDto saved = new()
        {
            Id = "s",
            DisplayName = "S",
            ConnectionType = "SSH",
            RemoteServer = "ssh.example.com",
            SshPort = 22,
            SshPasswordEncrypted = "enc-ssh"
        };
        await fixture.ConfigManager.SaveServersAsync([saved]);
        Assert.False(Assert.Single(await fixture.ConfigManager.LoadServersAsync()).HasSshKeyPassphraseEncryptedField);
        ServerProfileDto edited = new()
        {
            Id = "s",
            DisplayName = "S",
            ConnectionType = "SSH",
            RemoteServer = "ssh.example.com",
            SshPort = 22,
            Group = keyFromFolder ? "Keys" : null,
            SshKeyPath = keyFromFolder ? null : keyPath
        };
        string path = await fixture.WriteExportAsync("replace.json", [edited]);

        await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        GroupDefaultsDto.ApplyInherited(server, (await fixture.ConfigManager.LoadSettingsAsync()).GroupDefaults);
        Assert.Equal(keyPath, server.SshKeyPath);
        Assert.Equal("enc-ssh", server.SshPasswordEncrypted);
        Assert.False(server.UsesLegacySshCredentialMapping);
    }

    // The saved route led nowhere on this computer, so the file alone decides which host it is.
    [Fact]
    public async Task ImportFromPathAsync_Json_ReplaceThatDefinesAMissingGateway_ClearsThePassword()
    {
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        ServerProfileDto saved = SavedSshProfile();
        saved.SshGatewayId = "gw";
        await fixture.ConfigManager.SaveServersAsync([saved]);
        ServerProfileDto edited = ExportedSshProfile();
        edited.SshGatewayId = "gw";
        string path = await fixture.WriteConfigDocumentAsync(
            "replace.json",
            new ProfileConfigDocument
            {
                Servers = [edited],
                Gateways =
                [
                    new SshGatewayDto { Id = "gw", Name = "Other", Host = "other.example.com", Port = 22, User = "ops" }
                ]
            });

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.Equal("gw", server.SshGatewayId);
        Assert.Null(server.SshPasswordEncrypted);
        Assert.Equal(7, result.PasswordsClearedCount);
    }

    [Fact]
    public async Task ImportFromPathAsync_Json_ReplaceChangedCitrixApp_DoesNotCallTheCommandAPassword()
    {
        using var fixture = new ProfileImportFixture();
        fixture.Dialog.ConflictResolution = RdpConflictResolution.Replace;
        ServerProfileDto saved = CitrixProfile("Payroll");
        saved.CitrixLaunchCommandLine = "enc-launch";
        await fixture.ConfigManager.SaveServersAsync([saved]);
        string path = await fixture.WriteExportAsync("replace.json", [CitrixProfile("Accounting")]);

        ProfileImportResult result = await fixture.Service.ImportFromPathAsync(path, CancellationToken.None);

        ServerProfileDto server = Assert.Single(await fixture.ConfigManager.LoadServersAsync());
        Assert.True(string.IsNullOrEmpty(server.CitrixLaunchCommandLine));
        Assert.Equal(0, result.PasswordsClearedCount);
        Assert.Empty(fixture.Dialog.InfoCalls);
        (_, string message) = Assert.Single(fixture.Dialog.WarningCalls);
        Assert.Contains("1 saved Citrix launch command was removed", message, StringComparison.Ordinal);
    }

    private static ServerProfileDto CitrixProfile(string appName) => new()
    {
        Id = "ctx-1",
        DisplayName = "App",
        ConnectionType = "Citrix",
        CitrixStoreFrontUrl = "https://store.example.com",
        CitrixAppName = appName
    };

    private static ServerProfileDto ExportedSshProfile() => new()
    {
        Id = "ssh-1",
        DisplayName = "Box",
        ConnectionType = "SSH",
        RemoteServer = "ssh.example.com",
        SshPort = 22,
        SshUsername = "ops",
        SshKeyPath = @"C:\keys\id",
        SshProxyType = SshProxyType.Socks5,
        SshProxyHost = "proxy.example.com",
        SshProxyPort = 1080,
        SshProxyUsername = "proxyuser"
    };

    private static ServerProfileDto SavedSshProfile()
    {
        ServerProfileDto profile = ExportedSshProfile();
        profile.SshPasswordEncrypted = "enc-ssh";
        profile.SshKeyPassphraseEncrypted = "enc-key";
        profile.SshProxyPasswordEncrypted = "enc-proxy";
        profile.RdpPasswordEncrypted = "enc-rdp";
        profile.WinRmPasswordEncrypted = "enc-winrm";
        profile.FtpPasswordEncrypted = "enc-ftp";
        profile.TelnetPasswordEncrypted = "enc-telnet";
        profile.WebPasswordEncrypted = "enc-web";
        profile.VncPassword = "enc-vnc";
        profile.SshAgentKeyFingerprint = "SHA256:" + new string('a', 43);
        return profile;
    }

    private sealed class ProfileImportFixture : IDisposable
    {
        public string RootPath { get; } = Path.Combine(Path.GetTempPath(), "heimdall-profile-import-tests", Guid.NewGuid().ToString("N"));

        public ConfigManager ConfigManager { get; }

        public TestDialogService Dialog { get; } = new();

        public LocalizationManager Localizer { get; }

        public ProfileImportService Service { get; }

        /// <summary>
        /// Runs when the service takes its settings snapshot, so a test can persist through
        /// another surface exactly while the import holds one.
        /// </summary>
        public Action? AfterSettingsLoaded { get; set; }

        public ProfileImportFixture(
            long maxImportFileSizeBytes = AppConstants.MaxImportFileSizeBytes,
            string locale = "en")
        {
            Directory.CreateDirectory(RootPath);
            ConfigManager = new ConfigManager(RootPath);
            LocalizationManager localizer = CreateLocalizerAsync(locale).GetAwaiter().GetResult();
            Localizer = localizer;
            RdpImportService rdpImport = new(ConfigManager, localizer);
            InterceptingConfigManager intercepted = new(ConfigManager)
            {
                AfterLoadSettings = () => AfterSettingsLoaded?.Invoke()
            };
            Service = new ProfileImportService(intercepted, localizer, Dialog, rdpImport, maxImportFileSizeBytes);
        }

        public async Task<string> WriteTextAsync(string fileName, string content)
        {
            var path = Path.Combine(RootPath, fileName);
            await File.WriteAllTextAsync(path, content);
            return path;
        }

        public async Task<string> SeedReplacedWorkstationAsync(string savedHost, string? sshPassword)
        {
            await ConfigManager.SaveServersAsync(
            [
                new ServerProfileDto
                {
                    Id = "keep-me",
                    DisplayName = "Workstation",
                    ConnectionType = "RDP",
                    RemoteServer = savedHost,
                    RemotePort = 3389,
                    RdpPasswordEncrypted = "enc-rdp",
                    SshPasswordEncrypted = sshPassword
                }
            ]);
            Dialog.ConflictResolution = RdpConflictResolution.Replace;
            return await WriteTextAsync("Workstation.rdp", "full address:s:new.example.com");
        }

        public async Task<string> WriteJsonAsync(string fileName, IReadOnlyList<ServerProfileDto> servers)
        {
            var path = Path.Combine(RootPath, fileName);
            var json = JsonSerializer.Serialize(servers, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(path, json);
            return path;
        }

        public Task<string> WriteConfigDocumentAsync(string fileName, ProfileConfigDocument document)
        {
            return WriteTextAsync(
                fileName,
                JsonSerializer.Serialize(document, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    WriteIndented = true
                }));
        }

        /// <summary>Writes the profiles as the export does: a null field is left out.</summary>
        public Task<string> WriteExportAsync(string fileName, IReadOnlyList<ServerProfileDto> servers)
        {
            return WriteTextAsync(
                fileName,
                JsonSerializer.Serialize(servers, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                }));
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootPath))
                {
                    Directory.Delete(RootPath, recursive: true);
                }
            }
            catch
            {
            }
        }

        private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
        {
            var manager = new LocalizationManager();
            await manager.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
            return manager;
        }
    }

    private sealed class TestDialogService : IDialogService
    {
        public RdpImportDialogViewModel? LastRdpImportViewModel { get; private set; }

        public bool SelectParseErrorRows { get; set; }

        /// <summary>The answer given to every name conflict.</summary>
        public RdpConflictResolution ConflictResolution { get; set; } = RdpConflictResolution.AutoRename;

        public List<(string Title, string Message)> InfoCalls { get; } = [];

        public List<(string Title, string Message)> WarningCalls { get; } = [];

        public Task<bool> ShowConfirmAsync(string title, string message, string severity = "info")
            => Task.FromResult(true);

        public Task<bool?> ShowSaveDiscardCancelAsync(string title, string message)
            => Task.FromResult<bool?>(null);

        public Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null)
            => Task.FromResult<string?>(null);

        public Task<string?> ShowPasswordInputAsync(string title, string prompt, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);

        public Task<ServerDialogResult?> ShowServerDialogAsync(ServerDialogViewModel? editVm = null)
            => Task.FromResult<ServerDialogResult?>(null);

        public Task<GatewayDialogResult?> ShowGatewayDialogAsync(GatewayDialogViewModel? editVm = null)
            => Task.FromResult<GatewayDialogResult?>(null);

        public Task<ScheduledTaskDialogResult?> ShowScheduledTaskDialogAsync(ScheduledTaskDialogViewModel? editVm = null)
            => Task.FromResult<ScheduledTaskDialogResult?>(null);

        public Task ShowPinDialogAsync(PinDialogViewModel viewModel)
            => Task.CompletedTask;

        public Task<PinSetupResult?> ShowPinSetupDialogAsync(PinSetupDialogViewModel viewModel)
            => Task.FromResult<PinSetupResult?>(null);

        public Task<SnapshotRestoreDialogResult?> ShowSnapshotRestoreDialogAsync(SnapshotRestoreDialogViewModel viewModel)
            => Task.FromResult<SnapshotRestoreDialogResult?>(null);

        public Task<RdpImportSelection?> ShowRdpImportDialogAsync(RdpImportDialogViewModel viewModel)
        {
            LastRdpImportViewModel = viewModel;
            return Task.FromResult<RdpImportSelection?>(new RdpImportSelection
            {
                Entries =
                [
                    .. viewModel.Rows.Select(row => new RdpImportSelectionEntry
                    {
                        SourceFilePath = row.SourceFilePath,
                        IsSelected = SelectParseErrorRows || !row.HasParseError,
                        ConflictResolution = row.HasNameConflict
                            ? ConflictResolution
                            : RdpConflictResolution.Skip
                    })
                ]
            });
        }

        public Task<ImportOutcome?> ShowImportOpenSshConfigAsync(OpenSshParseResult parseResult)
            => Task.FromResult<ImportOutcome?>(null);

        public Task<ImportOutcome?> ShowImportPuttySessionsAsync(PuttySessionParseResult parseResult)
            => Task.FromResult<ImportOutcome?>(null);

        public Task<KnownHostsImportOutcome?> ShowImportKnownHostsAsync(KnownHostsImportPreview preview)
            => Task.FromResult<KnownHostsImportOutcome?>(null);

        public Task ShowTrustedHostKeyDetailsAsync(TrustedHostKeyDetailsDialogViewModel viewModel)
            => Task.CompletedTask;

        public Task<ImportKnownHostsConflictResolution?> ShowImportKnownHostsConflictAsync(
            ImportKnownHostsConflictDialogViewModel viewModel)
            => Task.FromResult<ImportKnownHostsConflictResolution?>(null);

        public Task<CommandLibraryPickerResult?> ShowCommandLibraryPickerAsync(
            CommandLibraryPickerDialogViewModel viewModel,
            AutoPrefillContext? prefillContext = null,
            string? existingActionId = null,
            IReadOnlyDictionary<string, string>? existingValues = null)
            => Task.FromResult<CommandLibraryPickerResult?>(null);

        public Task<int?> ShowBulkEditPortAsync(int count, int? initialPort, CancellationToken cancellationToken)
            => Task.FromResult<int?>(null);

        public Task<string?> ShowBulkEditUsernameAsync(int count, string? initialUsername, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);

        public Task<string?> ShowBulkEditPasswordAsync(int count, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);

        public void ShowError(string title, string message)
        {
        }

        public void ShowInfo(string title, string message)
        {
            InfoCalls.Add((title, message));
        }

        public void ShowWarning(string title, string message)
        {
            WarningCalls.Add((title, message));
        }
    }
}
