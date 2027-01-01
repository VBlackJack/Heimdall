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
/// A DataGrid column is in neither element tree, so it inherits no DataContext: a header bound to
/// the view model stays blank. The headers of the import previews come from the localizer.
/// </summary>
public sealed class ImportPreviewColumnHeaderMarkupTests
{
    [Theory]
    [InlineData("ImportSessionsPreviewDialog.xaml")]
    [InlineData("ImportKnownHostsDialog.xaml")]
    public void NoColumnHeader_IsBoundToTheDataContext(string fileName)
    {
        XDocument document = XDocument.Load(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Dialogs", fileName));
        List<XElement> columns = document.Descendants()
            .Where(element => element.Name.LocalName.EndsWith("Column", StringComparison.Ordinal)
                && element.Name.LocalName.StartsWith("DataGrid", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(columns);
        Assert.DoesNotContain(
            columns,
            column => column.Attribute("Header")?.Value.StartsWith("{Binding", StringComparison.Ordinal) == true);
    }
}
