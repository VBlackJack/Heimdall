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
using Heimdall.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// Executes the decoded removal script in real POSIX shells: Git for Windows' dash (logic only; its
/// MSYS awk/grep strip CR, <c>ln -s</c> copies and chmod is a no-op) and, when available, Linux containers
/// (dash + mawk on Debian, BusyBox ash + awk on Alpine) for the byte-exact cases.
/// </summary>
public sealed class AuthorizedKeysRemovalShellTests
{
    private const string DebianImage = "debian:bookworm-slim";
    private const string AlpineImage = "alpine:latest";
    private static readonly TimeSpan ShellTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DockerTimeout = TimeSpan.FromMinutes(3);

    private static readonly string KeyA = Line("ssh-ed25519", "alice@laptop");
    private static readonly string KeyB = Line("ssh-ed25519", "bob@desktop");
    private static readonly string KeyC = Line("ssh-ed25519", "carol@tablet");

    [DashFact]
    public void RemovalScript_RunsUnderGitDash_ForLogicCases()
    {
        string dash = ShellTestEnvironment.DashPath!;
        string root = NewWorkDir("dash");
        var failures = new List<string>();
        try
        {
            foreach (ShellCase c in Cases().Where(static c => !c.LinuxOnly))
            {
                string home = Path.Combine(root, c.Name);
                Directory.CreateDirectory(Path.Combine(home, ".ssh"));
                if (c.Kind == ShellCase.KindFile)
                {
                    File.WriteAllBytes(Path.Combine(home, ".ssh", "authorized_keys"), c.Input);
                }

                string usrBin = Path.GetDirectoryName(dash)!;
                var psi = new ProcessStartInfo(dash)
                {
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = home
                };
                psi.Environment["PATH"] = usrBin;
                psi.Environment["HOME"] = ToMsysPath(home);
                psi.Environment["LANG"] = "C";

                (int exit, string stdout) = Run(psi, c.Script, ShellTimeout);
                byte[]? actual = File.Exists(Path.Combine(home, ".ssh", "authorized_keys"))
                    ? File.ReadAllBytes(Path.Combine(home, ".ssh", "authorized_keys"))
                    : null;
                string listing = string.Join(
                    ",",
                    Directory.GetFileSystemEntries(Path.Combine(home, ".ssh")).Select(Path.GetFileName).OrderBy(static n => n, StringComparer.Ordinal));

                Verify(c, exit, stdout, actual, listing, mode: null, normalizeCrLf: true, failures);
            }
        }
        finally
        {
            TryDelete(root);
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [DockerImageFact(DebianImage)]
    public void RemovalScript_RunsUnderDebianDashAndMawk() => RunDockerCases(DebianImage);

    [DockerImageFact(AlpineImage)]
    public void RemovalScript_RunsUnderAlpineBusyBox() => RunDockerCases(AlpineImage);

    private static void RunDockerCases(string image)
    {
        string root = NewWorkDir("docker");
        var failures = new List<string>();
        try
        {
            List<ShellCase> cases = Cases();
            foreach (ShellCase c in cases)
            {
                string dir = Path.Combine(root, "cases", c.Name);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "script.sh"), c.Script, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(dir, "kind"), c.Kind, new UTF8Encoding(false));
                File.WriteAllBytes(Path.Combine(dir, "ak"), c.Input);
                if (c.NoAwk)
                {
                    File.WriteAllText(Path.Combine(dir, "noawk"), "1", new UTF8Encoding(false));
                }

                if (c.WrapperName is not null)
                {
                    File.WriteAllText(Path.Combine(dir, "wrap"), c.WrapperName, new UTF8Encoding(false));
                    File.WriteAllText(Path.Combine(dir, "wrapper.sh"), c.WrapperBody, new UTF8Encoding(false));
                }
            }

            // Written with explicit LF bytes: a CRLF checkout must not reach the container shell.
            string runScript = string.Join(
                "\n",
                "for d in /t/cases/*; do",
                "  n=$(basename \"$d\")",
                "  h=/work/$n",
                "  mkdir -p \"$h/.ssh\" \"/t/out/$n\"",
                "  case $(cat \"$d/kind\") in",
                "    file) cp \"$d/ak\" \"$h/.ssh/authorized_keys\" ;;",
                "    symlink) cp \"$d/ak\" \"$h/real_keys\"; ln -s \"$h/real_keys\" \"$h/.ssh/authorized_keys\" ;;",
                "  esac",
                "  if [ -f \"$d/noawk\" ]; then p=/nonexistent; else p=$PATH; fi",
                "  if [ -f \"$d/wrap\" ]; then",
                "    mkdir -p \"/w/$n\"; cp \"$d/wrapper.sh\" \"/w/$n/$(cat \"$d/wrap\")\"; chmod +x \"/w/$n/$(cat \"$d/wrap\")\"; p=/w/$n:$p",
                "  fi",
                "  HOME=$h PATH=$p /bin/sh < \"$d/script.sh\" > \"/t/out/$n/stdout\" 2> \"/t/out/$n/stderr\"",
                "  echo $? > \"/t/out/$n/rc\"",
                "  ls -A \"$h/.ssh\" > \"/t/out/$n/listing\"",
                "  if [ -f \"$h/.ssh/authorized_keys\" ]; then cp \"$h/.ssh/authorized_keys\" \"/t/out/$n/ak\"; stat -c %a \"$h/.ssh/authorized_keys\" > \"/t/out/$n/mode\"; fi",
                "done",
                string.Empty);
            File.WriteAllBytes(Path.Combine(root, "run.sh"), new UTF8Encoding(false).GetBytes(runScript));

            var psi = new ProcessStartInfo("docker")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in new[] { "run", "--rm", "--network", "none", "-v", $"{root}:/t", image, "sh", "/t/run.sh" })
            {
                psi.ArgumentList.Add(arg);
            }

            (int dockerExit, string dockerOut) = Run(psi, stdin: null, DockerTimeout);
            Assert.True(dockerExit == 0, $"docker run failed ({dockerExit}): {dockerOut}");

            foreach (ShellCase c in cases)
            {
                string outDir = Path.Combine(root, "out", c.Name);
                int exit = int.Parse(File.ReadAllText(Path.Combine(outDir, "rc")).Trim(), System.Globalization.CultureInfo.InvariantCulture);
                string stdout = File.ReadAllText(Path.Combine(outDir, "stdout"));
                byte[]? actual = File.Exists(Path.Combine(outDir, "ak")) ? File.ReadAllBytes(Path.Combine(outDir, "ak")) : null;
                string listing = string.Join(
                    ",",
                    File.ReadAllText(Path.Combine(outDir, "listing"))
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Select(static n => n.Trim())
                        .OrderBy(static n => n, StringComparer.Ordinal));
                string? mode = File.Exists(Path.Combine(outDir, "mode")) ? File.ReadAllText(Path.Combine(outDir, "mode")).Trim() : null;

                Verify(c, exit, stdout, actual, listing, mode, normalizeCrLf: false, failures);
            }
        }
        finally
        {
            TryDelete(root);
        }

        Assert.True(failures.Count == 0, image + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    private static void Verify(
        ShellCase c,
        int exit,
        string stdout,
        byte[]? actual,
        string listing,
        string? mode,
        bool normalizeCrLf,
        List<string> failures)
    {
        if (exit != c.ExpectedExit)
        {
            failures.Add($"[{c.Name}] exit {exit}, expected {c.ExpectedExit} (stdout '{stdout.Trim()}')");
        }

        string trimmedOut = stdout.Trim();
        string expectedOut = c.ExpectedMarker ?? string.Empty;
        if (!string.Equals(trimmedOut, expectedOut, StringComparison.Ordinal))
        {
            failures.Add($"[{c.Name}] stdout '{trimmedOut}', expected '{expectedOut}'");
        }

        byte[]? expectedFile = c.Kind == ShellCase.KindMissing ? null : c.ExpectedFile ?? c.Input;
        if (expectedFile is null)
        {
            if (actual is not null)
            {
                failures.Add($"[{c.Name}] authorized_keys should not exist");
            }
        }
        else if (actual is null)
        {
            failures.Add($"[{c.Name}] authorized_keys is missing");
        }
        else
        {
            string a = Encoding.UTF8.GetString(actual);
            string e = Encoding.UTF8.GetString(expectedFile);
            if (normalizeCrLf)
            {
                a = a.Replace("\r\n", "\n", StringComparison.Ordinal);
                e = e.Replace("\r\n", "\n", StringComparison.Ordinal);
            }

            if (!string.Equals(a, e, StringComparison.Ordinal))
            {
                failures.Add($"[{c.Name}] file bytes differ: actual '{Escape(a)}' expected '{Escape(e)}'");
            }
        }

        string expectedListing = c.Kind == ShellCase.KindMissing ? string.Empty : "authorized_keys";
        if (!string.Equals(listing, expectedListing, StringComparison.Ordinal))
        {
            failures.Add($"[{c.Name}] .ssh listing '{listing}', expected '{expectedListing}' (no staged file may remain)");
        }

        if (mode is not null && c.ExpectedMarker is { } marker
            && (marker == SshAuthorizedKeysService.KeyRemovedMarker || marker == SshKeyRotator.OldKeyRemovedMarker)
            && !string.Equals(mode, "600", StringComparison.Ordinal))
        {
            failures.Add($"[{c.Name}] mode {mode}, expected 600");
        }
    }

    private static List<ShellCase> Cases()
    {
        string quoted = "command=\"echo \\\"hi\\\" \\\\ done\",no-pty " + KeyA;
        string optA = "from=\"10.0.0.1\" " + KeyA;
        string noteComment = "# " + KeyA;

        return
        [
            Exact("crlf-exact", Bytes(KeyA, "\r\n", KeyB, "\r\n"), KeyA, allowLast: false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(KeyB, "\r\n"), linuxOnly: true),
            Exact("indented-exact", Bytes("  \t", KeyA, "\n", KeyB, "\n"), KeyA, false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(KeyB, "\n")),
            Exact("quotes-backslashes-exact", Bytes(quoted, "\n", KeyB, "\n"), quoted, false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(KeyB, "\n")),
            Exact("dup-key-plain-target", Bytes(optA, "\n", KeyA, "\n"), KeyA, false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(optA, "\n")),
            Exact("dup-key-options-target", Bytes(optA, "\n", KeyA, "\n"), optA, false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(KeyA, "\n")),
            Identity("comment-contains-key-identity", Bytes(noteComment, "\n", KeyA, "\n", KeyB, "\n"), KeyA, false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(noteComment, "\n", KeyB, "\n")),
            Identity("only-comment-contains-key-identity", Bytes(noteComment, "\n", KeyB, "\n"), KeyA, false,
                AuthorizedKeysRemovalScript.KeyNotFoundMarker, 1, null),
            Exact("no-trailing-newline-first", Bytes(KeyA, "\n", KeyB), KeyA, false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(KeyB, "\n")),
            Exact("no-trailing-newline-last", Bytes(KeyA, "\n", KeyB), KeyB, false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(KeyA, "\n")),
            Exact("not-found-exact", Bytes(KeyA, "\n", KeyB, "\n"), KeyC, false,
                AuthorizedKeysRemovalScript.KeyNotFoundMarker, 1, null),
            Exact("last-key-refused", Bytes(KeyA, "\n"), KeyA, false,
                SshAuthorizedKeysService.LastKeyRefusedMarker, 1, null),
            Exact("last-key-refused-comments-remain", Bytes("# note\n", KeyA, "\n"), KeyA, false,
                SshAuthorizedKeysService.LastKeyRefusedMarker, 1, null),
            Exact("last-key-allowed", Bytes(KeyA, "\n"), KeyA, true,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, []),
            new ShellCase("symlinked-authorized-keys", ShellCase.KindSymlink, Bytes(KeyA, "\n", KeyB, "\n"),
                Script(KeyA, false, KeyA), SshAuthorizedKeysService.SymlinkRefusedMarker, 1, null, LinuxOnly: true),
            new ShellCase("missing-authorized-keys", ShellCase.KindMissing, [],
                Script(KeyA, false, KeyA), AuthorizedKeysRemovalScript.KeyNotFoundMarker, 1, null),
            WithScript(
                Exact("empty-target", Bytes(KeyA, "\n", KeyB, "\n"), KeyA, false, null, 1, null),
                static s => ReplaceTarget(s, KeyA, string.Empty)),
            WithScript(
                Exact("blank-target", Bytes(KeyA, "\n", "\n", KeyB, "\n"), KeyA, false, null, 1, null),
                static s => ReplaceTarget(s, KeyA, "   ")),
            Identity("identity-after-options", Bytes("from=\"a b\" ", KeyA, "\n", KeyB, "\n"), KeyA, false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(KeyB, "\n")),
            Identity("identity-ignores-quoted-tokens", Bytes("command=\"x " + KeyTypeAndBlob(KeyA) + " y\" " + KeyB + "\n"), KeyA, false,
                AuthorizedKeysRemovalScript.KeyNotFoundMarker, 1, null),
            Exact("other-lines-bytes-preserved", Bytes("# c\r\n", "\r\n", KeyA, "\r\n", "  ", KeyB, "  \n", KeyC), KeyA, false,
                SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes("# c\r\n", "\r\n", "  ", KeyB, "  \n", KeyC, "\n"), linuxOnly: true),
            WithWrapper(
                Exact("chmod-fails-after-mv-still-reports-removed", Bytes(KeyA, "\n", KeyB, "\n"), KeyA, false,
                    SshAuthorizedKeysService.KeyRemovedMarker, 0, Bytes(KeyB, "\n"), linuxOnly: true),
                "chmod",
                ChmodFailsOnAuthorizedKeysWrapper),
            WithWrapper(
                Exact("awk-silently-truncates-output", Bytes(KeyA, "\n", KeyB, "\n", KeyC, "\n"), KeyA, false,
                    null, 1, null, linuxOnly: true),
                "awk",
                AwkTruncatesOutputWrapper),
            WithNoAwk(Exact("awk-missing", Bytes(KeyA, "\n", KeyB, "\n"), KeyA, false,
                AuthorizedKeysRemovalScript.NoAwkMarker, 1, null, linuxOnly: true)),
            new ShellCase("rotator-removes-old-keeps-new", ShellCase.KindFile, Bytes(KeyA, "\n", KeyB, "\n"),
                RotatorScript(KeyA, KeyB), SshKeyRotator.OldKeyRemovedMarker, 0, Bytes(KeyB, "\n")),
            new ShellCase("rotator-new-key-absent-invariant", ShellCase.KindFile, Bytes(KeyA, "\n", KeyC, "\n"),
                RotatorScript(KeyA, KeyB), SshKeyRotator.InvariantFailedMarker, 1, null),
            new ShellCase("rotator-old-key-absent", ShellCase.KindFile, Bytes(KeyB, "\n", KeyC, "\n"),
                RotatorScript(KeyA, KeyB), AuthorizedKeysRemovalScript.KeyNotFoundMarker, 1, null)
        ];
    }

    private static ShellCase Exact(
        string name,
        byte[] input,
        string exactLine,
        bool allowLast,
        string? marker,
        int exit,
        byte[]? expectedFile,
        bool linuxOnly = false)
        => new(name, ShellCase.KindFile, input, Script(exactLine, allowLast, exactLine), marker, exit, expectedFile, LinuxOnly: linuxOnly);

    private static ShellCase Identity(
        string name,
        byte[] input,
        string keyLine,
        bool allowLast,
        string? marker,
        int exit,
        byte[]? expectedFile)
        => new(name, ShellCase.KindFile, input, Script(keyLine, allowLast, exactLine: null), marker, exit, expectedFile);

    private static ShellCase WithScript(ShellCase c, Func<string, string> transform)
        => c with { Script = transform(c.Script) };

    private static ShellCase WithNoAwk(ShellCase c) => c with { NoAwk = true };

    private static ShellCase WithWrapper(ShellCase c, string name, string body)
        => c with { WrapperName = name, WrapperBody = body };

    // Fails only for the final authorized_keys (the staged file's chmod must still work).
    private const string ChmodFailsOnAuthorizedKeysWrapper =
        "#!/bin/sh\nfor a in \"$@\"; do case \"$a\" in */authorized_keys) exit 1;; esac; done\nexec /bin/chmod \"$@\"\n";

    // Behaves like an awk that exits with the real status after a failed write: only the first line reaches stdout.
    private const string AwkTruncatesOutputWrapper =
        "#!/bin/sh\n/usr/bin/awk \"$@\" > /tmp/awk-out.$$; rc=$?\nhead -n 1 /tmp/awk-out.$$\nrm -f /tmp/awk-out.$$\nexit $rc\n";

    private static string Script(string keyLine, bool allowLast, string? exactLine)
    {
        string[] parts = KeyTypeAndBlob(keyLine).Split(' ');
        return AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildRemoveKeyCommand(parts[0], parts[1], allowLast, exactLine));
    }

    private static string RotatorScript(string oldLine, string newLine)
        => AuthorizedKeysRemovalScript.DecodeScript(SshKeyRotator.BuildRemoveOldKeyCommand(oldLine, newLine));

    private static string ReplaceTarget(string script, string target, string replacement)
    {
        string from = Convert.ToBase64String(Encoding.UTF8.GetBytes(target));
        string to = Convert.ToBase64String(Encoding.UTF8.GetBytes(replacement));
        Assert.Contains(from, script, StringComparison.Ordinal);
        return script.Replace(from, to, StringComparison.Ordinal);
    }

    private static string KeyTypeAndBlob(string line)
    {
        // Key lines used here are "<type> <blob> <comment>"; options are never prepended to the base lines.
        string[] parts = line.Split(' ');
        int typeIndex = Array.FindIndex(parts, static p => p.StartsWith("ssh-", StringComparison.Ordinal));
        return parts[typeIndex] + " " + parts[typeIndex + 1];
    }

    private static string Line(string type, string comment)
    {
        var pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment);
        string[] parts = pair.PublicKeyOpenSsh.Trim().Split(' ', 3);
        return $"{type} {parts[1]} {comment}";
    }

    private static byte[] Bytes(params string[] pieces) => new UTF8Encoding(false).GetBytes(string.Concat(pieces));

    private static string Escape(string value)
        => value.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static string ToMsysPath(string windowsPath)
    {
        string full = Path.GetFullPath(windowsPath);
        return "/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
    }

    private static string NewWorkDir(string kind)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"heimdall-ak-{kind}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static (int ExitCode, string Output) Run(ProcessStartInfo psi, string? stdin, TimeSpan timeout)
    {
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Process did not start.");
        Task<string> outTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errTask = process.StandardError.ReadToEndAsync();
        if (psi.RedirectStandardInput)
        {
            process.StandardInput.Write(stdin ?? string.Empty);
            process.StandardInput.Close();
        }

        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Shell run exceeded the timeout.");
        }

        return (process.ExitCode, outTask.GetAwaiter().GetResult() + errTask.GetAwaiter().GetResult());
    }

    internal sealed record ShellCase(
        string Name,
        string Kind,
        byte[] Input,
        string Script,
        string? ExpectedMarker,
        int ExpectedExit,
        byte[]? ExpectedFile,
        bool NoAwk = false,
        bool LinuxOnly = false,
        string? WrapperName = null,
        string? WrapperBody = null)
    {
        internal const string KindFile = "file";
        internal const string KindMissing = "missing";
        internal const string KindSymlink = "symlink";
    }
}

/// <summary>Locates the optional shells the removal-script tests can run in.</summary>
internal static class ShellTestEnvironment
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);
    private static readonly string[] DashCandidates =
    [
        @"C:\Program Files\Git\usr\bin\dash.exe",
        @"C:\Program Files (x86)\Git\usr\bin\dash.exe"
    ];

    internal static string? DashPath { get; } = DashCandidates.FirstOrDefault(File.Exists);

    internal static string? DockerImageSkipReason(string image)
    {
        try
        {
            var psi = new ProcessStartInfo("docker")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in new[] { "image", "inspect", image })
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi);
            if (process is null)
            {
                return "docker could not be started.";
            }

            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(ProbeTimeout))
            {
                process.Kill(entireProcessTree: true);
                return "docker did not answer in time.";
            }

            return process.ExitCode == 0 ? null : $"Docker image '{image}' is not present locally (never pulled by the tests).";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return "docker is not available.";
        }
    }
}

/// <summary>A fact that runs only when Git for Windows' dash is installed.</summary>
public sealed class DashFactAttribute : FactAttribute
{
    public DashFactAttribute()
    {
        if (ShellTestEnvironment.DashPath is null)
        {
            Skip = "Git for Windows dash.exe not found under C:\\Program Files\\Git\\usr\\bin.";
        }
    }
}

/// <summary>A fact that runs only when docker is usable and the image is already present (never pulled).</summary>
public sealed class DockerImageFactAttribute : FactAttribute
{
    public DockerImageFactAttribute(string image)
    {
        Skip = ShellTestEnvironment.DockerImageSkipReason(image);
    }
}
