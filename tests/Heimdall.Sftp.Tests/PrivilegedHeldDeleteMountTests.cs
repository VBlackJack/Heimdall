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
/// The sudo delete of a folder never crosses onto another file system: a mount point at the entry or
/// anywhere in its tree refuses the whole delete before anything is removed. The text tests read the
/// script; the run tests execute it under a POSIX <c>sh</c> with a fake <c>find</c> or <c>stat</c>
/// that reports a foreign device number.
/// </summary>
public sealed class PrivilegedHeldDeleteMountTests
{
    private const string Target = "/srv/shared/report";

    private const string ForeignDevice = "999999";

    private const int RefusedStatus = 73;

    private static string FolderScript()
        => PrivilegedWorkDirectoryTextTests.ScriptOf(PrivilegedFileCommands.BuildHeldDeleteBody(Target, recursive: true));

    [Fact]
    public void FolderDelete_StaysOnOneFileSystemAndChecksTheWholeTreeFirst()
    {
        string script = FolderScript();

        int check = script.IndexOf("-type d -printf", StringComparison.Ordinal);
        int removal = script.IndexOf("rm -rf --one-file-system -- \"./$name\"", StringComparison.Ordinal);

        Assert.True(check > 0, "the tree is not checked for other file systems.");
        Assert.True(check < removal, "the check does not come before the removal.");
        Assert.Contains("the folder is a mount point.", script, StringComparison.Ordinal);
        Assert.Contains("a folder inside is on another file system.", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FolderDelete_ChecksThatFindExistsBeforeAnythingElseOfTheTreeCheck()
    {
        string script = FolderScript();

        int probe = script.IndexOf("command -v find", StringComparison.Ordinal);
        int missing = probe < 0 ? -1 : script.IndexOf("exit 77; }", probe, StringComparison.Ordinal);
        int device = script.IndexOf("edev=$(stat -c %d --", StringComparison.Ordinal);

        Assert.True(probe > 0 && missing > probe, "the find probe has no exit 77 answer.");
        Assert.True(device > missing, "the entry is measured before find is known to exist.");
    }

    [PosixShellFact]
    public async Task FolderDelete_RefusesTheWholeTreeWhenFindCannotListDevices()
    {
        using var area = new Area();
        await area.ShellAsync("mkdir -p srv/entry/a && : > srv/entry/a/file && : > srv/entry/top");

        // A find without -printf (BusyBox) fails; the delete is refused, not run unchecked.
        area.FakeTool("find", "exit 1\n");

        Run run = await area.RunAsync(FolderScript(), "srv/entry");

        Assert.Equal(RefusedStatus, run.ExitCode);
        Assert.Contains(PrivilegedFileCommands.EntryRefusedMarker + " " + PrivilegedFileCommands.RefusalReasonUnverifiable, run.Stderr, StringComparison.Ordinal);
        Assert.True(area.Exists("srv/entry/a/file"), "a file of the tree was removed.");
        Assert.True(area.Exists("srv/entry/top"), "a file of the tree was removed.");
    }

    [Fact]
    public void FileDelete_IsNotGivenTheMountCheck()
    {
        string script = PrivilegedWorkDirectoryTextTests.ScriptOf(
            PrivilegedFileCommands.BuildHeldDeleteBody(Target, recursive: false));

        Assert.DoesNotContain("-printf", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--one-file-system", script, StringComparison.Ordinal);
    }

    [PosixShellFact]
    public async Task FolderDelete_RemovesANestedTree()
    {
        using var area = new Area();
        await area.ShellAsync("mkdir -p srv/entry/a/b && : > srv/entry/a/b/file && : > srv/entry/top && : > srv/keep");

        Run run = await area.RunAsync(FolderScript(), "srv/entry");

        Assert.Equal(0, run.ExitCode);
        Assert.False(area.Exists("srv/entry"), "the folder is still there.");
        Assert.True(area.Exists("srv/keep"), "a sibling was removed.");
    }

    [PosixShellFact]
    public async Task FolderDelete_RefusesTheWholeTreeWhenAFolderInsideIsOnAnotherDevice()
    {
        using var area = new Area();
        await area.ShellAsync("mkdir -p srv/entry/a/b && : > srv/entry/a/b/file && : > srv/entry/top");
        area.FakeTool("find", "echo " + ForeignDevice + "; exit 0\n");

        Run run = await area.RunAsync(FolderScript(), "srv/entry");

        Assert.Equal(RefusedStatus, run.ExitCode);
        Assert.Contains(PrivilegedFileCommands.EntryRefusedMarker + " " + PrivilegedFileCommands.RefusalReasonUnverifiable, run.Stderr, StringComparison.Ordinal);
        Assert.True(area.Exists("srv/entry/a/b/file"), "a file of the tree was removed.");
        Assert.True(area.Exists("srv/entry/top"), "a file of the tree was removed.");
    }

    [PosixShellFact]
    public async Task FolderDelete_RefusesAnEntryThatIsAMountPoint()
    {
        using var area = new Area();
        await area.ShellAsync("mkdir -p srv/entry/a && : > srv/entry/a/file");

        // Every folder of the tree reports the same foreign device as the entry, so only the
        // comparison of the entry with its parent can refuse.
        area.FakeTool("find", "echo " + ForeignDevice + "; exit 0\n");
        area.FakeTool(
            "stat",
            "if [ \"$1\" = \"-c\" ] && [ \"$2\" = \"%d\" ] && [ \"$3\" = \"--\" ]; then echo " + ForeignDevice + "; exit 0; fi\n");

        Run run = await area.RunAsync(FolderScript(), "srv/entry");

        Assert.Equal(RefusedStatus, run.ExitCode);
        Assert.Contains(PrivilegedFileCommands.EntryRefusedMarker + " " + PrivilegedFileCommands.RefusalReasonUnverifiable, run.Stderr, StringComparison.Ordinal);
        Assert.True(area.Exists("srv/entry/a/file"), "a file of the tree was removed.");
    }

    [PosixLinkAndModeFact]
    public async Task FolderDelete_OfALinkToAFolderRemovesOnlyTheLink()
    {
        using var area = new Area();
        await area.ShellAsync("mkdir -p real && : > real/file && ln -s ../real srv/link");
        area.FakeTool("find", "echo " + ForeignDevice + "; exit 0\n");

        Run run = await area.RunAsync(FolderScript(), "srv/link");

        Assert.Equal(0, run.ExitCode);
        Assert.False((await area.ShellAsync("[ -L srv/link ] || [ -e srv/link ]")).ExitCode == 0, "the link is still there.");
        Assert.True(area.Exists("real/file"), "what the link points to was removed.");
    }

    private sealed record Run(int ExitCode, string Stdout, string Stderr);

    private sealed class Area : IDisposable
    {
        private const int ProcessTimeoutSeconds = 60;

        private readonly string root;

        private readonly string fakes;

        public Area()
        {
            root = Path.Combine(Path.GetTempPath(), "heimdall-mount-" + Guid.NewGuid().ToString("N"));
            fakes = Path.Combine(root, "fakebin");
            Directory.CreateDirectory(Path.Combine(root, "srv"));
            Directory.CreateDirectory(fakes);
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
            File.WriteAllText(Path.Combine(fakes, name), body, new UTF8Encoding(false));
        }

        public Task<Run> ShellAsync(string script) => StartAsync(["-c", "umask 022; " + script], target: null);

        public Task<Run> RunAsync(string script, string target) => StartAsync(["-c", script, "sh"], target);

        private async Task<Run> StartAsync(string[] arguments, string? target)
        {
            var start = new ProcessStartInfo(PosixShellFactAttribute.FindShell()!)
            {
                WorkingDirectory = root,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            if (target is not null)
            {
                start.ArgumentList.Add(target);
            }

            // The fake tools only apply to the script run, not to the set-up shell commands.
            string basePath = string.Join(
                Path.PathSeparator,
                Path.GetDirectoryName(start.FileName),
                Environment.GetEnvironmentVariable("PATH"));
            start.Environment["PATH"] = target is not null ? fakes + Path.PathSeparator + basePath : basePath;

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
