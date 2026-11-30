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

using System.Globalization;
using System.IO;
using System.Xml.Linq;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Xunit;

namespace Heimdall.App.Tests;

/// <summary>
/// The two tunnel grids of the main window show the local bind address and the gateway route, sort
/// the local column by its port, and keep that column wide enough for an address with a port.
/// </summary>
public sealed class TunnelGridColumnsMarkupTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XElement Column(string name)
    {
        XDocument main = XDocument.Load(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml"));
        return main.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == name);
    }

    // Mutants: the binding back to LocalPort (the address is lost); SortMemberPath removed (the
    // column then sorts the text "127.0.0.2:8080" before "9000").
    [Theory]
    [InlineData("Mw_TpColLocal")]
    [InlineData("Mw_TunnelsColLocalPort")]
    public void TheLocalColumn_ShowsTheEndpointAndSortsByThePort(string name)
    {
        XElement column = Column(name);

        Assert.Equal("{Binding LocalDisplay}", (string?)column.Attribute("Binding"));
        Assert.Equal("LocalPort", (string?)column.Attribute("SortMemberPath"));
    }

    // Mutant: the width put back to 60 / 90. A number, because the localized width test parses it.
    [Theory]
    [InlineData("Mw_TpColLocal")]
    [InlineData("Mw_TunnelsColLocalPort")]
    public void TheLocalColumn_IsWideEnoughForAnAddressWithAPort(string name)
    {
        string width = (string)Column(name).Attribute("Width")!;

        Assert.True(double.TryParse(width, NumberStyles.Float, CultureInfo.InvariantCulture, out double value), width);
        Assert.True(value >= 110, width);
    }

    // Mutant: the binding back to ServerName (a degraded row shows the profile name, an active row the host).
    [Theory]
    [InlineData("Mw_TpColGateway")]
    [InlineData("Mw_TunnelsColGateway")]
    public void TheGatewayColumn_ShowsTheGatewayRoute(string name)
    {
        Assert.Equal("{Binding GatewayDisplay}", (string?)Column(name).Attribute("Binding"));
    }
}
