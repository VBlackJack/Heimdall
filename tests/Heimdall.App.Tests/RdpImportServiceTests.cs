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
using System.Reflection;
using System.Text.Json;
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Rdp;

namespace Heimdall.App.Tests;

public sealed class RdpImportServiceTests
{
    [Fact]
    public async Task PreviewAsync_MissingFile_IsReported()
    {
        using var fixture = new RdpImportFixture();
        var preview = await fixture.Service.PreviewAsync([Path.Combine(fixture.RootPath, "missing.rdp")], CancellationToken.None);

        Assert.Single(preview.FilesNotFound);
        Assert.Empty(preview.Entries);
    }

    [Fact]
    public async Task PreviewAsync_NonFilePath_IsReported()
    {
        using var fixture = new RdpImportFixture();
        var directoryPath = Path.Combine(fixture.RootPath, "folder.rdp");
        Directory.CreateDirectory(directoryPath);

        var preview = await fixture.Service.PreviewAsync([directoryPath], CancellationToken.None);

        Assert.Single(preview.FilesNotFound);
        Assert.Empty(preview.FilesUnreadable);
        Assert.Empty(preview.Entries);
    }

    [Fact]
    public async Task PreviewAsync_DerivesNameFromFilename()
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync("Workstation01.rdp", "full address:s:rdp.example.com:3390");

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        Assert.Equal("Workstation01", preview.Entries[0].ProposedName);
        Assert.Equal("rdp.example.com", preview.Entries[0].Candidate.RemoteServer);
        Assert.Equal(3390, preview.Entries[0].Candidate.RemotePort);
    }

    [Fact]
    public async Task PreviewAsync_GenericFilename_FallsBackToAlternateAddress()
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync(
            "default.rdp",
            """
            alternate full address:s:jump-host
            full address:s:rdp.example.com
            """
        );

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        Assert.Equal("jump-host", preview.Entries[0].ProposedName);
    }

    [Fact]
    public async Task PreviewAsync_DetectsExistingConflict()
    {
        using var fixture = new RdpImportFixture();
        await fixture.SaveServersAsync(new ServerProfileDto { Id = Guid.NewGuid().ToString(), DisplayName = "Server01", ConnectionType = "RDP", RemoteServer = "old" });
        var path = await fixture.WriteRdpAsync("Server01.rdp", "full address:s:new.example.com");

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        Assert.True(preview.Entries[0].HasNameConflict);
        Assert.Equal("Server01", preview.Entries[0].ConflictingExistingName);
    }

    [Fact]
    public async Task PreviewAsync_DetectsBatchConflict()
    {
        using var fixture = new RdpImportFixture();
        var first = await fixture.WriteRdpAsync("default.rdp", "alternate full address:s:dup.example.com\nfull address:s:a.example.com");
        var second = await fixture.WriteRdpAsync("connection.rdp", "alternate full address:s:dup.example.com\nfull address:s:b.example.com");

        var preview = await fixture.Service.PreviewAsync([first, second], CancellationToken.None);

        Assert.All(preview.Entries, entry => Assert.True(entry.HasNameConflict));
    }

    [Fact]
    public async Task PreviewAsync_PasswordBlob_IsSurfacedWithoutImportingIt()
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync(
            "Blob.rdp",
            """
            full address:s:blob.example.com
            password 51:b:abcdef
            """
        );

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        Assert.True(preview.Entries[0].HasPasswordBlob);
        Assert.Null(preview.Entries[0].Candidate.RdpPasswordEncrypted);
    }

    [Fact]
    public async Task PreviewAsync_InvalidAddress_YieldsParseError()
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync("Broken.rdp", "username:s:demo");

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        Assert.True(preview.Entries[0].HasParseError);
        Assert.False(preview.Entries[0].Candidate.RemoteServer.Length > 0);
    }

    [Fact]
    public async Task PreviewAsync_MapsKnownRdpFields()
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync(
            "Mapped.rdp",
            """
            full address:s:rdp.example.com:3391
            username:s:demo
            redirectclipboard:i:0
            redirectprinters:i:1
            redirectsmartcards:i:1
            drivestoredirect:s:*
            use multimon:i:1
            session bpp:i:24
            authentication level:i:2
            enablecredsspsupport:i:1
            gatewayhostname:s:rdgw.example.com
            gatewayusagemethod:i:1
            audiomode:i:1
            """
        );

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        var candidate = preview.Entries[0].Candidate;

        Assert.Equal("demo", candidate.RdpUsername);
        Assert.False(candidate.RdpRedirectClipboard);
        Assert.True(candidate.RdpRedirectPrinters);
        Assert.True(candidate.RdpRedirectSmartCards);
        // Mapped from the file, then turned off at the import boundary (S-03).
        Assert.False(candidate.RdpRedirectDrives);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectDrives), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.True(candidate.RdpMultiMonitor);
        Assert.Equal(24, candidate.RdpColorDepth);
        Assert.True(candidate.RdpNla);
        Assert.False(candidate.RdpStrictServerAuthentication);
        Assert.Equal("rdgw.example.com", candidate.RdpGateway);
        Assert.Equal(2, candidate.RdpAudioMode);
    }

    // What the Remote Desktop client writes when it saves a file: redirectdrives:i: and never
    // drivestoredirect, the domain as its own key, and the switches below. The import read the
    // newer drive key alone and no domain, so a client-saved file lost its drives and its logon
    // domain on the way in, with the file's keys counted as "unknown".
    [Fact]
    public async Task PreviewAsync_MapsTheKeysAClientSavedFileCarries()
    {
        using RdpImportFixture fixture = new RdpImportFixture();
        string path = await fixture.WriteRdpAsync(
            "Saved.rdp",
            """
            full address:s:rdp.example.com
            username:s:demo
            domain:s:CORP
            redirectdrives:i:1
            redirectcomports:i:1
            audiocapturemode:i:1
            administrative session:i:1
            compression:i:0
            bitmapcachepersistenable:i:0
            autoreconnection enabled:i:0
            usbdevicestoredirect:s:*
            camerastoredirect:s:*
            dynamic resolution:i:0
            """
        );

        RdpImportPreview preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        RdpImportPreviewEntry entry = preview.Entries[0];
        ServerProfileDto candidate = entry.Candidate;

        Assert.Equal("CORP", candidate.RdpDomain);
        // Mapped from the file, then turned off at the import boundary (S-03).
        Assert.False(candidate.RdpRedirectDrives);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectDrives), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.False(candidate.RdpRedirectComPorts);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectComPorts), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.False(candidate.RdpAudioCapture);
        Assert.Contains(nameof(ServerProfileDto.RdpAudioCapture), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.True(candidate.RdpAdminMode);
        Assert.False(candidate.RdpCompression);
        Assert.False(candidate.RdpBitmapCaching);
        Assert.False(candidate.RdpAutoReconnect);
        Assert.False(candidate.RdpRedirectUsb);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectUsb), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.False(candidate.RdpRedirectWebcam);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectWebcam), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.False(candidate.RdpDynamicResolution);
        Assert.False(candidate.RdpUseGlobalDefaults);
        Assert.Equal(0, entry.UnknownKeyCount);
        Assert.DoesNotContain("drivestoredirect", entry.SkippedMappings);
    }

    // The precedence the client applies, measured in its own editor: the newer key wins over the
    // switch when it names drives, an empty list defers to the switch, and neither key means the
    // file said nothing.
    [Theory]
    [InlineData(null, "*", true)]
    [InlineData(false, "*", true)]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]
    [InlineData(true, "", true)]
    [InlineData(null, "", false)]
    [InlineData(null, null, null)]
    public void ResolveDriveRedirection_FollowsTheClientsPrecedence(
        bool? redirectDrives,
        string? drivesToRedirect,
        bool? expected)
    {
        Assert.Equal(expected, RdpImportService.ResolveDriveRedirection(redirectDrives, drivesToRedirect));
    }

    // Round trip through the generator: a profile exported by Heimdall and imported back keeps
    // every field the .rdp format can carry. The generator and the parser are two sides of one
    // format, and this is the only place they are measured against each other.
    [Fact]
    public async Task PreviewAsync_ReadsBackWhatTheGeneratorWrites()
    {
        using RdpImportFixture fixture = new RdpImportFixture();
        string content = RdpFileGenerator.Generate(new RdpFileOptions
        {
            Host = "rdp.example.com",
            Port = 3390,
            Username = "demo",
            Domain = "CORP",
            AdminMode = true,
            Redirections = new RdpRedirectionOptions
            {
                Clipboard = false,
                Drives = true,
                Printers = true,
                ComPorts = true,
                SmartCards = true,
                Usb = true,
                Webcam = true,
                AudioCapture = true,
                AudioMode = 2,
                DynamicResolution = true,
                Nla = true,
                StrictServerAuthentication = true,
                BitmapCaching = false,
                Compression = false,
                AutoReconnect = false
            }
        });
        string path = await fixture.WriteRdpAsync("Generated.rdp", content);

        RdpImportPreview preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        RdpImportPreviewEntry entry = preview.Entries[0];
        ServerProfileDto candidate = entry.Candidate;

        Assert.False(entry.HasParseError);
        Assert.Equal("rdp.example.com", candidate.RemoteServer);
        Assert.Equal(3390, candidate.RemotePort);
        Assert.Equal("demo", candidate.RdpUsername);
        Assert.Equal("CORP", candidate.RdpDomain);
        Assert.True(candidate.RdpAdminMode);
        Assert.False(candidate.RdpRedirectClipboard);
        // Mapped from the file, then turned off at the import boundary (S-03).
        Assert.False(candidate.RdpRedirectDrives);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectDrives), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.True(candidate.RdpRedirectPrinters);
        Assert.False(candidate.RdpRedirectComPorts);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectComPorts), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.True(candidate.RdpRedirectSmartCards);
        Assert.False(candidate.RdpRedirectUsb);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectUsb), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.False(candidate.RdpRedirectWebcam);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectWebcam), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.False(candidate.RdpAudioCapture);
        Assert.Contains(nameof(ServerProfileDto.RdpAudioCapture), preview.Entries[0].ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.Equal(2, candidate.RdpAudioMode);
        Assert.True(candidate.RdpDynamicResolution);
        Assert.True(candidate.RdpNla);
        Assert.True(candidate.RdpStrictServerAuthentication);
        Assert.False(candidate.RdpBitmapCaching);
        Assert.False(candidate.RdpCompression);
        Assert.False(candidate.RdpAutoReconnect);
    }

    // The two fields are read from the profile on every connect path, so the candidate has to
    // carry them into the inventory and not only into the preview.
    [Fact]
    public async Task ApplyAsync_KeepsTheDomainAndTheConsoleSwitchOnTheImportedProfile()
    {
        using RdpImportFixture fixture = new RdpImportFixture();
        string path = await fixture.WriteRdpAsync(
            "Console.rdp",
            """
            full address:s:rdp.example.com
            domain:s:CORP
            administrative session:i:1
            """
        );
        RdpImportPreview preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        await fixture.Service.ApplyAsync(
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

        IReadOnlyList<ServerProfileDto> servers = await fixture.ConfigManager.LoadServersAsync();
        ServerProfileDto imported = Assert.Single(servers);
        Assert.Equal("CORP", imported.RdpDomain);
        Assert.True(imported.RdpAdminMode);
    }

    [Fact]
    public async Task PreviewAsync_MapsAuthenticationLevel1ToStrictServerAuthentication()
    {
        using RdpImportFixture fixture = new RdpImportFixture();
        string path = await fixture.WriteRdpAsync(
            "StrictAuth.rdp",
            """
            full address:s:rdp.example.com
            authentication level:i:1
            """
        );

        RdpImportPreview preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        ServerProfileDto candidate = preview.Entries[0].Candidate;

        // The level drives strict server authentication only; NLA keeps its default because the
        // file carries no enablecredsspsupport key.
        Assert.True(candidate.RdpNla);
        Assert.True(candidate.RdpStrictServerAuthentication);
    }

    [Fact]
    public async Task PreviewAsync_KeepsNlaEnabled_WhenCredSspIsOnAndServerAuthenticationIsNotRequired()
    {
        using RdpImportFixture fixture = new RdpImportFixture();
        string path = await fixture.WriteRdpAsync(
            "NlaWithoutServerAuth.rdp",
            """
            full address:s:rdp.example.com
            authentication level:i:0
            enablecredsspsupport:i:1
            """
        );

        RdpImportPreview preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        ServerProfileDto candidate = preview.Entries[0].Candidate;

        // Round-trip oracle: deriving NLA from the authentication level turned this profile into
        // NLA-disabled on re-import, a silent weakening. NLA now comes from enablecredsspsupport.
        Assert.True(candidate.RdpNla);
        Assert.False(candidate.RdpStrictServerAuthentication);
    }

    [Fact]
    public async Task PreviewAsync_KeepsNlaDefault_WhenCredSspKeyIsAbsent()
    {
        using RdpImportFixture fixture = new RdpImportFixture();
        string path = await fixture.WriteRdpAsync(
            "NoCredSspKey.rdp",
            """
            full address:s:rdp.example.com
            authentication level:i:0
            """
        );

        RdpImportPreview preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        ServerProfileDto candidate = preview.Entries[0].Candidate;

        // An absent key must not weaken the candidate implicitly.
        Assert.True(candidate.RdpNla);
        Assert.False(candidate.RdpStrictServerAuthentication);
    }

    [Fact]
    public async Task PreviewAsync_DisablesNla_WhenCredSspSupportIsExplicitlyOff()
    {
        using RdpImportFixture fixture = new RdpImportFixture();
        string path = await fixture.WriteRdpAsync(
            "CredSspOff.rdp",
            """
            full address:s:rdp.example.com
            authentication level:i:1
            enablecredsspsupport:i:0
            """
        );

        RdpImportPreview preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        ServerProfileDto candidate = preview.Entries[0].Candidate;

        Assert.False(candidate.RdpNla);
        Assert.True(candidate.RdpStrictServerAuthentication);
    }

    [Fact]
    public async Task PreviewAsync_KeepsDefaults_WhenValuesAreOutOfContract()
    {
        using RdpImportFixture fixture = new RdpImportFixture();
        string path = await fixture.WriteRdpAsync(
            "OutOfContract.rdp",
            """
            full address:s:rdp.example.com
            authentication level:i:7
            enablecredsspsupport:i:9
            """
        );

        RdpImportPreview preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        ServerProfileDto candidate = preview.Entries[0].Candidate;

        Assert.True(candidate.RdpNla);
        Assert.False(candidate.RdpStrictServerAuthentication);
    }

    [Fact]
    public async Task ApplyAsync_ImportsSelectedEntries()
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync("ImportMe.rdp", "full address:s:rdp.example.com");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        var result = await fixture.Service.ApplyAsync(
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

        var servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.Single(servers);
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal("ImportMe", servers[0].DisplayName);
    }

    [Fact]
    public async Task ApplyAsync_SkipConflict_DoesNotMutateInventory()
    {
        using var fixture = new RdpImportFixture();
        await fixture.SaveServersAsync(new ServerProfileDto { Id = "existing", DisplayName = "Conflict", ConnectionType = "RDP", RemoteServer = "old" });
        var path = await fixture.WriteRdpAsync("Conflict.rdp", "full address:s:new.example.com");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        var result = await fixture.Service.ApplyAsync(
            preview,
            new RdpImportSelection
            {
                Entries =
                [
                    new RdpImportSelectionEntry
                    {
                        SourceFilePath = path,
                        IsSelected = true,
                        ConflictResolution = RdpConflictResolution.Skip
                    }
                ]
            },
            CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.Single(servers);
        Assert.Equal("old", servers[0].RemoteServer);
        Assert.Equal(1, result.SkippedCount);
    }

    [Fact]
    public async Task ApplyAsync_ReplaceConflict_KeepsExistingId()
    {
        using var fixture = new RdpImportFixture();
        await fixture.SaveServersAsync(new ServerProfileDto { Id = "keep-me", DisplayName = "ReplaceMe", ConnectionType = "RDP", RemoteServer = "old" });
        var path = await fixture.WriteRdpAsync("ReplaceMe.rdp", "full address:s:new.example.com:3390");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        var result = await fixture.Service.ApplyAsync(
            preview,
            new RdpImportSelection
            {
                Entries =
                [
                    new RdpImportSelectionEntry
                    {
                        SourceFilePath = path,
                        IsSelected = true,
                        ConflictResolution = RdpConflictResolution.Replace
                    }
                ]
            },
            CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.Single(servers);
        Assert.Equal("keep-me", servers[0].Id);
        Assert.Equal("new.example.com", servers[0].RemoteServer);
        Assert.Equal(1, result.ReplacedCount);
    }

    // A .rdp file cannot carry a fixed resolution, a domain, anti-idle, an aspect ratio, the
    // post-connect steps or a saved password. Replace used to rebuild the profile from the file
    // and reset all of them; the fixed size it reset is the very mapping the preview reports as
    // skipped. A saved password is kept too, unless the file moves the profile to another
    // destination, as it does here.
    [Fact]
    public async Task ApplyAsync_ReplaceConflict_KeepsEveryFieldTheFileCannotCarry()
    {
        using var fixture = new RdpImportFixture();
        await fixture.SaveServersAsync(new ServerProfileDto
        {
            Id = "keep-me",
            DisplayName = "ReplaceMe",
            ConnectionType = "RDP",
            RemoteServer = "old",
            RemotePort = 3389,
            RdpUsername = "alice",
            RdpDomain = "CORP",
            RdpPasswordEncrypted = "enc-secret",
            RdpUseGlobalDefaults = false,
            RdpResolutionMode = RdpResolutionMode.Fixed,
            RdpFixedWidth = 1600,
            RdpFixedHeight = 900,
            RdpInitialSmartSizing = false,
            RdpAntiIdle = true,
            RdpAspectRatio = "16:9",
            RdpAdminMode = true,
            RdpFullScreen = true,
            RdpRedirectDrives = true,
            RdpGateway = "gw.example",
            SshGatewayId = "bastion",
            PostConnectSteps = [new PostConnectStep { Input = "whoami" }],
            SessionLoggingOverride = true
        });
        var path = await fixture.WriteRdpAsync(
            "ReplaceMe.rdp",
            "full address:s:new.example.com:3390\r\nusername:s:bob\r\naudiomode:i:2\r\n");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        var result = await fixture.Service.ApplyAsync(
            preview,
            SelectOne(path, RdpConflictResolution.Replace),
            CancellationToken.None);

        Assert.Equal(1, result.ReplacedCount);
        ServerProfileDto replaced = Assert.Single(await fixture.ConfigManager.LoadServersAsync());

        // What the file carries wins.
        Assert.Equal("keep-me", replaced.Id);
        Assert.Equal("new.example.com", replaced.RemoteServer);
        Assert.Equal(3390, replaced.RemotePort);
        Assert.Equal("bob", replaced.RdpUsername);
        Assert.Equal(0, replaced.RdpAudioMode);
        Assert.False(replaced.RdpUseGlobalDefaults);
        Assert.Equal(ProfileOrigin.ImportRdp, replaced.Origin);

        // What it cannot carry stays.
        Assert.Equal("CORP", replaced.RdpDomain);
        // The host changed, so the password saved for the old one is not carried over.
        Assert.Null(replaced.RdpPasswordEncrypted);
        Assert.Equal(RdpResolutionMode.Fixed, replaced.RdpResolutionMode);
        Assert.Equal(1600, replaced.RdpFixedWidth);
        Assert.Equal(900, replaced.RdpFixedHeight);
        Assert.False(replaced.RdpInitialSmartSizing);
        Assert.True(replaced.RdpAntiIdle);
        Assert.Equal("16:9", replaced.RdpAspectRatio);
        Assert.True(replaced.RdpAdminMode);
        Assert.True(replaced.RdpFullScreen);
        Assert.True(replaced.RdpRedirectDrives);
        Assert.Equal("gw.example", replaced.RdpGateway);
        Assert.Equal("bastion", replaced.SshGatewayId);
        Assert.Equal("whoami", Assert.Single(replaced.PostConnectSteps).Input);
        Assert.True(replaced.SessionLoggingOverride);
    }

    [Theory]
    [InlineData("full address:s:other.example.com")]
    [InlineData("full address:s:rdp.example.com:3390")]
    [InlineData("full address:s:rdp.example.com\ngatewayhostname:s:other-gw.example.com\ngatewayusagemethod:i:1")]
    [InlineData("full address:s:rdp.example.com\nusername:s:bob")]
    [InlineData("full address:s:rdp.example.com\ndomain:s:OTHER")]
    [InlineData("full address:s:rdp.example.com\nusername:s:OTHER\\alice")]
    public async Task ApplyAsync_ReplaceWithAnotherDestination_ClearsTheSavedPasswords(string content)
    {
        using RdpImportFixture fixture = new();

        (RdpImportResult result, ServerProfileDto replaced) =
            await ReplaceAsync(fixture, StoredDestination("gw.example.com"), content);

        Assert.Null(replaced.RdpPasswordEncrypted);
        Assert.Null(replaced.SshPasswordEncrypted);
        Assert.Equal(2, result.PasswordsClearedCount);
        Assert.Contains(fixture.Localizer.Format("ImportWarningPasswordsCleared", 2), result.Warnings);
    }

    [Fact]
    public async Task ApplyAsync_ReplaceThatAddsAGateway_ClearsTheSavedPassword()
    {
        using RdpImportFixture fixture = new();
        ServerProfileDto stored = StoredDestination(gateway: null);
        stored.SshPasswordEncrypted = null;

        (RdpImportResult result, ServerProfileDto replaced) = await ReplaceAsync(
            fixture,
            stored,
            "full address:s:rdp.example.com\ngatewayhostname:s:gw.example.com\ngatewayusagemethod:i:1");

        Assert.Null(replaced.RdpPasswordEncrypted);
        Assert.Equal(1, result.PasswordsClearedCount);
        Assert.Contains(fixture.Localizer.Format("ImportWarningPasswordsClearedOne", 1), result.Warnings);
    }

    [Fact]
    public async Task ApplyAsync_ReplaceOfAProfileOfAnotherProtocol_ClearsTheSavedPasswords()
    {
        using RdpImportFixture fixture = new();
        ServerProfileDto stored = StoredDestination("gw.example.com");
        stored.ConnectionType = "SSH";

        (RdpImportResult result, ServerProfileDto replaced) =
            await ReplaceAsync(fixture, stored, "full address:s:rdp.example.com");

        Assert.Null(replaced.RdpPasswordEncrypted);
        Assert.Null(replaced.SshPasswordEncrypted);
        Assert.Equal(2, result.PasswordsClearedCount);
    }

    [Theory]
    [InlineData("full address:s:rdp.example.com")]
    [InlineData("full address:s:rdp.example.com:3389\nusername:s:alice\ndomain:s:CORP\ngatewayhostname:s:gw.example.com\ngatewayusagemethod:i:1")]
    [InlineData("full address:s:RDP.Example.COM.\nusername:s:ALICE\ndomain:s:corp\ngatewayhostname:s:GW.example.com.\ngatewayusagemethod:i:1")]
    [InlineData("full address:s:rdp.example.com\nusername:s:corp\\Alice")]
    public async Task ApplyAsync_ReplaceWithTheSameDestination_KeepsTheSavedPasswords(string content)
    {
        using RdpImportFixture fixture = new();

        (RdpImportResult result, ServerProfileDto replaced) =
            await ReplaceAsync(fixture, StoredDestination("gw.example.com"), content);

        Assert.Equal("enc-rdp", replaced.RdpPasswordEncrypted);
        Assert.Equal("enc-ssh", replaced.SshPasswordEncrypted);
        Assert.Equal(0, result.PasswordsClearedCount);
        Assert.Empty(result.Warnings);
    }

    // An IPv6 literal has several spellings, and only the bracketed one can carry a port.
    [Theory]
    [InlineData("2001:db8::1", "[2001:db8::1]:3389")]
    [InlineData("[2001:db8::1]", "2001:db8::1")]
    [InlineData("2001:db8::a", "[2001:DB8::A]:3389")]
    [InlineData("2001:db8::1", "2001:0db8:0000:0000:0000:0000:0000:0001")]
    [InlineData("2001:0DB8:0:0:0:0:0:1", "[2001:db8::1]")]
    public async Task ApplyAsync_ReplaceWithAnotherSpellingOfTheSameIpv6Host_KeepsTheSavedPasswords(
        string storedHost,
        string fileAddress)
    {
        using RdpImportFixture fixture = new();
        ServerProfileDto stored = StoredDestination(gateway: null);
        stored.RemoteServer = storedHost;

        (RdpImportResult result, ServerProfileDto replaced) = await ReplaceAsync(
            fixture, stored, $"full address:s:{fileAddress}\nusername:s:alice\ndomain:s:CORP");

        Assert.Equal("enc-rdp", replaced.RdpPasswordEncrypted);
        Assert.Equal("enc-ssh", replaced.SshPasswordEncrypted);
        Assert.Equal(0, result.PasswordsClearedCount);
    }

    [Theory]
    [InlineData("2001:db8::1", "[2001:db8::2]:3389")]
    [InlineData("2001:db8::1", "[2001:db8::1]:3390")]
    public async Task ApplyAsync_ReplaceWithAnotherIpv6Destination_ClearsTheSavedPasswords(
        string storedHost,
        string fileAddress)
    {
        using RdpImportFixture fixture = new();
        ServerProfileDto stored = StoredDestination(gateway: null);
        stored.RemoteServer = storedHost;

        (RdpImportResult result, ServerProfileDto replaced) = await ReplaceAsync(
            fixture, stored, $"full address:s:{fileAddress}\nusername:s:alice\ndomain:s:CORP");

        Assert.Null(replaced.RdpPasswordEncrypted);
        Assert.Null(replaced.SshPasswordEncrypted);
        Assert.Equal(2, result.PasswordsClearedCount);
    }

    private static ServerProfileDto StoredDestination(string? gateway) =>
        new()
        {
            Id = "keep-me",
            DisplayName = "ReplaceMe",
            ConnectionType = "RDP",
            RemoteServer = "rdp.example.com",
            RemotePort = DefaultPorts.Rdp,
            RdpUsername = "alice",
            RdpDomain = "CORP",
            RdpGateway = gateway,
            RdpPasswordEncrypted = "enc-rdp",
            SshPasswordEncrypted = "enc-ssh"
        };

    private static async Task<(RdpImportResult Result, ServerProfileDto Replaced)> ReplaceAsync(
        RdpImportFixture fixture,
        ServerProfileDto stored,
        string content)
    {
        await fixture.SaveServersAsync(stored);
        string path = await fixture.WriteRdpAsync("ReplaceMe.rdp", content);
        RdpImportPreview preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        RdpImportResult result = await fixture.Service.ApplyAsync(
            preview,
            SelectOne(path, RdpConflictResolution.Replace),
            CancellationToken.None);

        return (result, Assert.Single(await fixture.ConfigManager.LoadServersAsync()));
    }

    [Fact]
    public async Task ApplyAsync_AutoRename_AppendsDeterministicSuffix()
    {
        using var fixture = new RdpImportFixture(
            localeOverrides: new Dictionary<string, string> { ["DialogImportRdpRenameSuffix"] = "{0} (Imported {1})" });
        await fixture.SaveServersAsync(new ServerProfileDto { Id = "existing", DisplayName = "Server", ConnectionType = "RDP", RemoteServer = "old" });
        var path = await fixture.WriteRdpAsync("Server.rdp", "full address:s:new.example.com");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        var result = await fixture.Service.ApplyAsync(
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

        var servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.Contains(servers, server => server.DisplayName == "Server (Imported 2)");
        Assert.Equal(1, result.RenamedCount);
    }

    [Fact]
    public async Task ApplyAsync_AutoRename_RechecksRunningInventory()
    {
        using var fixture = new RdpImportFixture(
            localeOverrides: new Dictionary<string, string> { ["DialogImportRdpRenameSuffix"] = "{0} (Imported {1})" });
        await fixture.SaveServersAsync(
            new ServerProfileDto { Id = "one", DisplayName = "Server", ConnectionType = "RDP", RemoteServer = "old" },
            new ServerProfileDto { Id = "two", DisplayName = "Server (Imported 2)", ConnectionType = "RDP", RemoteServer = "older" });
        var path = await fixture.WriteRdpAsync("Server.rdp", "full address:s:new.example.com");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        await fixture.Service.ApplyAsync(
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

        var servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.Contains(servers, server => server.DisplayName == "Server (Imported 3)");
    }

    [Fact]
    public async Task ApplyAsync_ParseError_IsSkippedWithWarning()
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync("Broken.rdp", "username:s:demo");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        var result = await fixture.Service.ApplyAsync(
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

        Assert.Equal(1, result.SkippedCount);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public async Task ApplyAsync_MappedRedirection_SurvivesConnectTimeResolution()
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync(
            "Locked.rdp",
            "full address:s:rdp.example.com\nredirectclipboard:i:0\nenablecredsspsupport:i:0");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        await fixture.Service.ApplyAsync(
            preview,
            SelectOne(path, RdpConflictResolution.AutoRename),
            CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        var settings = new AppSettings { RdpDefaultRedirectClipboard = true, RdpDefaultNla = true };

        // The resolver is the surface that decides what the session actually gets. Asserting on the
        // candidate DTO alone cannot see a profile that still follows the application defaults.
        RdpRedirectionOptions redirections = RdpProfileResolver.BuildRedirections(servers[0], settings);

        Assert.False(redirections.Clipboard);
        Assert.False(redirections.Nla);
    }

    [Fact]
    public async Task PreviewAsync_AddressOnlyFile_KeepsFollowingGlobalDefaults()
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync("AddressOnly.rdp", "full address:s:rdp.example.com");

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        // A file that carries no per-profile RDP setting keeps following the application defaults;
        // clearing the flag unconditionally would freeze today's defaults into the profile.
        Assert.True(preview.Entries[0].Candidate.RdpUseGlobalDefaults);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("gatewayusagemethod:i:0", null)]
    [InlineData("gatewayusagemethod:i:1", "gw.example.com")]
    public async Task PreviewAsync_Gateway_RequiresAnExplicitNonZeroUsageMethod(
        string usageMethodLine,
        string? expectedGateway)
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync(
            "Gateway.rdp",
            $"full address:s:rdp.example.com\ngatewayhostname:s:gw.example.com\n{usageMethodLine}");

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        Assert.Equal(expectedGateway, preview.Entries[0].Candidate.RdpGateway);
    }

    [Theory]
    [InlineData("[2001:db8::1]:-1", DefaultPorts.Rdp, true)]
    [InlineData("[2001:db8::1]:0", DefaultPorts.Rdp, true)]
    [InlineData("[2001:db8::1]:70000", DefaultPorts.Rdp, true)]
    [InlineData("[2001:db8::1]:3390", 3390, false)]
    [InlineData("[2001:db8::1]", DefaultPorts.Rdp, false)]
    public async Task PreviewAsync_BracketedAddress_AppliesThePortRangeContract(
        string address,
        int expectedPort,
        bool expectSkippedMapping)
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync("Bracketed.rdp", $"full address:s:{address}");

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        var entry = preview.Entries[0];

        Assert.Equal("[2001:db8::1]", entry.Candidate.RemoteServer);
        Assert.Equal(expectedPort, entry.Candidate.RemotePort);
        Assert.Equal(expectSkippedMapping, entry.SkippedMappings.Contains("full address port"));
    }

    [Theory]
    [InlineData("C:;", true)]
    [InlineData("*", false)]
    public async Task PreviewAsync_ScopedDriveRedirection_IsReportedAsALossyMapping(
        string drivesToRedirect,
        bool expectSkippedMapping)
    {
        using var fixture = new RdpImportFixture();
        var path = await fixture.WriteRdpAsync(
            "Drives.rdp",
            $"full address:s:rdp.example.com\ndrivestoredirect:s:{drivesToRedirect}");

        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);
        var entry = preview.Entries[0];

        // Mapped from the file, then turned off at the import boundary (S-03).
        Assert.False(entry.Candidate.RdpRedirectDrives);
        Assert.Contains(nameof(ServerProfileDto.RdpRedirectDrives), entry.ResetTrustFlags.Select(flag => flag.PropertyName));
        Assert.Equal(expectSkippedMapping, entry.SkippedMappings.Contains("drivestoredirect"));
    }

    [Fact]
    public async Task ApplyAsync_ReplaceConflict_KeepsTheNetworkPathAndCredentialLinkage()
    {
        using var fixture = new RdpImportFixture();
        await fixture.SaveServersAsync(new ServerProfileDto
        {
            Id = "keep-me",
            DisplayName = "Server01",
            ConnectionType = "RDP",
            RemoteServer = "10.0.0.5",
            SshGatewayId = "bastion-1",
            LocalPort = 13389,
            VaultEntryName = "Server01 (renamed)",
            UseDirectConnection = false
        });
        var path = await fixture.WriteRdpAsync("Server01.rdp", "full address:s:10.0.0.5");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        await fixture.Service.ApplyAsync(
            preview,
            SelectOne(path, RdpConflictResolution.Replace),
            CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();
        var replaced = Assert.Single(servers);

        // A .rdp file carries none of these, so Replace must not decide them.
        Assert.Equal("bastion-1", replaced.SshGatewayId);
        Assert.Equal(13389, replaced.LocalPort);
        Assert.Equal("Server01 (renamed)", replaced.VaultEntryName);
        Assert.False(replaced.UseDirectConnection);
    }

    [Fact]
    public async Task ApplyAsync_LateConflictOnAConflictFreeRow_RenamesInsteadOfSkippingSilently()
    {
        using var fixture = new RdpImportFixture(
            localeOverrides: new Dictionary<string, string> { ["DialogImportRdpRenameSuffix"] = "{0} (Imported {1})" });
        await fixture.SaveServersAsync(
            new ServerProfileDto { Id = "existing", DisplayName = "Server", ConnectionType = "RDP", RemoteServer = "old" });
        var first = await fixture.WriteRdpAsync("Server.rdp", "full address:s:a.example.com");
        var second = await fixture.WriteRdpAsync("Server (Imported 2).rdp", "full address:s:b.example.com");
        var preview = await fixture.Service.PreviewAsync([first, second], CancellationToken.None);

        // Exactly what the dialog submits: the conflicting row defaults to AutoRename, the
        // conflict-free row keeps the Skip default that was never displayed for it.
        Assert.True(preview.Entries[0].HasNameConflict);
        Assert.False(preview.Entries[1].HasNameConflict);

        var result = await fixture.Service.ApplyAsync(
            preview,
            new RdpImportSelection
            {
                Entries =
                [
                    new RdpImportSelectionEntry
                    {
                        SourceFilePath = first,
                        IsSelected = true,
                        ConflictResolution = RdpConflictResolution.AutoRename
                    },
                    new RdpImportSelectionEntry
                    {
                        SourceFilePath = second,
                        IsSelected = true,
                        ConflictResolution = RdpConflictResolution.Skip
                    }
                ]
            },
            CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();

        Assert.Equal(0, result.SkippedCount);
        Assert.Equal(2, result.ImportedCount);
        Assert.Contains(servers, server => server.RemoteServer == "b.example.com");
    }

    [Fact]
    public async Task PreviewAsync_OversizedFile_IsRejectedWithoutLosingTheRestOfTheBatch()
    {
        using var fixture = new RdpImportFixture();
        var valid = await fixture.WriteRdpAsync("Valid.rdp", "full address:s:rdp.example.com");
        var oversized = fixture.WriteOversizedRdp("Huge.rdp");

        var preview = await fixture.Service.PreviewAsync([valid, oversized], CancellationToken.None);

        Assert.Single(preview.Entries);
        Assert.Equal("Valid", preview.Entries[0].ProposedName);
        Assert.Contains(oversized, preview.FilesUnreadable);
    }

    [Fact]
    public async Task ApplyAsync_AutoRename_TakesTheSuffixFromTheActiveLocale()
    {
        using var fixture = new RdpImportFixture(
            locale: "fr",
            localeOverrides: new Dictionary<string, string> { ["DialogImportRdpRenameSuffix"] = "{0} (Importe {1})" });
        await fixture.SaveServersAsync(
            new ServerProfileDto { Id = "existing", DisplayName = "Server", ConnectionType = "RDP", RemoteServer = "old" });
        var path = await fixture.WriteRdpAsync("Server.rdp", "full address:s:new.example.com");
        var preview = await fixture.Service.PreviewAsync([path], CancellationToken.None);

        await fixture.Service.ApplyAsync(
            preview,
            SelectOne(path, RdpConflictResolution.AutoRename),
            CancellationToken.None);

        var servers = await fixture.ConfigManager.LoadServersAsync();

        Assert.Contains(servers, server => server.DisplayName == "Server (Importe 2)");
        Assert.DoesNotContain(servers, server => server.DisplayName.Contains("(Imported", StringComparison.Ordinal));
    }

    /// <summary>
    /// The .rdp import and the profile import reach the same display-name conflict from two
    /// entry points and have to print the same suffix for it. Both used to carry a verbatim copy
    /// of the rule - the locale key, the neutral fallback template, the missing-placeholder guard
    /// and the first suffix - so either copy could be edited alone and the two surfaces would
    /// disagree with nothing failing. The rule is one shared helper now; this fails if a caller
    /// reintroduces its own.
    /// </summary>
    [Theory]
    [InlineData(typeof(RdpImportService))]
    [InlineData(typeof(ProfileImportService))]
    public void ImportServices_DoNotCarryTheirOwnCopyOfTheAutoRenameRule(Type importService)
    {
        string[] ownedMembers = AutoRenameRuleMembers(importService);

        Assert.True(
            ownedMembers.Length == 0,
                importService.Name + " declares its own copy of the auto-rename rule ("
                + string.Join(", ", ownedMembers)
                + "). Both import paths must resolve the same conflict to the same name, so the "
                + "rule belongs to ImportAutoRename alone.");
    }

    // Positive control: the member names above are the ones the rule is actually made of, so an
    // empty result on an import service is a measurement and not a mistyped lookup.
    [Fact]
    public void TheSharedHelperIsTheOneCarryingTheAutoRenameRule()
    {
        string[] sharedMembers = AutoRenameRuleMembers(typeof(ImportAutoRename));

        Assert.Contains("NeutralRenameTemplate", sharedMembers);
        Assert.Contains("FirstAutoRenameSuffix", sharedMembers);
        Assert.Contains("RenameSuffixKey", sharedMembers);
    }

    [Fact]
    public void AutoRename_WithoutTheLocaleKey_FallsBackToTheNeutralTemplate()
    {
        using var fixture = new RdpImportFixture(
            localeOverrides: new Dictionary<string, string> { ["DialogImportRdpRenameSuffix"] = string.Empty });

        Assert.Equal("Server (2)", ImportAutoRename.Build("Server", [], fixture.Localizer));
    }

    [Fact]
    public void AutoRename_WithATemplateThatDropsTheNumber_FallsBackToTheNeutralTemplate()
    {
        using var fixture = new RdpImportFixture(
            localeOverrides: new Dictionary<string, string> { ["DialogImportRdpRenameSuffix"] = "{0} (Imported)" });

        // A template with no {1} never varies, so the collision walk below could not terminate.
        Assert.Equal(
            "Server (3)",
            ImportAutoRename.Build(
                "Server",
                [new ServerProfileDto { Id = "a", DisplayName = "server (2)" }],
                fixture.Localizer));
    }

    [Fact]
    public void AutoRename_WalksPastNamesTheInventoryAlreadyCarries()
    {
        using var fixture = new RdpImportFixture(
            localeOverrides: new Dictionary<string, string> { ["DialogImportRdpRenameSuffix"] = "{0} (Imported {1})" });

        Assert.Equal(
            "Server (Imported 4)",
            ImportAutoRename.Build(
                "Server",
                [
                    new ServerProfileDto { Id = "a", DisplayName = "Server (Imported 2)" },
                    new ServerProfileDto { Id = "b", DisplayName = "SERVER (IMPORTED 3)" }
                ],
                fixture.Localizer));
    }

    private static string[] AutoRenameRuleMembers(Type type)
        => type
            .GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(member => member.Name)
            .Where(name => name is "BuildAutoRename"
                or "NeutralRenameTemplate"
                or "FirstAutoRenameSuffix"
                or "RenameSuffixKey")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_ReplaceBothFilesOfOneName_NeverReplacesARowOfTheSameImport(bool alreadySaved)
    {
        using RdpImportFixture fixture = new();
        if (alreadySaved)
        {
            await fixture.SaveServersAsync(
                new ServerProfileDto { Id = "saved", DisplayName = "SRV01", ConnectionType = "RDP", RemoteServer = "old.example.com" });
        }

        string first = await fixture.WriteRdpInFolderAsync("a", "SRV01.rdp", "full address:s:first.example.com");
        string second = await fixture.WriteRdpInFolderAsync("b", "SRV01.rdp", "full address:s:second.example.com");
        RdpImportPreview preview = await fixture.Service.PreviewAsync([first, second], CancellationToken.None);
        RdpImportSelection selection = new()
        {
            Entries =
            [
                .. SelectOne(first, RdpConflictResolution.Replace).Entries,
                .. SelectOne(second, RdpConflictResolution.Replace).Entries
            ]
        };

        RdpImportResult result = await fixture.Service.ApplyAsync(preview, selection, CancellationToken.None);

        List<ServerProfileDto> servers = await fixture.ConfigManager.LoadServersAsync();
        Assert.Equal(["first.example.com", "second.example.com"], servers.Select(server => server.RemoteServer));
        Assert.Equal(alreadySaved ? 1 : 0, result.ReplacedCount);
        Assert.Equal(alreadySaved ? 1 : 2, result.ImportedCount);
    }

    private static RdpImportSelection SelectOne(string path, RdpConflictResolution resolution) =>
        new()
        {
            Entries =
            [
                new RdpImportSelectionEntry
                {
                    SourceFilePath = path,
                    IsSelected = true,
                    ConflictResolution = resolution
                }
            ]
        };

    private sealed class RdpImportFixture : IDisposable
    {
        public string RootPath { get; } = Path.Combine(Path.GetTempPath(), "heimdall-b56-tests", Guid.NewGuid().ToString("N"));

        public ConfigManager ConfigManager { get; }

        public LocalizationManager Localizer { get; }

        public IRdpImportService Service { get; }

        public RdpImportFixture(
            string locale = "en",
            IReadOnlyDictionary<string, string>? localeOverrides = null)
        {
            ConfigManager = new ConfigManager(RootPath);
            Localizer = CreateLocalizerAsync(RootPath, locale, localeOverrides).GetAwaiter().GetResult();
            Service = new RdpImportService(ConfigManager, Localizer);
        }

        public async Task<string> WriteRdpAsync(string fileName, string content)
        {
            var path = Path.Combine(EnsureImportsDirectory(), fileName);
            await File.WriteAllTextAsync(path, content);
            return path;
        }

        public async Task<string> WriteRdpInFolderAsync(string folder, string fileName, string content)
        {
            string directory = Path.Combine(EnsureImportsDirectory(), folder);
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, fileName);
            await File.WriteAllTextAsync(path, content);
            return path;
        }

        /// <summary>
        /// Creates a .rdp file one byte above the import size cap without writing its content:
        /// the length is what the guard reads.
        /// </summary>
        public string WriteOversizedRdp(string fileName)
        {
            var path = Path.Combine(EnsureImportsDirectory(), fileName);
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.SetLength(AppConstants.MaxImportFileSizeBytes + 1);
            return path;
        }

        public async Task SaveServersAsync(params ServerProfileDto[] servers)
        {
            await ConfigManager.SaveServersAsync([.. servers]);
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

        private string EnsureImportsDirectory()
        {
            var importsDir = Path.Combine(RootPath, "imports");
            Directory.CreateDirectory(importsDir);
            return importsDir;
        }

        private static async Task<LocalizationManager> CreateLocalizerAsync(
            string rootPath,
            string locale,
            IReadOnlyDictionary<string, string>? localeOverrides)
        {
            var manager = new LocalizationManager();
            var shippedLocalesPath = Path.Combine(AppContext.BaseDirectory, "locales");

            if (localeOverrides is null || localeOverrides.Count == 0)
            {
                await manager.LoadAsync(shippedLocalesPath, locale);
                return manager;
            }

            // Keys a fix introduces reach locales/*.json through the release pipeline. Writing them
            // into a private copy of the locale file keeps the assertion on the code path instead of
            // on the merge state of the shared locale files.
            var localesPath = Path.Combine(rootPath, "locales");
            Directory.CreateDirectory(localesPath);
            var shipped = JsonSerializer.Deserialize<Dictionary<string, string>>(
                await File.ReadAllTextAsync(Path.Combine(shippedLocalesPath, $"{locale}.json")))
                ?? [];

            foreach (var pair in localeOverrides)
            {
                shipped[pair.Key] = pair.Value;
            }

            await File.WriteAllTextAsync(
                Path.Combine(localesPath, $"{locale}.json"),
                JsonSerializer.Serialize(shipped));
            await manager.LoadAsync(localesPath, locale);
            return manager;
        }
    }
}
