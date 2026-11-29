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

using Heimdall.Core.Utilities;

namespace Heimdall.Core.Tests;

public sealed class LocalFileNameSafetyTests
{
    [Theory]
    [InlineData("a:b")]
    [InlineData("msg:2,S")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a\"b")]
    [InlineData("a|b")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("../x")]
    [InlineData("a?b")]
    [InlineData("a*b")]
    [InlineData("foo.")]
    [InlineData("foo ")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("aux")]
    [InlineData("AUX")]
    [InlineData("aux.c")]
    [InlineData("nul.txt")]
    [InlineData("nul .txt")]
    [InlineData("com1")]
    [InlineData("LPT9.log")]
    [InlineData("LPT\u00B9.log")]
    [InlineData("COM\u00B2")]
    [InlineData("CONIN$")]
    [InlineData("CONOUT$")]
    [InlineData("con")]
    [InlineData("prn.x.y")]
    public void IsSafe_UnsafeName_ReturnsFalse(string name)
    {
        Assert.False(LocalFileNameSafety.IsSafe(name));
    }

    [Theory]
    [InlineData("report.txt")]
    [InlineData("CONSOLE")]
    [InlineData("COM10")]
    [InlineData("COM0")]
    [InlineData("con-fig")]
    [InlineData(".bashrc")]
    [InlineData("a b")]
    [InlineData("nul_")]
    [InlineData("auxiliary.c")]
    public void IsSafe_OrdinaryName_ReturnsTrue(string name)
    {
        Assert.True(LocalFileNameSafety.IsSafe(name));
    }

    [Fact]
    public void IsSafe_Null_ReturnsFalse()
    {
        Assert.False(LocalFileNameSafety.IsSafe(null));
    }

    [Theory]
    [InlineData("x:y.txt", "x_y.txt")]
    [InlineData("a<b>c", "a_b_c")]
    [InlineData("../x", ".._x")]
    [InlineData("foo.", "foo._")]
    [InlineData("foo ", "foo _")]
    [InlineData("CON", "CON_")]
    [InlineData("aux.c", "aux_.c")]
    [InlineData("nul .txt", "nul_ .txt")]
    [InlineData("report.txt", "report.txt")]
    [InlineData("", "_")]
    public void Sanitize_ReturnsTheCleanedName(string name, string expected)
    {
        Assert.Equal(expected, LocalFileNameSafety.Sanitize(name));
    }

    [Theory]
    [InlineData("a:b")]
    [InlineData("CON.")]
    [InlineData("LPT\u00B3.")]
    [InlineData("CONIN$")]
    [InlineData("nul:")]
    [InlineData("..")]
    [InlineData("../x")]
    [InlineData("*")]
    public void Sanitize_AlwaysYieldsASafeName(string name)
    {
        Assert.True(LocalFileNameSafety.IsSafe(LocalFileNameSafety.Sanitize(name)));
    }
}
