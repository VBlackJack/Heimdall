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

using System.Reflection;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// Runs the privileged write with a <c>sync</c> older than coreutils 8.24, which has no <c>-f</c>,
/// placed first on the command search path.
/// </summary>
public sealed class PrivilegedOldCoreutilsWriteRunTests
{
    private const string Target = "srv/out.txt";

    // The longest argument the Windows build of the shell takes; it silently cuts the rest. The
    // run tests of the work directory pass their preamble and the whole write script as one.
    private const int WindowsShellArgumentLimit = 8186;

    // What the old sync prints: no --file-system in the help, and a refusal of -f.
    private const string OldSync =
        "#!/bin/sh\n"
        + "case \"$1\" in\n"
        + "--help) echo 'Usage: sync [OPTION]'; exit 0;;\n"
        + "-f) echo \"sync: invalid option -- 'f'\" >&2; exit 1;;\n"
        + "esac\n"
        + "echo global >> \"$HEIMDALL_LOG/global-sync\"\n";

    private const string LoggingDd =
        "#!/bin/sh\n"
        + "echo \"$*\" >> \"$HEIMDALL_LOG/dd\"\n"
        // Drops this script's own folder, the first of the search path, to reach the real dd.
        + "PATH=${PATH#*:}\n"
        + "exec dd \"$@\"\n";

    private const string FailingDd =
        "#!/bin/sh\n"
        + "echo 'dd: fsync failed for payload: Input/output error' >&2\n"
        + "exit 1\n";

    [PosixShellFact]
    public async Task Write_WithoutSyncFileSystemOption_FlushesThePayloadAloneAndPublishes()
    {
        using var tree = new LoginShellTree();
        string bin = tree.CreateScriptDirectory("sync", OldSync);
        AddScript(bin, "dd", LoggingDd);

        ShellRun run = await WriteAsync(tree, bin);

        Assert.True(run.ExitCode == 0, run.Describe());
        Assert.Equal("new-content", tree.Read(Target));
        Assert.Equal("if=/dev/null of=payload conv=notrunc,fsync", tree.Read("dd").Trim());
        Assert.False(tree.Exists("global-sync"), "a sync of every disk ran.");
    }

    [PosixShellFact]
    public async Task Write_WithoutSyncFileSystemOption_AFailedFlushFailsTheWriteAndSaysWhy()
    {
        using var tree = new LoginShellTree();
        string bin = tree.CreateScriptDirectory("sync", OldSync);
        AddScript(bin, "dd", FailingDd);

        ShellRun run = await WriteAsync(tree, bin);

        Assert.True(run.ExitCode != 0, run.Describe());
        Assert.Contains("Input/output error", run.Describe(), StringComparison.Ordinal);
        Assert.False(tree.Exists(Target), "a payload that was not flushed was published.");
    }

    [Fact]
    public void TheWriteScript_StillFitsTheShellTheRunTestsUse()
    {
        string preamble = (string)typeof(PrivilegedWorkDirectoryRunTests)
            .GetField("Preamble", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetRawConstantValue()!;
        string script = PrivilegedWorkDirectoryTextTests.ScriptOf(
            PrivilegedFileCommands.BuildAtomicWriteBody(Target, overwrite: false));

        int length = preamble.Length + script.Length;

        Assert.True(
            length <= WindowsShellArgumentLimit,
            $"{length} characters; the shell cuts the argument after {WindowsShellArgumentLimit}.");
    }

    private static void AddScript(string directory, string name, string script)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static Task<ShellRun> WriteAsync(LoginShellTree tree, string bin)
    {
        tree.Write("srv/input", "new-content");
        return tree.RunAsync(
            LoginShells.PosixShellName,
            "HEIMDALL_LOG=$PWD; export HEIMDALL_LOG; "
            + PrivilegedFileCommands.BuildAtomicWriteBody(Target) + " < srv/input",
            prependPath: bin);
    }
}
