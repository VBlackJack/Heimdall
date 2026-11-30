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
/// Pins where the remote forward hint (<c>GatewayPorts</c>) is wired: the two dialogs bind its
/// visibility to the view model flag, and the server dialog gives it its text.
/// </summary>
public sealed class RemoteForwardGatewayPortsHintMarkupTests
{
    private const string HintKey = "NewTunnelRemoteGatewayPortsHint";

    [Theory]
    [InlineData("NewTunnelDialog.xaml")]
    [InlineData("HotPortForwardDialog.xaml")]
    public void TheDialogHint_IsShownThroughTheViewModelFlag(string file)
    {
        XDocument markup = XDocument.Load(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Dialogs", file));

        XElement hint = Assert.Single(
            markup.Descendants(),
            e => e.Name.LocalName == "TextBlock"
                && ((string?)e.Attribute("Text") ?? string.Empty).Contains(HintKey, StringComparison.Ordinal));

        string visibility = (string?)hint.Attribute("Visibility") ?? string.Empty;
        Assert.Contains("Binding ShowGatewayPortsHint", visibility, StringComparison.Ordinal);
    }

    [Fact]
    public void TheServerDialogHint_IsNamedAndGivenItsText()
    {
        XDocument markup = XDocument.Load(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Dialogs", "ServerDialog.xaml"));
        XName name = XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");

        Assert.Single(
            markup.Descendants(),
            e => e.Name.LocalName == "TextBlock" && (string?)e.Attribute(name) == "DlgSrv_RemoteGatewayPortsHint");

        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Views", "Dialogs", "ServerDialog.xaml.cs"),
            "private void ApplyLocalization(");

        SourceStatements.AssertStatementChain(
            logic,
            "DlgSrv_RemoteGatewayPortsHint.Text = _localizer[");
    }
}
