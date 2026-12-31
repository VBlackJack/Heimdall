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
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// Statements that the documentation and a few code comments once made and that the code
/// contradicts. Each row is a sentence fragment that must not come back.
/// </summary>
public sealed class DocumentationClaimGuardTests
{
    private static readonly Regex LineWrap = new(@"\r?\n[ \t]*(///?[ \t]*)?", RegexOptions.Compiled);

    [Theory]
    [InlineData("docs/TROUBLESHOOTING.md", "user:password@host")]
    [InlineData("docs/fr/TROUBLESHOOTING.md", "user:password@host")]
    [InlineData("docs/TROUBLESHOOTING.md", "QuickConnectOverlay.xaml.cs")]
    [InlineData("docs/fr/TROUBLESHOOTING.md", "QuickConnectOverlay.xaml.cs")]
    [InlineData("docs/TROUBLESHOOTING.md", "CitrixStoreBrowsePath")]
    [InlineData("docs/fr/TROUBLESHOOTING.md", "CitrixStoreBrowsePath")]
    [InlineData("docs/TROUBLESHOOTING.md", "cdn.jsdelivr.net")]
    [InlineData("docs/fr/TROUBLESHOOTING.md", "cdn.jsdelivr.net")]
    [InlineData("docs/TROUBLESHOOTING.md", "Settings > X11 Server Path")]
    [InlineData("docs/fr/TROUBLESHOOTING.md", "Settings > X11 Server Path")]
    [InlineData("docs/TROUBLESHOOTING.md", "not yet implemented")]
    [InlineData("docs/fr/TROUBLESHOOTING.md", "non encore impl\u00e9ment\u00e9e")]
    [InlineData("docs/TROUBLESHOOTING.md", "default: 500ms")]
    [InlineData("docs/fr/TROUBLESHOOTING.md", "par d\u00e9faut : 500 ms")]
    [InlineData("docs/SECURITY.md", "running under the **same** Windows user")]
    [InlineData("docs/fr/SECURITY.md", "sous le **m\u00eame** utilisateur Windows")]
    [InlineData("src/Heimdall.Ssh/Pageant/PageantClient.cs", "even running under the same user")]
    [InlineData("README.md", "~267 MB")]
    [InlineData("README.fr.md", "~267 Mo")]
    [InlineData("docs/ARCHITECTURE.md", "~397 MB")]
    [InlineData("docs/fr/ARCHITECTURE.md", "397 Mo")]
    [InlineData("docs/ARCHITECTURE.md", "released only after new connection")]
    [InlineData("docs/fr/ARCHITECTURE.md", "seulement apr\u00e8s le succ\u00e8s de la nouvelle connexion")]
    [InlineData("docs/fr/ARCHITECTURE.md", "\u00e9tat n'est lib\u00e9r\u00e9 qu'apr\u00e8s")]
    [InlineData("docs/FEATURES.md", "releases old tunnel/state only after")]
    [InlineData("docs/fr/FEATURES.md", "ne lib\u00e8re l'ancien tunnel/\u00e9tat qu'une fois")]
    [InlineData("src/Heimdall.App/Services/SplitService.cs", "to defer cleanup until after")]
    [InlineData("docs/FEATURES.md", "any local edits made to them")]
    [InlineData("docs/fr/FEATURES.md", "les modifications locales qui leur ont \u00e9t\u00e9 apport\u00e9es")]
    [InlineData("docs/FEATURES.md", "other than SSH or RDP")]
    [InlineData("docs/fr/FEATURES.md", "autre que SSH ou RDP")]
    [InlineData("docs/FEATURES.md", "F2 or Ctrl+E")]
    [InlineData("docs/fr/FEATURES.md", "F2 ou Ctrl+E")]
    [InlineData("docs/FEATURES.md", "Settings > Import")]
    [InlineData("docs/fr/FEATURES.md", "Param\u00e8tres > Import")]
    [InlineData("docs/FEATURES.md", "Settings \u2192 Import")]
    [InlineData("docs/fr/FEATURES.md", "Settings -> Import")]
    [InlineData("docs/SETTINGS-FAQ.md", "Windows opens the file with")]
    [InlineData("docs/fr/SETTINGS-FAQ.md", "Windows ouvre le fichier avec")]
    [InlineData("docs/ARCHITECTURE.md", "SelfServicePlugin\\")]
    [InlineData("docs/fr/ARCHITECTURE.md", "SelfServicePlugin\\")]
    [InlineData("docs/ARCHITECTURE.md", "~436 MB")]
    [InlineData("docs/fr/ARCHITECTURE.md", "436 Mo")]
    [InlineData("src/Heimdall.Ssh/Pageant/SecurityAttributesFactory.cs", "blocking same-session")]
    public void AFalseStatementDoesNotComeBack(string relativePath, string falseClaim)
    {
        string path = Path.Combine(ViewSource.RepoRoot(), relativePath);

        // Wrapped lines are joined so that a claim cut by a line break is still found.
        string text = LineWrap.Replace(File.ReadAllText(path), " ");

        Assert.DoesNotContain(falseClaim, text, StringComparison.Ordinal);
    }
}
