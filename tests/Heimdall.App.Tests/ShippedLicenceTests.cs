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
using System.Text.RegularExpressions;

namespace Heimdall.App.Tests;

/// <summary>
/// Every release carries the licence of Heimdall, the third-party notices and the licence
/// texts of what it redistributes. The test output receives the application's content files
/// as the publish folder does, and the ZIP, Inno Setup and the MSI all take that folder.
/// </summary>
public sealed partial class ShippedLicenceTests
{
    /// <summary>The rows of the vendored table in THIRD-PARTY-NOTICES.md, and the text of each.</summary>
    private static readonly (string Component, string Licence)[] VendoredLicences =
    [
        ("PuTTY `plink.exe`", "PuTTY-plink.txt"),
        ("gsudo `gsudo.exe`", "gsudo.txt"),
        ("draw.io embed", "draw.io.txt"),
        ("Microsoft Edge WebView2 SDK", "WebView2.txt"),
        ("xterm.js", "xterm.js.txt"),
        ("noVNC", "noVNC.txt"),
        ("pako", "pako.txt"),
        ("Milkdown editor bundle", "milkdown.txt"),
    ];

    [Theory]
    [InlineData("LICENSE")]
    [InlineData("THIRD-PARTY-NOTICES.md")]
    [InlineData("licenses/nuget-packages.txt")]
    [InlineData("licenses/dotnet-runtime.txt")]
    public void ApplicationOutput_CarriesTheLicenceFile(string relativePath)
    {
        Assert.True(
            File.Exists(Path.Combine(AppContext.BaseDirectory, relativePath)),
            $"{relativePath} does not ship with the application.");
    }

    [Fact]
    public void EveryVendoredComponentOfTheNotices_ShipsItsLicenceText()
    {
        string notices = File.ReadAllText(Path.Combine(FindRepoRoot(), "THIRD-PARTY-NOTICES.md"))
            .ReplaceLineEndings("\n");
        string table = notices[notices.IndexOf("## Vendored components", StringComparison.Ordinal)..];
        table = table[..table.IndexOf("\n### ", StringComparison.Ordinal)];
        List<string> components = [.. VendoredRow().Matches(table).Select(match => match.Groups[1].Value.Trim())];

        Assert.Equal(VendoredLicences.Length, components.Count);
        foreach (string component in components)
        {
            (string Component, string Licence) entry = Assert.Single(
                VendoredLicences,
                candidate => component.StartsWith(candidate.Component, StringComparison.Ordinal));
            string shipped = Path.Combine(AppContext.BaseDirectory, "licenses", entry.Licence);
            Assert.True(File.Exists(shipped), $"{component}: licenses/{entry.Licence} does not ship.");
        }
    }

    [Fact]
    public void EveryRedistributedPackage_IsNamedInThePackageLicences()
    {
        string lockPath = Path.Combine(FindRepoRoot(), "src", "Heimdall.App", "packages.lock.json");
        using JsonDocument locked = JsonDocument.Parse(File.ReadAllText(lockPath));
        List<string> packages = [.. locked.RootElement.GetProperty("dependencies")
            .EnumerateObject()
            .SelectMany(framework => framework.Value.EnumerateObject())
            .Where(package => package.Value.GetProperty("type").GetString() != "Project")
            .Select(package => package.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        string[] lines = File.ReadAllLines(Path.Combine(FindRepoRoot(), "licenses", "nuget-packages.txt"));

        Assert.NotEmpty(packages);
        List<string> unnamed = [.. packages.Where(package =>
            !lines.Any(line => line.StartsWith(package + " ", StringComparison.OrdinalIgnoreCase)))];
        Assert.True(unnamed.Count == 0, "No licence entry for: " + string.Join(", ", unnamed));
    }

    [GeneratedRegex(@"^\| (?!Component )([^|-][^|]*)\|", RegexOptions.Multiline)]
    private static partial Regex VendoredRow();

    private static string FindRepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Heimdall.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return directory ?? throw new DirectoryNotFoundException("Cannot find the repository root.");
    }
}
