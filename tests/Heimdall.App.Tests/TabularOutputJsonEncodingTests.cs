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

/// <summary>A JSON object written out again keeps the characters the program printed.</summary>
public sealed class TabularOutputJsonEncodingTests
{
    [Fact]
    public void FromJson_AnObject_KeepsAccentsApostrophesAndPlusSigns()
    {
        TabularOutput result = TabularOutput.FromJson("{\"name\":\"Fran\u00e7ois O'Neil, C++ & <Rust>\"}");

        Assert.Null(result.Table);
        Assert.Contains("Fran\u00e7ois O'Neil, C++ & <Rust>", result.Text, StringComparison.Ordinal);
    }
}
