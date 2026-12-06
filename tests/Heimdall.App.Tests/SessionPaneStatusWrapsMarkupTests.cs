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
/// The status line of a session tab sits in a column of fixed maximum width: a long status must
/// wrap there instead of being cut off.
/// </summary>
public class SessionPaneStatusWrapsMarkupTests
{
    private const string StatusText =
        "{Binding Status, Converter={StaticResource SessionStatusToDisplayConverter}, NotifyOnTargetUpdated=True}";

    [Fact]
    public void TheStatusText_WrapsAndStaysCentered()
    {
        XDocument markup = XDocument.Load(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "SessionPaneControl.xaml"));

        XElement status = Assert.Single(markup.Descendants(), e => (string?)e.Attribute("Text") == StatusText);

        Assert.Equal("Wrap", (string?)status.Attribute("TextWrapping"));
        Assert.Equal("Center", (string?)status.Attribute("TextAlignment"));
    }
}
