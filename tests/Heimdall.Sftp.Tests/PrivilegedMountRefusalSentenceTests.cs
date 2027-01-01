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

using System.Diagnostics;
using System.Text;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A sudo delete refused because the folder holds a mount point says so on a line of its own that the
/// browser can read, while a failed mount check (no usable find) stays the generic refusal.
/// </summary>
public sealed class PrivilegedMountRefusalSentenceTests
{
    private const string Target = "/srv/shared/report";

    private const string ForeignDevice = "999999";

    private const int RefusedStatus = 73;

    private const string RefusingPrefix = "Refusing: ";

    private static string FolderScript()
        => PrivilegedWorkDirectoryTextTests.ScriptOf(PrivilegedFileCommands.BuildHeldDeleteBody(Target, recursive: true));

    private static bool HasLineStartingWith(string stderr, string prefix)
        => stderr.Split('\n').Any(line => line.StartsWith(prefix, StringComparison.Ordinal));

    [PosixShellFact]
    public async Task AnEntryThatIsAMountPoint_PrintsTheMountSentenceAtTheStartOfALine()
    {
        using var area = new Area();
        await area.ShellAsync("mkdir -p srv/entry/a && : > srv/entry/a/file");
        area.FakeTool("find", "echo " + ForeignDevice + "; exit 0\n");
        area.FakeTool(
            "stat",
            "if [ \"$1\" = \"-c\" ] && [ \"$2\" = \"%d\" ] && [ \"$3\" = \"--\" ]; then echo " + ForeignDevice + "; exit 0; fi\n");

        Run run = await area.RunAsync(FolderScript(), "srv/entry");

        Assert.Equal(RefusedStatus, run.ExitCode);
        Assert.True(
            HasLineStartingWith(run.Stderr, RefusingPrefix + PrivilegedFileCommands.MountPointRefusalSentence),
            "the mount point sentence is not at the start of a line.");
        Assert.True(PrivilegedFileCommands.HasMountRefusal(run.Stderr));
        Assert.Equal(EntryRefusalReason.Unverifiable, PrivilegedFileCommands.ParseEntryRefusalReason(run.Stderr));
    }

    [PosixShellFact]
    public async Task AFolderInsideOnAnotherFileSystem_PrintsTheOtherFileSystemSentenceAtTheStartOfALine()
    {
        using var area = new Area();
        await area.ShellAsync("mkdir -p srv/entry/a/b && : > srv/entry/a/b/file");
        area.FakeTool("find", "echo " + ForeignDevice + "; exit 0\n");

        Run run = await area.RunAsync(FolderScript(), "srv/entry");

        Assert.Equal(RefusedStatus, run.ExitCode);
        Assert.True(
            HasLineStartingWith(run.Stderr, RefusingPrefix + PrivilegedFileCommands.OtherFileSystemRefusalSentence),
            "the other file system sentence is not at the start of a line.");
        Assert.True(PrivilegedFileCommands.HasMountRefusal(run.Stderr));
        Assert.Equal(EntryRefusalReason.Unverifiable, PrivilegedFileCommands.ParseEntryRefusalReason(run.Stderr));
    }

    [PosixShellFact]
    public async Task AFindThatCannotListDevices_IsNotAMountRefusal()
    {
        using var area = new Area();
        await area.ShellAsync("mkdir -p srv/entry/a && : > srv/entry/a/file");
        area.FakeTool("find", "exit 1\n");

        Run run = await area.RunAsync(FolderScript(), "srv/entry");

        Assert.Equal(RefusedStatus, run.ExitCode);
        Assert.False(PrivilegedFileCommands.HasMountRefusal(run.Stderr), "a failed check was reported as a mount.");
        Assert.Equal(EntryRefusalReason.Unverifiable, PrivilegedFileCommands.ParseEntryRefusalReason(run.Stderr));
    }

    [Theory]
    [InlineData(PrivilegedFileCommands.MountPointRefusalSentence)]
    [InlineData(PrivilegedFileCommands.OtherFileSystemRefusalSentence)]
    public void TheParser_ReadsTheSentenceBehindLoginShellNoise(string sentence)
    {
        string stderr = string.Join(
            '\n',
            "Last login: Mon Nov 30 09:00:00 2026",
            PrivilegedFileCommands.EntryRefusedMarker + " " + PrivilegedFileCommands.RefusalReasonUnverifiable,
            RefusingPrefix + sentence,
            string.Empty);

        Assert.True(PrivilegedFileCommands.HasMountRefusal(stderr));
        Assert.Equal(EntryRefusalReason.Unverifiable, PrivilegedFileCommands.ParseEntryRefusalReason(stderr));
    }

    [Theory]
    [InlineData(PrivilegedFileCommands.MountPointRefusalSentence)]
    [InlineData(PrivilegedFileCommands.OtherFileSystemRefusalSentence)]
    public void TheParser_IgnoresTheSameTextInTheMiddleOfALine(string sentence)
    {
        string stderr = string.Join(
            '\n',
            PrivilegedFileCommands.EntryRefusedMarker + " " + PrivilegedFileCommands.RefusalReasonUnverifiable,
            "ls: cannot access 'x " + RefusingPrefix + sentence + "': No such file",
            string.Empty);

        Assert.False(PrivilegedFileCommands.HasMountRefusal(stderr));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Refusing: the folder could not be checked for mount points.")]
    public void TheParser_IsFalseWithoutTheSentence(string? stderr)
    {
        Assert.False(PrivilegedFileCommands.HasMountRefusal(stderr));
    }

    private sealed record Run(int ExitCode, string Stdout, string Stderr);

    private sealed class Area : IDisposable
    {
        private const int ProcessTimeoutSeconds = 60;

        private const string FakesVariable = "HEIMDALL_TEST_FAKES";

        private const string PrependFakes =
            "f=$" + FakesVariable + "; command -v cygpath >/dev/null 2>&1 && f=$(cygpath -u \"$f\"); "
            + "PATH=$f:$PATH; export PATH; exec \"$@\"";

        private readonly string root;

        private readonly string fakes;

        public Area()
        {
            root = Path.Combine(Path.GetTempPath(), "heimdall-mount-" + Guid.NewGuid().ToString("N"));
            fakes = Path.Combine(root, "fakebin");
            Directory.CreateDirectory(Path.Combine(root, "srv"));
            Directory.CreateDirectory(fakes);
        }

        // The Git for Windows launcher bin\sh.exe puts its own tool directory first in the search path; the
        // shell it starts, usr\bin\sh.exe, leaves the search path as given.
        private static string RealShell(string found)
        {
            string? directory = Path.GetDirectoryName(found);
            if (OperatingSystem.IsWindows() && directory is not null
                && string.Equals(Path.GetFileName(directory), "bin", StringComparison.OrdinalIgnoreCase))
            {
                string inner = Path.Combine(directory, "..", "usr", "bin", Path.GetFileName(found));
                if (File.Exists(inner))
                {
                    return Path.GetFullPath(inner);
                }
            }

            return found;
        }

        public bool Exists(string relative)
            => File.Exists(Path.Combine(root, relative)) || Directory.Exists(Path.Combine(root, relative));

        /// <summary>
        /// Puts a command first in the search path. It runs the given lines, then falls through to the
        /// real tool of the same name.
        /// </summary>
        public void FakeTool(string name, string lines)
        {
            string body = "#!/bin/sh\n" + lines
                + "me=$(dirname \"$0\"); IFS=:; for e in $PATH; do [ \"$e\" = \"$me\" ] && continue; "
                + "[ -x \"$e/" + name + "\" ] && exec \"$e/" + name + "\" \"$@\"; done; exit 127\n";
            string path = Path.Combine(fakes, name);
            File.WriteAllText(path, body, new UTF8Encoding(false));

            // Without the execute bit the search skips the fake and runs the real tool.
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        public Task<Run> ShellAsync(string script) => StartAsync(["-c", "umask 022; " + script], target: null);

        public Task<Run> RunAsync(string script, string target) => StartAsync(["-c", script, "sh"], target);

        private async Task<Run> StartAsync(string[] arguments, string? target)
        {
            string shell = RealShell(PosixShellFactAttribute.FindShell()!);
            var start = new ProcessStartInfo(shell)
            {
                WorkingDirectory = root,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            // The fake tools only apply to the script run, not to the set-up shell commands. They are put
            // first in the search path by a tiny outer shell, in the shell's own path syntax, so neither
            // the conversion of a Windows search path nor a launcher that prepends its own tool
            // directory (Git for Windows bin\sh.exe) can let a real tool win.
            string basePath = string.Join(
                Path.PathSeparator,
                Path.GetDirectoryName(shell),
                Environment.GetEnvironmentVariable("PATH"));
            start.Environment["PATH"] = basePath;
            if (target is not null)
            {
                start.Environment[FakesVariable] = fakes;
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add(PrependFakes);
                start.ArgumentList.Add("sh");
                start.ArgumentList.Add(shell);
            }

            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            if (target is not null)
            {
                start.ArgumentList.Add(target);
            }

            using Process process = Process.Start(start)!;
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            process.StandardInput.Close();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(ProcessTimeoutSeconds));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }

            await Task.WhenAll(stdout, stderr);
            return new Run(process.ExitCode, await stdout, await stderr);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // A temporary directory left behind is harmless.
            }
            catch (UnauthorizedAccessException)
            {
                // A temporary directory left behind is harmless.
            }
        }
    }
}
