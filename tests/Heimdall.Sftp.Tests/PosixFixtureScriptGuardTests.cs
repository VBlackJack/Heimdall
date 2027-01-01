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

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A script that a test puts in the search path is run only when its execute bit is set. The
/// shell of Git for Windows runs it without the bit; on Linux the search skips it and finds the
/// real tool, sudo included. So a source that holds a script has to set the bit.
/// </summary>
public sealed class PosixFixtureScriptGuardTests
{
    private const string Shebang = "\"#!/";

    // The two ways the fixtures set the bit: from the test process, or from the shell.
    private static readonly string[] BitSetters = ["File.SetUnixFileMode(", "chmod +x "];

    [Fact]
    public void ASourceThatHoldsAScript_SetsItsExecuteBit()
    {
        string project = Path.Combine(FindRepositoryRoot(), "tests", "Heimdall.Sftp.Tests");
        string[] sources = Directory.GetFiles(project, "*.cs")
            .Where(path => !string.Equals(Path.GetFileName(path), nameof(PosixFixtureScriptGuardTests) + ".cs", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains(Shebang, StringComparison.Ordinal))
            .ToArray();

        Assert.Contains(sources, path => Path.GetFileName(path) == nameof(PrivilegedSudoStreamingTests) + ".cs");
        Assert.Empty(sources
            .Where(path => !BitSetters.Any(File.ReadAllText(path).Contains))
            .Select(Path.GetFileName));
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Heimdall.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Heimdall.slnx was not found above the test output.");
    }
}
