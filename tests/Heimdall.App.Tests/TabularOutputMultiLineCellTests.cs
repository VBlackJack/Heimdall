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
using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>A quoted CSV cell may hold a line break; a stray quote inside a cell may not open one.</summary>
public sealed class TabularOutputMultiLineCellTests
{
    [Fact]
    public void FromCsv_AQuotedCellWithLineBreaks_StaysOneCell()
    {
        TabularOutput result = TabularOutput.FromCsv("a,b\r\n\"one\r\n\r\n\"\"two\"\"\",x\r\n");

        Assert.NotNull(result.Table);
        DataRow row = Assert.Single(result.Table.Rows.Cast<DataRow>());
        Assert.Equal("one\n\n\"two\"", Assert.IsType<string>(row[0]).ReplaceLineEndings("\n"));
        Assert.Equal("x", row[1]);
    }

    [Fact]
    public void FromCsv_StrayQuotesInUnquotedCells_DoNotMergeTheirRows()
    {
        TabularOutput result = TabularOutput.FromCsv("a,b\r\n24\" screen,x\r\n19\" screen,y\r\n");

        Assert.NotNull(result.Table);
        Assert.Equal(2, result.Table.Rows.Count);
    }

    [Fact]
    public void FromCsv_AQuoteNeverClosed_KeepsTheLinesAsRows()
    {
        TabularOutput result = TabularOutput.FromCsv("a,b\r\n\"one,x\r\ntwo,y\r\n");

        Assert.NotNull(result.Table);
        Assert.Equal(2, result.Table.Rows.Count);
        Assert.Equal("two", result.Table.Rows[1][0]);
    }
}
