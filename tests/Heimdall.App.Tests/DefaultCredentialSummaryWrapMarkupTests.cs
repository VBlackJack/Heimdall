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
/// The credential summary line wraps inside the space left of the export buttons instead of
/// running under them.
/// </summary>
public sealed class DefaultCredentialSummaryWrapMarkupTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void TheSummaryWraps_AndIsTheFillChildOfItsDockPanel()
    {
        XElement summary = ViewSource.NamedElement(Markup(), "TxtSummary");

        Assert.Equal("Wrap", (string?)summary.Attribute("TextWrapping"));
        Assert.Equal(Presentation + "DockPanel", summary.Parent!.Name);
        Assert.Same(summary, summary.Parent.Elements().Last());
        Assert.Null(summary.Attribute("DockPanel.Dock"));
    }

    private static XDocument Markup() =>
        XDocument.Load(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", "DefaultCredentialView.xaml"));
}
