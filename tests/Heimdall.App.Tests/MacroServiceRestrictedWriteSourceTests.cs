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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Xunit;

namespace Heimdall.App.Tests;

/// <summary>
/// A macro can hold typed commands: the store creates its directory and writes its file through
/// the restricted writer. Read from source because the store resolves the application data root
/// when the type loads.
/// </summary>
public sealed class MacroServiceRestrictedWriteSourceTests
{
    private const string SaveSignature = "public static async Task SaveMacroAsync(TerminalMacro macro)";
    private const string EnsureSignature = "private static void EnsureMacroDirectory()";

    private static string Source() => SourceStatements.Logic("src", "Heimdall.App", "Services", "MacroService.cs");

    [Fact]
    public void TheSave_CreatesTheDirectoryRestricted_ThenWritesTheFileAtomicallyRestricted()
    {
        string save = SourceStatements.Method(Source(), SaveSignature);

        SourceStatements.AssertStatementChain(save, "EnsureMacroDirectory();");
        SourceStatements.AssertStatementChain(save, "await SecureFileWriter.WriteAllTextAtomicAsync(filePath, json)");
        Assert.DoesNotContain("File.WriteAllTextAsync", save, StringComparison.Ordinal);
        Assert.DoesNotContain("Directory.CreateDirectory", save, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMissingDirectory_IsCreatedThroughTheRestrictedHelper()
    {
        string ensure = SourceStatements.Method(Source(), EnsureSignature);

        Assert.Contains("SecureFileWriter.CreateRestrictedDirectory(MacroDirectory);", ensure, StringComparison.Ordinal);
        Assert.DoesNotContain("Directory.CreateDirectory", ensure, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLogs_NameTheFileOnly()
    {
        // The raw text: the logs are string literals, which the blanked source does not keep.
        string source = File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Services", "MacroService.cs"));

        Assert.DoesNotContain("macro.Name", source, StringComparison.Ordinal);
        Assert.DoesNotContain("{file}", source, StringComparison.Ordinal);
    }
}
