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
using System.Xml.Linq;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The Alt requirement for access keys is set on the two windows that host sessions and on no
/// other window: a dialog keeps its plain letter shortcuts.
/// </summary>
public sealed class AccessKeyAltGateMarkupTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string GateAttribute = "AccessKeyAltGateBehavior.RequireAlt";

    [Theory]
    [InlineData("MainWindow.xaml")]
    [InlineData("Views/FloatingSessionWindow.xaml")]
    public void SessionHostingWindow_RequiresAlt(string relative)
    {
        XDocument document = XDocument.Load(Path.Combine(SourceRoot(), relative));

        XElement root = document.Root!;
        Assert.Equal(Presentation + "Window", root.Name);
        Assert.Equal("True", GateValue(root));
    }

    [Fact]
    public void NoOtherMarkupFile_SetsTheGate()
    {
        string[] allowed = ["MainWindow.xaml", Path.Combine("Views", "FloatingSessionWindow.xaml")];
        string root = SourceRoot();

        string[] withGate = [.. Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => XDocument.Load(path).Descendants().Any(element => GateValue(element) is not null))
            .Select(path => Path.GetRelativePath(root, path))
            .Order(StringComparer.Ordinal)];

        Assert.Equal(allowed.Order(StringComparer.Ordinal), withGate);
    }

    private static string? GateValue(XElement element) => element.Attributes()
        .FirstOrDefault(attribute => attribute.Name.LocalName == GateAttribute)?.Value;

    private static string SourceRoot() => Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App");
}
