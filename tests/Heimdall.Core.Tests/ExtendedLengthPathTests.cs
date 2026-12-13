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

public sealed class ExtendedLengthPathTests
{
    [Theory]
    [InlineData(@"\\?\UNC\srv\share\err.log", @"\\srv\share\err.log")]
    [InlineData(@"\\?\unc\srv\share\sub\err.log", @"\\srv\share\sub\err.log")]
    [InlineData(@"\\?\C:\Users\someone\AppData\Local\Heimdall\stderr.log", @"C:\Users\someone\AppData\Local\Heimdall\stderr.log")]
    [InlineData(@"C:\Temp\stderr.log", @"C:\Temp\stderr.log")]
    [InlineData(@"\\srv\share\stderr.log", @"\\srv\share\stderr.log")]
    [InlineData(@"relative\stderr.log", @"relative\stderr.log")]
    [InlineData("", "")]
    public void Strip_NormalizesExtendedLengthPrefixes(string input, string expected)
    {
        Assert.Equal(expected, ExtendedLengthPath.Strip(input));
    }

    [Fact]
    public void Strip_NullInput_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => ExtendedLengthPath.Strip(null!));
    }
}
