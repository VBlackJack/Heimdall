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
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WpfBinding = System.Windows.Data.Binding;

namespace Heimdall.App.Views.Tools;

/// <summary>
/// Builds ordinal-bound <see cref="DataGridColumn"/> instances for tabular tool output grids
/// backed by a <see cref="DataTable"/> so special characters or numeric column headers never
/// break WPF property-path resolution.
/// </summary>
internal static class TabularResultColumns
{
    private const string TypedIndexerPath = "[(0)]";

    /// <summary>
    /// Creates one read-only text column per column in <paramref name="table"/>, bound by
    /// typed integer ordinal through the <see cref="DataRowView"/> indexer.
    /// </summary>
    /// <param name="table">The tabular data whose columns are rendered in a grid.</param>
    internal static IReadOnlyList<DataGridColumn> BuildResultColumns(DataTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        List<DataGridColumn> columns = new(table.Columns.Count);
        for (int index = 0; index < table.Columns.Count; index++)
        {
            string columnName = table.Columns[index].ColumnName;
            // Use a typed PropertyPath("[(0)]", index) so WPF invokes DataRowView.this[int]
            // directly without copying Row.ItemArray or letting DataRowView.this[string]
            // shadow ordinal 1 when column 0 is named "1".
            DataGridTextColumn column = new()
            {
                Header = columnName,
                Binding = new WpfBinding
                {
                    Path = new PropertyPath(TypedIndexerPath, index),
                    Mode = BindingMode.OneWay
                },
                SortMemberPath = columnName,
                CanUserSort = !columnName.Contains('[') && !columnName.Contains(']')
            };
            columns.Add(column);
        }

        return columns;
    }
}
