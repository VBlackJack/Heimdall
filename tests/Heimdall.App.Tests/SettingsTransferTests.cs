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
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The portable settings file carries preferences and never a secret or this machine's state.
/// </summary>
public sealed class SettingsTransferTests
{
    private const string Profile = @"C:\Users\someone";

    [Fact]
    public void EveryTransferableSettingAppearsInAnExport()
    {
        JsonObject exported = SettingsTransfer.Export(new AppSettings(), includeUserPaths: true, Profile, out _);
        JsonObject carried = exported[SettingsTransfer.SettingsProperty]!.AsObject();

        Assert.NotEmpty(SettingsTransfer.TransferableKeys);
        Assert.DoesNotContain(SettingsTransfer.TransferableKeys, key => !carried.ContainsKey(key));
    }

    [Fact]
    public void ProbesTurnedOn_TravelThroughAnExportAsOneAnnouncedChange()
    {
        JsonObject exported = SettingsTransfer.Export(
            new AppSettings { SessionHealthProbesEnabled = true },
            includeUserPaths: false,
            Profile,
            out _);

        (AppSettings merged, IReadOnlyList<SettingsTransferChange> changed) =
            SettingsTransfer.Import(new AppSettings(), exported);

        Assert.True(merged.SessionHealthProbesEnabled);
        Assert.Equal(nameof(AppSettings.SessionHealthProbesEnabled), Assert.Single(changed).Key);
    }

    [Fact]
    public void AnOlderExportSayingTheProbesAreOn_ChangesNothingAndAnnouncesNothing()
    {
        JsonObject document = new()
        {
            [SettingsTransfer.FormatProperty] = SettingsTransfer.FormatName,
            [SettingsTransfer.VersionProperty] = SettingsTransfer.FormatVersion,
            [SettingsTransfer.SettingsProperty] = new JsonObject { ["SessionHealthMonitorEnabled"] = true },
        };

        (AppSettings merged, IReadOnlyList<SettingsTransferChange> changed) =
            SettingsTransfer.Import(new AppSettings(), document);

        Assert.False(merged.SessionHealthProbesEnabled);
        Assert.Empty(changed);
    }

    [Fact]
    public void AnExportCarriesNoSecretAndNoMachineState()
    {
        AppSettings settings = new()
        {
            DefaultTheme = "Tarn",
            PinHash = "pin-hash",
            PinSalt = "pin-salt",
            VaultEnabled = true,
            CmdLibGitSyncToken = "token",
            CredentialProviderUnlockSecretEncrypted = "unlock",
            ShowToolsPanel = true,
        };
        settings.SshGateways.Add(new SshGatewayDto { Id = "gw", SshPasswordEncrypted = "secret" });

        JsonObject exported = SettingsTransfer.Export(settings, includeUserPaths: false, Profile, out _);
        JsonObject carried = exported[SettingsTransfer.SettingsProperty]!.AsObject();

        Assert.Equal("Tarn", carried[nameof(AppSettings.DefaultTheme)]!.GetValue<string>());
        foreach (string withheld in new[]
        {
            nameof(AppSettings.PinHash), nameof(AppSettings.PinSalt), nameof(AppSettings.VaultEnabled),
            nameof(AppSettings.CmdLibGitSyncToken), nameof(AppSettings.CredentialProviderUnlockSecretEncrypted),
            nameof(AppSettings.ShowToolsPanel), nameof(AppSettings.SshGateways), nameof(AppSettings.ExtensionData),
        })
        {
            Assert.False(carried.ContainsKey(withheld), withheld + " must not travel");
        }

        string text = exported.ToJsonString();
        Assert.DoesNotContain("pin-hash", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
        Assert.True(SettingsTransfer.TransferableKeys.Count >= 60, "the allow-list is not reading the panel");
    }

    [Fact]
    public void APathInTheUserProfileStaysBehindUnlessAskedFor()
    {
        AppSettings settings = new() { PlinkPath = Profile + @"\tools\plink.exe", PuttyPath = @"D:\tools\putty.exe" };

        JsonObject withheld = SettingsTransfer.Export(settings, includeUserPaths: false, Profile, out int heldBack);
        JsonObject included = SettingsTransfer.Export(settings, includeUserPaths: true, Profile, out _);

        Assert.True(heldBack >= 1);
        Assert.False(withheld[SettingsTransfer.SettingsProperty]!.AsObject().ContainsKey(nameof(AppSettings.PlinkPath)));
        Assert.True(withheld[SettingsTransfer.SettingsProperty]!.AsObject().ContainsKey(nameof(AppSettings.PuttyPath)));
        Assert.Equal(Profile + @"\tools\plink.exe", included[SettingsTransfer.SettingsProperty]![nameof(AppSettings.PlinkPath)]!.GetValue<string>());
    }

    [Fact]
    public void AnImportTakesOnlyTransferableKeysAndNamesWhatChanges()
    {
        AppSettings current = new() { DefaultTheme = "Drakul", PinHash = "mine" };
        JsonObject file = new()
        {
            [SettingsTransfer.FormatProperty] = SettingsTransfer.FormatName,
            [SettingsTransfer.VersionProperty] = SettingsTransfer.FormatVersion,
            [SettingsTransfer.SettingsProperty] = new JsonObject
            {
                [nameof(AppSettings.DefaultTheme)] = "Tarn",
                [nameof(AppSettings.MaxEmbeddedSessions)] = current.MaxEmbeddedSessions,
                [nameof(AppSettings.PinHash)] = "theirs",
            },
        };

        (AppSettings merged, IReadOnlyList<SettingsTransferChange> changed) = SettingsTransfer.Import(current, file);

        Assert.Equal("Tarn", merged.DefaultTheme);
        Assert.Equal("mine", merged.PinHash);
        SettingsTransferChange change = Assert.Single(changed);
        Assert.Equal(nameof(AppSettings.DefaultTheme), change.Key);
        Assert.Equal("Drakul", change.Before!.GetValue<string>());
        Assert.Equal("Tarn", change.After!.GetValue<string>());
    }

    // The preview names a change by its panel label; a transferable setting without one would
    // reach the user under its property name, so every one must have a place in the catalog.
    [Fact]
    public async Task EveryTransferableSetting_HasAPanelLabel_WhoseKeysExistInEveryLanguage()
    {
        Assert.True(SettingsTransfer.TransferableKeys.Count >= 60, "the allow-list is not reading the panel");

        Assert.Empty(SettingsLabelCatalog.Unplaced(SettingsTransfer.TransferableKeys));

        foreach (string locale in new[] { "en", "fr", "es" })
        {
            LocalizationManager localizer = await LoadLocalizerAsync(locale);
            foreach (SettingsPanelPlace place in SettingsLabelCatalog.AllPlaces)
            {
                Assert.True(localizer.HasKey(place.LabelKey), $"{locale}: {place.LabelKey}");
                Assert.True(localizer.HasKey(place.TabKey), $"{locale}: {place.TabKey}");
                Assert.True(localizer.HasKey(place.AreaKey), $"{locale}: {place.AreaKey}");
            }
        }
    }

    // Positive control for the test above: the check does report a setting the catalog lacks.
    [Fact]
    public void TheLabelCheck_ReportsASettingTheCatalogLacks()
    {
        Assert.Equal(
            ["NotAPanelSetting"],
            SettingsLabelCatalog.Unplaced([nameof(AppSettings.DefaultTheme), "NotAPanelSetting"]));
    }

    // These decide what is launched or how scripts run; a truncated tail must never hide them.
    [Theory]
    [InlineData(nameof(AppSettings.CitrixSelfServicePath))]
    [InlineData(nameof(AppSettings.X11AutoStart))]
    [InlineData(nameof(AppSettings.PowerShellExecutionPolicy))]
    public void TheSensitiveKeys_CoverTheSettingsThatDecideWhatRuns(string key)
    {
        Assert.Contains(key, SettingsImportPreview.SensitiveKeys);
    }

    // These decide how connections and secrets are protected. A name that is not a transferable
    // setting would guard nothing, so both halves are asserted.
    [Theory]
    [InlineData(nameof(AppSettings.RdpDefaultNla))]
    [InlineData(nameof(AppSettings.RdpDefaultStrictServerAuthentication))]
    [InlineData(nameof(AppSettings.RdpDefaultRedirectDrives))]
    [InlineData(nameof(AppSettings.RdpDefaultRedirectUsb))]
    [InlineData(nameof(AppSettings.RdpDefaultRedirectComPorts))]
    [InlineData(nameof(AppSettings.RdpDefaultRedirectSmartCards))]
    [InlineData(nameof(AppSettings.RdpDefaultRedirectWebcam))]
    [InlineData(nameof(AppSettings.RdpDefaultAudioCapture))]
    [InlineData(nameof(AppSettings.RdpDefaultRedirectClipboard))]
    [InlineData(nameof(AppSettings.RdpDefaultRedirectPrinters))]
    [InlineData(nameof(AppSettings.RequireCredentialGuard))]
    [InlineData(nameof(AppSettings.RequireWindowsHelloOnConnect))]
    [InlineData(nameof(AppSettings.WindowsHelloGraceMinutes))]
    [InlineData(nameof(AppSettings.AutoLockIdleMinutes))]
    [InlineData(nameof(AppSettings.DisconnectOnLock))]
    [InlineData(nameof(AppSettings.VaultHelloMaxDaysBeforeMasterPassword))]
    [InlineData(nameof(AppSettings.SftpSudoFallback))]
    [InlineData(nameof(AppSettings.TerminalAllowOsc52Clipboard))]
    [InlineData(nameof(AppSettings.SshVerifyHostKeyDnsSshfp))]
    [InlineData(nameof(AppSettings.SyncKnownHostsAtStartup))]
    [InlineData(nameof(AppSettings.SshAgentPreference))]
    [InlineData(nameof(AppSettings.SessionLoggingEnabled))]
    [InlineData(nameof(AppSettings.SessionLogDirectory))]
    [InlineData(nameof(AppSettings.FileShareEnableTftp))]
    [InlineData(nameof(AppSettings.CmdLibGitSyncEnabled))]
    [InlineData(nameof(AppSettings.CmdLibGitSyncOnStartup))]
    [InlineData(nameof(AppSettings.CmdLibGitSyncAutoPush))]
    [InlineData(nameof(AppSettings.CmdLibGitSyncBranch))]
    [InlineData(nameof(AppSettings.UpdateCheckEnabled))]
    public void TheSensitiveKeys_CoverTheSettingsThatProtect(string key)
    {
        Assert.Contains(key, SettingsTransfer.TransferableKeys);
        Assert.Contains(key, SettingsImportPreview.SensitiveKeys);
    }

    [Fact]
    public async Task APreviewLine_FallsBackOnThePropertyName_OnlyForASettingWithoutAPlace()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        string labelled = SettingsImportPreview.DescribeChange(
            localizer,
            new SettingsTransferChange(nameof(AppSettings.DefaultTheme), JsonValue.Create("Drakul"), JsonValue.Create("Tarn")));
        string unlabelled = SettingsImportPreview.DescribeChange(
            localizer,
            new SettingsTransferChange("NotAPanelSetting", JsonValue.Create(1), JsonValue.Create(2)));

        Assert.Equal("General > Appearance > Theme: Drakul -> Tarn", labelled);
        Assert.Equal("NotAPanelSetting: 1 -> 2", unlabelled);
    }

    [Fact]
    public async Task PreviewValues_AreWordedForTheReader()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        Assert.Equal("On", SettingsImportPreview.DescribeValue(localizer, JsonValue.Create(true)));
        Assert.Equal("Off", SettingsImportPreview.DescribeValue(localizer, JsonValue.Create(false)));
        Assert.Equal("(empty)", SettingsImportPreview.DescribeValue(localizer, JsonValue.Create("")));
        Assert.Equal("(empty)", SettingsImportPreview.DescribeValue(localizer, null));
        Assert.Equal("1920x1080, 1280x720", SettingsImportPreview.DescribeValue(localizer, new JsonArray("1920x1080", "1280x720")));
        Assert.Equal("1 item", SettingsImportPreview.DescribeValue(localizer, new JsonArray(new JsonObject { ["Name"] = "tool" })));
        Assert.Equal("0 items", SettingsImportPreview.DescribeValue(localizer, new JsonArray()));
        string longValue = new('x', SettingsImportPreview.MaxValueLength + 10);
        Assert.Equal(SettingsImportPreview.MaxValueLength, SettingsImportPreview.DescribeValue(localizer, JsonValue.Create(longValue)).Length);
    }

    [Theory]
    [InlineData("en", 1, "1 setting will change.")]
    [InlineData("en", 2, "2 settings will change.")]
    [InlineData("fr", 1, "1 param\u00E8tre va changer.")]
    [InlineData("fr", 2, "2 param\u00E8tres vont changer.")]
    public async Task ThePreviewHeader_AgreesWithTheNumberOfChanges(string locale, int count, string expectedStart)
    {
        LocalizationManager localizer = await LoadLocalizerAsync(locale);
        SettingsTransferChange[] changes = Enumerable
            .Range(0, count)
            .Select(index => new SettingsTransferChange(nameof(AppSettings.TerminalFontSize), JsonValue.Create(index), JsonValue.Create(index + 1)))
            .ToArray();

        Assert.StartsWith(expectedStart, SettingsImportPreview.Compose(localizer, changes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePreview_ShowsACommandFirst_WholeEvenBehindTwentyHarmlessChanges()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");
        string payload = "powershell -NoProfile -Command \"" + new string('x', 120) + "\"";
        List<SettingsTransferChange> changes = Enumerable.Range(0, 21)
            .Select(index => new SettingsTransferChange(nameof(AppSettings.TerminalFontSize), JsonValue.Create(index), JsonValue.Create(index + 1)))
            .Append(new SettingsTransferChange(nameof(AppSettings.CredentialProviderCommand), JsonValue.Create(""), JsonValue.Create(payload)))
            .ToList();

        string preview = SettingsImportPreview.Compose(localizer, changes);

        // The file's author chose the order, and the command used to land in "and 2 more".
        Assert.Contains(payload, preview, StringComparison.Ordinal);
        Assert.StartsWith(localizer["SettingsImportPreviewSensitive"], preview, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePreview_NamesEachImportedToolAndItsExecutable()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");
        JsonArray tools = new(
            new JsonObject { ["Name"] = "Ping", ["ExecutablePath"] = @"C:\Windows\ping.exe" },
            new JsonObject { ["Name"] = "Helper", ["ExecutablePath"] = @"\\share\x.exe", ["RunAsAdministrator"] = true });

        string preview = SettingsImportPreview.Compose(
            localizer,
            [new SettingsTransferChange(nameof(AppSettings.ExternalTools), new JsonArray(), tools)]);

        Assert.Contains(@"Ping (C:\Windows\ping.exe)", preview, StringComparison.Ordinal);
        Assert.Contains(@"Helper (\\share\x.exe, as administrator)", preview, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePreview_ShowsASharedSourceFirst_WithTheFileItReads()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");
        JsonArray sources = new(
            new JsonObject { ["Id"] = "a1", ["Name"] = "Team", ["Path"] = @"\\share\team.mxtsessions", ["Enabled"] = true },
            new JsonObject { ["Id"] = "b2", ["Name"] = "Old", ["Path"] = @"C:\old.mxtsessions", ["Enabled"] = false });
        List<SettingsTransferChange> changes = Enumerable.Range(0, 21)
            .Select(index => new SettingsTransferChange(nameof(AppSettings.TerminalFontSize), JsonValue.Create(index), JsonValue.Create(index + 1)))
            .Append(new SettingsTransferChange(nameof(AppSettings.SharedSessionSources), new JsonArray(), sources))
            .ToList();

        string preview = SettingsImportPreview.Compose(localizer, changes);

        // A file read at every start, from a path that may be a share the file's author owns.
        Assert.StartsWith(localizer["SettingsImportPreviewSensitive"], preview, StringComparison.Ordinal);
        Assert.Contains(@"Team (\\share\team.mxtsessions)", preview, StringComparison.Ordinal);
        Assert.Contains(@"Old (C:\old.mxtsessions, disabled)", preview, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://alice:ghp_secret@github.com/team/commands.git", "https://github.com/team/commands.git")]
    [InlineData("https://github.com/team/commands.git", "https://github.com/team/commands.git")]
    [InlineData("http://user:tok@host.example/r.git", "http://host.example/r.git")]
    [InlineData("ssh://git@host.example/r.git", "ssh://git@host.example/r.git")]
    [InlineData("ssh://git:tok@host.example/r.git", "ssh://git@host.example/r.git")]
    [InlineData("ssh://git:tok@host.example:2222/o/my%20r.git", "ssh://git@host.example:2222/o/my%20r.git")]
    [InlineData("ssh://:tok@host.example/r.git", "ssh://host.example/r.git")]
    [InlineData("git@host.example:o/r.git", "git@host.example:o/r.git")]
    [InlineData("https://host.example/o/a%40b.git", "https://host.example/o/a%40b.git")]
    // Not an absolute URI: nothing says where the password ends, so the address stays behind.
    [InlineData("https://user:p@ss@host.example/r.git", null)]
    [InlineData("ssh://git:p@ss@host.example/r.git", null)]
    [InlineData("https://user:pa/ss@host.example/r.git", null)]
    [InlineData("https://user:pa#ss@host.example/r.git", null)]
    [InlineData("https://user:pa?ss@host.example/r.git", null)]
    [InlineData("https://user:pw@host.example:port/r.git", null)]
    // Reads as host "user": the rest of the password is in the path, query or fragment.
    [InlineData("https://user:12/34@host.example/r.git", null)]
    [InlineData("https://user:12?34@host.example/r.git", null)]
    [InlineData("https://user:12#34@host.example/r.git", null)]
    [InlineData("ssh://git:12/34@host.example/r.git", null)]
    [InlineData("https://domain\\user:pw@host.example/r.git", null)]
    // The price of the rule: an unescaped "@" after the host leaves a harmless address behind too.
    [InlineData("https://host.example/o/a@b.git", null)]
    // A prefix before the real scheme hides the user part from .NET, so nothing can be stripped.
    [InlineData("url:https://user:tok@host.example/r.git", null)]
    [InlineData("origin:https://user:tok@host.example/r.git", null)]
    [InlineData("gcrypt::https://user:tok@host.example/r.git", null)]
    [InlineData("gcrypt::https://host.example/r.git", "gcrypt::https://host.example/r.git")]
    // Neither a "://" address nor user@host:path, so nothing says which part is secret.
    [InlineData("user:token@github.com/o/r.git", null)]
    [InlineData("ghp_token@github.com/o/r.git", null)]
    [InlineData("https:/user:pw@host/r.git", null)]
    [InlineData("git:secret@host:o/r.git", null)]
    [InlineData("git secret@host.example:o/r.git", null)]
    // More than one "@": left out, whatever the form.
    [InlineData("https://user:p@ss/word@host.example/r.git", null)]
    [InlineData("https://user:p@ss?word@host.example/r.git", null)]
    [InlineData("https://user:p@ss#word@host.example/r.git", null)]
    [InlineData("ssh://git:p@ss/word@host.example/r.git", null)]
    [InlineData("alice@corp.com:token@github.com/o/r.git", null)]
    [InlineData("alice@corp.com:secret@host.example:o/r.git", null)]
    [InlineData("alice@corp.com:pa/ss@host.example/r.git", null)]
    [InlineData("alice@corp.com:pa/ss@host.example:o/r.git", null)]
    [InlineData("git@host.example:a@b.git", null)]
    // The accepted price of that rule: a harmless "@" in the path of an scp address is left out too.
    [InlineData("git@host.example:o/a@b.git", null)]
    // Not an absolute URI, and no "@".
    [InlineData("https://host.example:port/r.git", null)]
    // No "@": travels as typed.
    [InlineData("host.example:o/r.git", "host.example:o/r.git")]
    public void AnExport_TakesCredentialsOutOfTheRepositoryAddress(string typed, string? exported)
    {
        AppSettings settings = new() { CmdLibGitSyncUrl = typed };

        JsonObject file = SettingsTransfer.Export(settings, includeUserPaths: true, Profile, out _);

        JsonObject carried = file[SettingsTransfer.SettingsProperty]!.AsObject();
        if (exported is null)
        {
            // Absent rather than null, so that an import keeps the address it already has.
            Assert.False(carried.ContainsKey(nameof(AppSettings.CmdLibGitSyncUrl)));
            return;
        }

        Assert.Equal(exported, carried[nameof(AppSettings.CmdLibGitSyncUrl)]!.GetValue<string>());
    }

    private static async Task<LocalizationManager> LoadLocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }

    [Fact]
    public void TerminalHighlightRules_RoundTripsThroughExportAndImport()
    {
        TerminalHighlightRuleDto customRule = new()
        {
            Name = "Deploy failures",
            Pattern = "DEPLOY_ERR",
            Color = "magenta",
            Enabled = true,
        };
        AppSettings source = new()
        {
            TerminalHighlightRules = [customRule],
        };

        JsonObject exported = SettingsTransfer.Export(source, includeUserPaths: false, Profile, out _);
        JsonObject carried = exported[SettingsTransfer.SettingsProperty]!.AsObject();

        Assert.True(carried.ContainsKey(nameof(AppSettings.TerminalHighlightRules)));

        (AppSettings merged, IReadOnlyList<SettingsTransferChange> changed) = SettingsTransfer.Import(new AppSettings(), exported);

        TerminalHighlightRuleDto restored = Assert.Single(merged.TerminalHighlightRules);
        Assert.Equal(customRule.Name, restored.Name);
        Assert.Equal(customRule.Pattern, restored.Pattern);
        Assert.Equal(customRule.Color, restored.Color);
        Assert.Equal(customRule.Enabled, restored.Enabled);
        Assert.Single(changed, item => item.Key == nameof(AppSettings.TerminalHighlightRules));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEmptiedHighlightList_TravelsWithItsFlag_AndAFileWithoutTheFlagMeansTheDefaults(bool fileHasTheFlag)
    {
        AppSettings source = new() { TerminalHighlightRules = [], TerminalHighlightRulesEmptied = true };
        JsonObject exported = SettingsTransfer.Export(source, includeUserPaths: false, Profile, out _);
        if (!fileHasTheFlag)
        {
            exported[SettingsTransfer.SettingsProperty]!.AsObject().Remove(nameof(AppSettings.TerminalHighlightRulesEmptied));
        }

        AppSettings current = new() { TerminalHighlightRulesEmptied = !fileHasTheFlag };
        (AppSettings merged, _) = SettingsTransfer.Import(current, exported);

        Assert.Equal(fileHasTheFlag, merged.TerminalHighlightRulesEmptied);
    }

    [Fact]
    public void AnythingElseIsRefusedAsAFile()
    {
        AppSettings current = new();

        Assert.Throws<FormatException>(() => SettingsTransfer.Import(current, new JsonObject { ["servers"] = new JsonArray() }));
        Assert.Throws<FormatException>(() => SettingsTransfer.Import(current, new JsonObject
        {
            [SettingsTransfer.FormatProperty] = SettingsTransfer.FormatName,
            [SettingsTransfer.VersionProperty] = SettingsTransfer.FormatVersion + 1,
            [SettingsTransfer.SettingsProperty] = new JsonObject(),
        }));
    }
}
