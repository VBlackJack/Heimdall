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

using System.Data;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Controls;
using System.Xml.Linq;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.Views.Tools;
using WpfBinding = System.Windows.Data.Binding;

namespace Heimdall.App.Tests;

/// <summary>
/// Tabular result grids backed by a <see cref="System.Data.DataTable"/> must disable
/// <c>AutoGenerateColumns</c> and build ordinal-bound columns instead, so column names
/// containing dots, slashes, spaces, parentheses, or brackets still render their cell values.
/// </summary>
public sealed class TabularResultColumnsGuardTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData("Views/Tools/RecipeToolView.xaml")]
    [InlineData("Views/Tools/ExternalToolWrapperView.xaml")]
    public void ResultsGrid_DisablesAutoGenerateColumns(string relativePath)
    {
        string path = Path.Combine(
            ViewSource.RepoRoot(),
            "src",
            "Heimdall.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        XDocument markup = XDocument.Load(path);

        XElement resultsGrid = Assert.Single(
            markup.Descendants(Presentation + "DataGrid"),
            grid => string.Equals((string?)grid.Attribute(Xaml + "Name"), "ResultsGrid", StringComparison.Ordinal));

        string? autoGenerate = (string?)resultsGrid.Attribute("AutoGenerateColumns");
        Assert.Equal("False", autoGenerate);
    }

    [Fact]
    public void BuildResultColumns_BindsByOrdinalAndDisablesSortForBrackets()
    {
        RunOnStaThread(() =>
        {
            using DataTable table = new();
            table.Columns.Add("host.name");
            table.Columns.Add("kb/s");
            table.Columns.Add("Size (MB)");
            table.Columns.Add("a[0");

            IReadOnlyList<DataGridColumn> columns = TabularResultColumns.BuildResultColumns(table);

            Assert.Equal(4, columns.Count);
            string[] expectedNames = ["host.name", "kb/s", "Size (MB)", "a[0"];
            bool[] expectedSortable = [true, true, true, false];

            for (int index = 0; index < expectedNames.Length; index++)
            {
                DataGridTextColumn column = Assert.IsType<DataGridTextColumn>(columns[index]);
                WpfBinding binding = Assert.IsType<WpfBinding>(column.Binding);
                Assert.Equal("[(0)]", binding.Path.Path);
                int boundIndex = Assert.IsType<int>(Assert.Single(binding.Path.PathParameters));
                Assert.Equal(index, boundIndex);
                Assert.Equal(expectedNames[index], column.Header);
                Assert.Equal(expectedNames[index], column.SortMemberPath);
                Assert.Equal(expectedSortable[index], column.CanUserSort);
            }
        });
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception is not null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }
    }
}
