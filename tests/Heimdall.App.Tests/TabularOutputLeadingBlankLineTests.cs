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

using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>The header of a CSV output is its first line that holds something.</summary>
public sealed class TabularOutputLeadingBlankLineTests
{
    // The shape typeperf.exe prints: an empty line, then the header. The machine name is replaced.
    private const string TypeperfOutput =
        "\r\n\"(PDH-CSV 4.0)\",\"\\\\HOST\\Memory\\Available MBytes\"\r\n\"01/01/2027 16:15:48.989\",\"12575.000000\"\r\n";

    [Fact]
    public void FromCsv_ALeadingEmptyLine_IsNotTheHeader()
    {
        TabularOutput result = TabularOutput.FromCsv(TypeperfOutput);

        Assert.NotNull(result.Table);
        Assert.Equal(2, result.Table.Columns.Count);
        Assert.Equal("(PDH-CSV 4.0)", result.Table.Columns[0].ColumnName);
        Assert.Equal("12575.000000", Assert.Single(result.Table.Rows.Cast<System.Data.DataRow>())[1]);
    }
}
