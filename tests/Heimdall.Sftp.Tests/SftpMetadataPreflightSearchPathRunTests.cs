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

using System.Text;
using Heimdall.Core.Logging;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// The preflight finds its tools in a fixed list of directories, not on the PATH of the remote
/// account. On Debian an ordinary user has no <c>sbin</c> directory on it, so <c>getcap</c> was
/// reported missing and every replacement was refused.
/// </summary>
/// <remarks>
/// The tests run the real <see cref="SftpMetadataPreflight.Build"/> output in a real shell. The one
/// thing they change is the constant: it is replaced, in the text, by a directory that holds fake
/// tools, so a fake can answer where the real directories cannot be written to.
/// </remarks>
public sealed class SftpMetadataPreflightSearchPathRunTests
{
    private const string Target = "srv/present.txt";

    private const string CleanTool = "#!/bin/sh\nexit 0\n";

    private const string UidTool = "#!/bin/sh\necho 1000\nexit 0\n";

    [PosixShellFact]
    public async Task TheToolsAreFoundInTheTrustedDirectory_EvenWhenTheSessionPathHasNone()
    {
        using LoginShellTree tree = new();
        tree.Write(Target, "x");
        string trusted = TrustedDirectory(tree, includeGetcap: true);

        ShellRun run = await tree.RunAsync(LoginShells.PosixShellName, PreflightWithTrusted(trusted));

        // Every tool comes from the trusted directory alone: none of them is on the session path.
        Assert.True(run.ExitCode == 0, run.Describe());
    }

    [PosixShellFact]
    public async Task AToolOnTheSessionPath_IsNeverRun()
    {
        using LoginShellTree tree = new();
        tree.Write(Target, "x");
        string trusted = TrustedDirectory(tree, includeGetcap: true);
        string marker = Path.Combine(tree.Root, "hostile-ran");
        string hostile = tree.CreateScriptDirectory(
            "getcap",
            "#!/bin/sh\n: > '" + ToShellPath(marker) + "'\necho 'cap_net_raw=ep'\nexit 0\n");

        ShellRun run = await tree.RunAsync(
            LoginShells.PosixShellName,
            PreflightWithTrusted(trusted),
            prependPath: hostile);

        // The hostile getcap reports a capability: had it been run, the status would be the
        // capabilities one and the marker would exist.
        Assert.True(run.ExitCode == 0, run.Describe());
        Assert.False(tree.Exists("hostile-ran"), "the getcap of the session path was run");
    }

    [PosixShellFact]
    public async Task ATrustedDirectoryWithoutGetcap_IsToolingUnavailable_EvenWhenTheSessionPathHasOne()
    {
        using LoginShellTree tree = new();
        tree.Write(Target, "x");
        string trusted = TrustedDirectory(tree, includeGetcap: false);
        string clean = tree.CreateScriptDirectory("getcap", CleanTool);

        ShellRun run = await tree.RunAsync(
            LoginShells.PosixShellName,
            PreflightWithTrusted(trusted),
            prependPath: clean);

        // The session path is not a fallback: a tool missing from the fixed directories is
        // missing, the question is unanswered, and an unanswered question is a refusal.
        Assert.True(
            run.ExitCode == SftpMetadataPreflight.ToolingStatus,
            run.Describe());
    }

    [Fact]
    public void ThePathIsAssignedBeforeAnyToolIsLookedUp_AndFromTheConstantAlone()
    {
        string command = SftpMetadataPreflight.Build("/srv/app/agent");

        Assert.Equal(1, Occurrences(command, SftpMetadataPreflight.TrustedSearchPath));

        // The assignment is the first statement of the script, inside it rather than an env argument.
        Assert.StartsWith("env LC_ALL=C sh -c 'PATH=", command, StringComparison.Ordinal);

        int assignment = command.IndexOf("PATH=", StringComparison.Ordinal);
        int constant = command.IndexOf(SftpMetadataPreflight.TrustedSearchPath, StringComparison.Ordinal);
        int firstLookup = command.IndexOf("command -v", StringComparison.Ordinal);
        int firstTest = command.IndexOf($"exit {SftpMetadataPreflight.NoExistingTargetStatus}", StringComparison.Ordinal);

        Assert.True(assignment >= 0 && assignment < constant, "the constant is what PATH is set to");
        Assert.True(constant < firstTest, "the path is set before the destination is looked at");
        Assert.True(constant < firstLookup, "the path is set before the first tool lookup");

        // Functions inherited from the environment of the session are dropped before any tool is
        // called, so a function named like a tool cannot answer in its place.
        int unset = command.IndexOf("unset -f getcap getfattr getfacl stat id printf command 2>/dev/null;", StringComparison.Ordinal);
        Assert.True(unset > constant && unset < firstLookup, "exported functions are dropped before the first lookup");
    }

    [Fact]
    public void TheTrustedPath_IsTheExactFixedList_SystemDirectoriesFirst()
    {
        Assert.Equal(
            "/usr/sbin:/usr/bin:/sbin:/bin:/usr/local/sbin:/usr/local/bin",
            SftpMetadataPreflight.TrustedSearchPath);

        string[] entries = SftpMetadataPreflight.TrustedSearchPath.Split(':');
        Assert.All(entries, entry => Assert.StartsWith("/", entry, StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => entry == "." || entry.Contains("..", StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => entry.StartsWith("/home", StringComparison.Ordinal)
            || entry.StartsWith("/tmp", StringComparison.Ordinal)
            || entry.StartsWith("/root", StringComparison.Ordinal));

        // /usr/local is appended, never first, so a tool put there cannot shadow a system one.
        int firstLocal = Array.FindIndex(entries, entry => entry.StartsWith("/usr/local", StringComparison.Ordinal));
        int lastSystem = Array.FindLastIndex(entries, entry => !entry.StartsWith("/usr/local", StringComparison.Ordinal));
        Assert.True(firstLocal > lastSystem, "every system directory comes before /usr/local");
    }

    private static string PreflightWithTrusted(string trustedDirectory)
    {
        string command = SftpMetadataPreflight.Build(Target);
        Assert.Equal(1, Occurrences(command, SftpMetadataPreflight.TrustedSearchPath));

        string shellDirectory = ToShellPath(trustedDirectory);
        Assert.DoesNotContain("'", shellDirectory, StringComparison.Ordinal);
        Assert.DoesNotContain("!", shellDirectory, StringComparison.Ordinal);
        Assert.DoesNotContain(" ", shellDirectory, StringComparison.Ordinal);

        return command.Replace(SftpMetadataPreflight.TrustedSearchPath, shellDirectory, StringComparison.Ordinal);
    }

    // Clean answers for every tool the probe calls; the uid tools agree, so the ownership check passes.
    private static string TrustedDirectory(LoginShellTree tree, bool includeGetcap)
    {
        string directory = Path.Combine(tree.Root, "trusted-bin");
        Directory.CreateDirectory(directory);
        if (includeGetcap)
        {
            WriteTool(directory, "getcap", CleanTool);
        }

        WriteTool(directory, "getfattr", CleanTool);
        WriteTool(directory, "getfacl", CleanTool);
        WriteTool(directory, "stat", UidTool);
        WriteTool(directory, "id", UidTool);
        return directory;
    }

    private static void WriteTool(string directory, string name, string script)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, script, new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // The shell reads a POSIX path: on Windows the Git shell takes /c/dir for C:\dir.
    private static string ToShellPath(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        string full = Path.GetFullPath(path);
        return "/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
    }

    private static int Occurrences(string text, string fragment)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(fragment, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += fragment.Length;
        }

        return count;
    }
}

/// <summary>
/// The global <see cref="FileLogger"/> has one instance, so the class that re-points it runs alone.
/// </summary>
[CollectionDefinition(SftpPreflightLogCollection.Name, DisableParallelization = true)]
public sealed class SftpPreflightLogCollection
{
    public const string Name = "SFTP preflight log file";
}

/// <summary>
/// A refused replacement leaves one line in the log: the verdict and the exit status, nothing the
/// server said and no path.
/// </summary>
[Collection(SftpPreflightLogCollection.Name)]
public sealed class SftpBrowserMetadataPreflightRefusalLogTests : IDisposable
{
    private const string Destination = "/srv/app/agent";

    private const string RemoteDiagnostic = "getcap: alice-secret-account: Permission denied";

    private readonly string _logDirectory;

    public SftpBrowserMetadataPreflightRefusalLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-preflight-log-{Guid.NewGuid():N}");
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A temporary directory left behind is harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    [Fact]
    public async Task ARefusalForAMissingTool_IsLoggedOnce_WithTheVerdictAndTheStatusOnly()
    {
        using SftpBrowser browser = new(new ScriptedRunner(SftpMetadataPreflight.ToolingStatus));

        await Assert.ThrowsAsync<SftpMetadataPreservationException>(
            () => browser.EnsureReplacementPreservesMetadataAsync(Destination, CancellationToken.None));

        FileLogger.Flush();
        string path = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
        string[] lines = File.ReadAllLines(path)
            .Where(line => line.Contains("metadata preflight refused the replacement", StringComparison.Ordinal))
            .ToArray();

        string line = Assert.Single(lines);
        Assert.Contains("ToolingUnavailable", line, StringComparison.Ordinal);
        Assert.Contains("exit 14", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Destination, line, StringComparison.Ordinal);
        Assert.DoesNotContain("alice-secret-account", line, StringComparison.Ordinal);
        Assert.Contains("[WARN]", line, StringComparison.Ordinal);
    }

    private sealed class ScriptedRunner(int status) : ISftpExecCommandRunner
    {
        public Task<SftpExecResult> ExecuteAsync(string command, CancellationToken ct)
            => Task.FromResult(new SftpExecResult(status, RemoteDiagnostic));
    }
}
