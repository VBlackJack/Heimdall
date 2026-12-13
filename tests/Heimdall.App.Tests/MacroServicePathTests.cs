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
using Heimdall.App.Services;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

public sealed class MacroServicePathTests
{
    private const int OverMaxMacroIdLength = 129;

    private static string SampleDirectory() =>
        Path.Combine(Path.GetTempPath(), "heimdall-macro-path-tests");

    [Theory]
    [InlineData(@"..\servers")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveMacroFilePath_InvalidOrTraversalId_ThrowsArgumentException(string invalidId)
    {
        string dir = SampleDirectory();

        Assert.ThrowsAny<ArgumentException>(() => MacroService.ResolveMacroFilePath(dir, invalidId));
    }

    [Fact]
    public void ResolveMacroFilePath_OverMaxLengthId_ThrowsArgumentException()
    {
        string dir = SampleDirectory();
        string longId = new('a', OverMaxMacroIdLength);

        Assert.Throws<ArgumentException>(() => MacroService.ResolveMacroFilePath(dir, longId));
    }

    [Fact]
    public void ResolveMacroFilePath_GuidId_ReturnsJsonPathUnderDirectory()
    {
        string dir = SampleDirectory();
        string guid = Guid.NewGuid().ToString();

        string resolved = MacroService.ResolveMacroFilePath(dir, guid);

        Assert.Equal(Path.Combine(dir, $"{guid}.json"), resolved);
    }

    [Fact]
    public void ResolveMacroFilePath_LegacyNonGuidId_IsAllowed()
    {
        string dir = SampleDirectory();
        const string legacyId = "deploy-prod_01";

        string resolved = MacroService.ResolveMacroFilePath(dir, legacyId);

        Assert.Equal(Path.Combine(dir, $"{legacyId}.json"), resolved);
    }

    [Fact]
    public void ParseMacroFile_OverridesJsonIdWithFileBaseName()
    {
        string filePath = Path.Combine(SampleDirectory(), "x.json");
        const string json = """{"id":"..\\servers","name":"Sample"}""";

        TerminalMacro? macro = MacroService.ParseMacroFile(filePath, json);

        Assert.NotNull(macro);
        Assert.Equal("x", macro!.Id);
    }

    [Theory]
    [InlineData("..json")]
    [InlineData("...json")]
    public void ParseMacroFile_InvalidFileBaseName_ReturnsNull(string fileName)
    {
        string filePath = Path.Combine(SampleDirectory(), fileName);
        const string json = """{"id":"ok","name":"Sample"}""";

        TerminalMacro? macro = MacroService.ParseMacroFile(filePath, json);

        Assert.Null(macro);
    }

    [Fact]
    public void ParseMacroFile_OverMaxLengthBaseName_ReturnsNull()
    {
        string filePath = Path.Combine(SampleDirectory(), new string('a', OverMaxMacroIdLength) + ".json");
        const string json = """{"id":"ok","name":"Sample"}""";

        TerminalMacro? macro = MacroService.ParseMacroFile(filePath, json);

        Assert.Null(macro);
    }
}
