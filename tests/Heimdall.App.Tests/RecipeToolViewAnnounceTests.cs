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

/// <summary>A cut output is said aloud, like the line that says how the run ended.</summary>
public sealed class RecipeToolViewAnnounceTests
{
    private const string ViewRelativePath = "src/Heimdall.App/Views/Tools/RecipeToolView.xaml";

    [Theory]
    [InlineData("TxtStatus")]
    [InlineData("TxtTruncation")]
    public void TheResultLine_IsAnnounced(string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement line = XDocument.Load(Path.Combine(ViewSource.RepoRoot(), ViewRelativePath))
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == name);

        Assert.Contains("NotifyOnTargetUpdated=True", (string?)line.Attribute("Text"), StringComparison.Ordinal);
        Assert.Equal("Polite", (string?)line.Attribute("AutomationProperties.LiveSetting"));
        Assert.Equal(
            "True",
            line.Attributes().Single(a => a.Name.LocalName == "LiveRegionBehavior.AnnounceOnTargetUpdated").Value);
    }
}
