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

using System.Xml.Linq;
using Heimdall.Core.Updates;

namespace Heimdall.Core.Tests;

/// <summary>
/// The four properties of the Inno Setup script the in-app updater silently depends on.
/// Nothing pinned any of them: dropping skipifsilent would launch the application twice,
/// dropping the WizardSilent guard would block a silent update on a message box for ever,
/// a changed AppId would break the install registration the updater probes, and a changed
/// PrivilegesRequired would make the writability probe disagree with where Inno installs.
/// </summary>
public sealed class InstallerScriptGuardTests
{
    private static readonly byte[] Utf8ByteOrderMark = [0xEF, 0xBB, 0xBF];

    [Fact]
    public void InnoSetupScript_KeepsThePropertiesTheUpdaterDependsOn()
    {
        string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "innosetup.iss"));

        // Inno doubles the brace to escape it; the constant carries the single one.
        Assert.Contains("AppId={" + UpdateSource.InnoSetupAppId, script, StringComparison.Ordinal);
        Assert.Contains("PrivilegesRequired=lowest", script, StringComparison.Ordinal);
        Assert.Contains("skipifsilent", script, StringComparison.Ordinal);
        Assert.Contains("WizardSilent()", script, StringComparison.Ordinal);
    }

    /// <summary>
    /// Setup waits for every running installed copy, not only for the one that asked for the
    /// update: the directive must name the mutex the application holds.
    /// </summary>
    [Fact]
    public void InnoSetupScript_AsksToCloseEveryRunningInstalledCopy()
    {
        string[] lines = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "innosetup.iss"))
            .ReplaceLineEndings("\n")
            .Split('\n');

        Assert.Contains("AppMutex=" + UpdateSource.RunningMutexName, lines);
    }

    /// <summary>
    /// An MSI upgrade keeps a folder chosen at an earlier install, and a folder named on the
    /// command line or in the wizard still wins.
    /// </summary>
    /// <remarks>
    /// Reads the source only: the behaviour itself needs one install and one upgrade on a
    /// machine. The search fills a property of its own, because AppSearch writing
    /// INSTALLFOLDER would overwrite the command line, and both sides name the 64-bit view of
    /// HKLM, which the x64 package writes.
    /// </remarks>
    [Fact]
    public void Msi_RemembersTheInstallationFolderAcrossUpgrades()
    {
        XDocument product = XDocument.Load(Path.Combine(RepositoryRoot(), "installer", "Product.wxs"));
        XNamespace wix = "http://wixtoolset.org/schemas/v4/wxs";

        XElement stored = Assert.Single(
            product.Descendants(wix + "RegistryValue"),
            value => value.Attribute("Value")?.Value == "[INSTALLFOLDER]");
        XElement component = stored.Parent!;
        Assert.Equal("HKLM", stored.Attribute("Root")?.Value);
        Assert.Equal("yes", stored.Attribute("KeyPath")?.Value);
        Assert.Equal("always64", component.Attribute("Bitness")?.Value);
        Assert.Equal("INSTALLFOLDER", component.Parent?.Attribute("Id")?.Value);

        // A component of its own, installed by the feature: not tied to a shortcut.
        Assert.Empty(component.Elements(wix + "Shortcut"));
        Assert.Contains(
            product.Descendants(wix + "ComponentRef"),
            reference => reference.Attribute("Id")?.Value == component.Attribute("Id")?.Value);

        XElement search = Assert.Single(product.Descendants(wix + "RegistrySearch"));
        Assert.Equal(stored.Attribute("Root")?.Value, search.Attribute("Root")?.Value);
        Assert.Equal(stored.Attribute("Key")?.Value, search.Attribute("Key")?.Value);
        Assert.Equal(stored.Attribute("Name")?.Value, search.Attribute("Name")?.Value);
        Assert.Equal("always64", search.Attribute("Bitness")?.Value);

        string property = search.Parent!.Attribute("Id")!.Value;
        Assert.NotEqual("INSTALLFOLDER", property);
        Assert.Equal("yes", search.Parent!.Attribute("Secure")?.Value);

        XElement copy = Assert.Single(
            product.Descendants(wix + "SetProperty"),
            set => set.Attribute("Id")?.Value == "INSTALLFOLDER");
        Assert.Equal($"[{property}]", copy.Attribute("Value")?.Value);
        Assert.Equal("AppSearch", copy.Attribute("After")?.Value);
        Assert.Equal("both", copy.Attribute("Sequence")?.Value);
        Assert.Equal($"NOT INSTALLFOLDER AND {property}", copy.Attribute("Condition")?.Value);
    }

    /// <summary>
    /// The script carries accented French text, so it is saved as UTF-8 with a byte order mark.
    /// </summary>
    /// <remarks>
    /// Inno Setup decides the encoding of a script from its first bytes. A file without the
    /// mark is left to the compiler's own detection, which is a version-dependent guess;
    /// the mark says UTF-8 outright, so the French upgrade prompt does not depend on which
    /// compiler builds the installer. Every other text file of the repository is saved
    /// without a mark, so this one is pinned by name.
    /// </remarks>
    [Fact]
    public void InnoSetupScript_IsSavedAsUtf8WithByteOrderMark()
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "installer", "innosetup.iss"));

        Assert.True(
            bytes.Length >= Utf8ByteOrderMark.Length && bytes.AsSpan(0, Utf8ByteOrderMark.Length).SequenceEqual(Utf8ByteOrderMark),
            "installer/innosetup.iss holds accented French text and must start with the UTF-8 byte order mark (EF BB BF)");
    }

    /// <summary>
    /// Dependabot does not propose a WiX major update.
    /// </summary>
    /// <remarks>
    /// WiX 7 makes the person running it accept the Open Source Maintenance Fee EULA before any
    /// command, and accepting a license agreement is the owner's call. A pull request that bumps
    /// the pinned tool would put that acceptance behind a merge button.
    /// </remarks>
    [Fact]
    public void Dependabot_IgnoresMajorUpdatesOfWix()
    {
        string config = File.ReadAllText(Path.Combine(RepositoryRoot(), ".github", "dependabot.yml")).ReplaceLineEndings("\n");

        Assert.Matches(
            "(?m)^    ignore:\n(?:.*\n)*?      - dependency-name: \"wix\"\n        update-types:\n          - \"version-update:semver-major\"\n",
            config);
    }

    /// <summary>
    /// Dependabot opens its pull requests against the default branch.
    /// </summary>
    /// <remarks>
    /// No dev branch is kept between releases: a target-branch naming it leaves every
    /// ecosystem unchecked while the branch does not exist, and security updates ignore the key.
    /// </remarks>
    [Fact]
    public void Dependabot_TargetsTheDefaultBranch()
    {
        string config = File.ReadAllText(Path.Combine(RepositoryRoot(), ".github", "dependabot.yml"));

        Assert.Contains("package-ecosystem:", config, StringComparison.Ordinal);
        Assert.DoesNotContain("target-branch:", config, StringComparison.Ordinal);
    }

    /// <summary>
    /// An upgrade does not keep a seed file the new version no longer ships.
    /// </summary>
    /// <remarks>
    /// Inno Setup's [Files] only adds and overwrites, so the script deletes the shipped seed
    /// and packs before copying. The MSI needs no entry: its MajorUpgrade, on the default
    /// schedule, removes the previous product's files before the new ones are installed.
    /// </remarks>
    [Fact]
    public void Installers_DoNotKeepASeedFileAnUpgradeNoLongerShips()
    {
        string inno = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "innosetup.iss"));
        string wix = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "Product.wxs"));

        int installDelete = inno.IndexOf("[InstallDelete]", StringComparison.Ordinal);
        Assert.True(installDelete >= 0, "innosetup.iss needs an [InstallDelete] section");
        int nextSection = inno.IndexOf("\n[", installDelete + 1, StringComparison.Ordinal);
        string section = nextSection < 0 ? inno[installDelete..] : inno[installDelete..nextSection];

        Assert.Contains("Type: filesandordirs; Name: \"{app}\\data\\seed\\actions\"", section, StringComparison.Ordinal);
        Assert.Contains("Type: filesandordirs; Name: \"{app}\\data\\packs\"", section, StringComparison.Ordinal);
        Assert.Contains("<MajorUpgrade", wix, StringComparison.Ordinal);
    }

    /// <summary>
    /// Switching from the SelfContained edition to the Standard one does not keep the
    /// bundled WebView2 runtime, and the SelfContained installer does not delete its own.
    /// </summary>
    /// <remarks>
    /// [Files] only adds and overwrites, so a Standard install over a SelfContained one kept
    /// <c>runtimes\webview2</c>: a Fixed Version Runtime nothing updates, which the marker
    /// probe then read as the SelfContained edition.
    /// </remarks>
    [Fact]
    public void InnoSetupScript_StandardEditionRemovesALeftoverBundledRuntime()
    {
        string inno = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "innosetup.iss")).ReplaceLineEndings("\n");

        int installDelete = inno.IndexOf("[InstallDelete]", StringComparison.Ordinal);
        Assert.True(installDelete >= 0, "innosetup.iss needs an [InstallDelete] section");
        int nextSection = inno.IndexOf("\n[", installDelete + 1, StringComparison.Ordinal);
        string section = nextSection < 0 ? inno[installDelete..] : inno[installDelete..nextSection];

        const string entry = "Type: filesandordirs; Name: \"{app}\\runtimes\\webview2\"";
        int entryIndex = section.IndexOf(entry, StringComparison.Ordinal);
        Assert.True(entryIndex >= 0, "the [InstallDelete] section must remove {app}\\runtimes\\webview2");

        // The entry must sit inside a Standard-only preprocessor block: unconditional, it
        // would delete the runtime the SelfContained installer is about to lay down.
        int open = section.LastIndexOf("#if Variant == \"Standard\"", entryIndex, StringComparison.Ordinal);
        Assert.True(open >= 0, "the runtime removal must be guarded by #if Variant == \"Standard\"");
        int closeAfterOpen = section.IndexOf("#endif", open, StringComparison.Ordinal);
        Assert.True(closeAfterOpen > entryIndex, "the runtime removal must sit before the #endif that closes the Standard block");
    }

    /// <remarks>
    /// The Release-mode Build.ps1 used to fall back to the Standard edition in silence when
    /// runtimes\webview2 was missing, and every SelfContained installation then found no
    /// installer for its edition. The decision now lives in the gate module and is tested by
    /// scripts/Test-WebView2RuntimeGate.ps1; this pins that the silent fallback is gone.
    /// </remarks>
    [Fact]
    public void BuildScript_NoLongerDropsTheSelfContainedEditionInSilence()
    {
        string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "Build.ps1"));

        Assert.DoesNotContain("Falling back to Standard edition only", script, StringComparison.Ordinal);
        Assert.Contains("Resolve-WebView2RuntimeGate", script, StringComparison.Ordinal);
    }

    /// <remarks>
    /// An Inno Setup failure or a missing compiler was a yellow warning while a WiX failure
    /// was fatal, so a publish could ship a release without the one asset the in-app
    /// updater can use.
    /// </remarks>
    [Fact]
    public void BuildScript_TreatsAMissingInstallerAsFatalInReleaseMode()
    {
        string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "Build.ps1"));

        int fatalBranches = script.Split("a Release build cannot publish without its installer").Length - 1;
        Assert.True(fatalBranches >= 2, "both the compiler-missing and the compile-failed branches must be fatal in Release mode");
    }

    private static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, "Heimdall.slnx")))
            {
                return directory;
            }

            directory = Path.GetDirectoryName(directory);
        }

        throw new DirectoryNotFoundException($"Cannot find repository root from {AppContext.BaseDirectory}.");
    }
}
