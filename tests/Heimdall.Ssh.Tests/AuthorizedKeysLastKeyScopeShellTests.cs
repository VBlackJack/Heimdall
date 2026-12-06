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
using System.Globalization;
using System.Text;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// Runs the removal script of authorized_keys2 with the files that the default configuration puts in its last-key
/// scope (see <c>AuthorizedKeysScopeRules.CountsForLastKey</c>). Git for Windows' dash covers the logic; the cases
/// that need real symlinks and file modes run in the Debian image when it is already present.
/// </summary>
public sealed class AuthorizedKeysLastKeyScopeShellTests
{
    private const string Primary = AuthorizedKeysFileResolver.DefaultPrimaryPath;
    private const string Secondary = AuthorizedKeysFileResolver.DefaultSecondaryPath;
    private const string DebianImage = "debian:bookworm-slim";
    private static readonly TimeSpan ShellTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DockerTimeout = TimeSpan.FromMinutes(3);

    private static readonly string KeyA = Line("alice@laptop");
    private static readonly string KeyB = Line("bob@desktop");

    private static string Line(string comment)
        => SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment).PublicKeyOpenSsh.Trim();

    private static string RemoveFromSecondaryScript()
    {
        string type = KeyB.Split(' ')[0];
        string blob = KeyB.Split(' ')[1];
        return AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildRemoveKeyCommand(
                type,
                blob,
                false,
                KeyB,
                Secondary,
                SshAuthorizedKeysService.OtherFilesInLastKeyScope(AuthorizedKeysFileSet.Default, Secondary)));
    }

    private sealed record Outcome(int Exit, string Stdout, Dictionary<string, string> Files);

    private static Outcome RunUnderDash(Dictionary<string, string> files, string script, string prelude = "")
    {
        string dash = ShellTestEnvironment.DashPath!;
        string home = Path.Combine(Path.GetTempPath(), $"heimdall-ak-lastkey-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(home, ".ssh"));
        try
        {
            foreach ((string relative, string content) in files)
            {
                File.WriteAllBytes(
                    Path.Combine(home, relative.Replace('/', Path.DirectorySeparatorChar)),
                    new UTF8Encoding(false).GetBytes(content));
            }

            var psi = new ProcessStartInfo(dash)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = home
            };
            psi.Environment["PATH"] = Path.GetDirectoryName(dash)!;
            psi.Environment["HOME"] = ToMsysPath(home);
            psi.Environment["LANG"] = "C";

            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Shell did not start.");
            Task<string> outTask = process.StandardOutput.ReadToEndAsync();
            Task<string> errTask = process.StandardError.ReadToEndAsync();
            process.StandardInput.Write(prelude + script);
            process.StandardInput.Close();
            if (!process.WaitForExit(ShellTimeout))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("Shell run exceeded the timeout.");
            }

            _ = errTask.GetAwaiter().GetResult();
            string stdout = outTask.GetAwaiter().GetResult();

            var after = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string relative in files.Keys)
            {
                string path = Path.Combine(home, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path))
                {
                    after[relative] = Encoding.UTF8.GetString(File.ReadAllBytes(path)).Replace("\r\n", "\n", StringComparison.Ordinal);
                }
            }

            return new Outcome(process.ExitCode, stdout.Trim(), after);
        }
        finally
        {
            try
            {
                Directory.Delete(home, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static string ToMsysPath(string windowsPath)
    {
        string full = Path.GetFullPath(windowsPath);
        return "/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
    }

    [DashFact]
    public void TheLastKeyOfTheSecondaryFile_MayBeRemoved_WhenThePrimaryHoldsAKey()
    {
        var files = new Dictionary<string, string>
        {
            [Primary] = KeyA + "\n",
            [Secondary] = KeyB + "\n"
        };

        Outcome result = RunUnderDash(files, RemoveFromSecondaryScript());

        Assert.Equal(0, result.Exit);
        Assert.Equal(SshAuthorizedKeysService.KeyRemovedMarker, result.Stdout);
        Assert.Equal(string.Empty, result.Files[Secondary]);
        Assert.Equal(KeyA + "\n", result.Files[Primary]);
    }

    [DashFact]
    public void TheLastKeyOfTheSecondaryFile_IsRefused_WhenThePrimaryHoldsOnlyComments()
    {
        var files = new Dictionary<string, string>
        {
            [Primary] = "# only a comment\n\n",
            [Secondary] = KeyB + "\n"
        };

        Outcome result = RunUnderDash(files, RemoveFromSecondaryScript());

        Assert.Equal(1, result.Exit);
        Assert.Equal(SshAuthorizedKeysService.LastKeyRefusedMarker, result.Stdout);
        Assert.Equal(KeyB + "\n", result.Files[Secondary]);
    }

    [DashFact]
    public void TheLastKeyOfTheSecondaryFile_IsRefused_WhenThePrimaryIsAbsent()
    {
        var files = new Dictionary<string, string> { [Secondary] = KeyB + "\n" };

        Outcome result = RunUnderDash(files, RemoveFromSecondaryScript());

        Assert.Equal(1, result.Exit);
        Assert.Equal(SshAuthorizedKeysService.LastKeyRefusedMarker, result.Stdout);
        Assert.Equal(KeyB + "\n", result.Files[Secondary]);
    }

    [DashFact]
    public void TheLastKeyOfTheSecondaryFile_IsRefused_WhenThePrimaryIsADirectory()
    {
        var files = new Dictionary<string, string> { [Secondary] = KeyB + "\n" };

        Outcome result = RunUnderDash(files, RemoveFromSecondaryScript(), prelude: "mkdir -p \"$HOME/.ssh/authorized_keys\"\n");

        Assert.Equal(1, result.Exit);
        Assert.Equal(SshAuthorizedKeysService.LastKeyRefusedMarker, result.Stdout);
        Assert.Equal(KeyB + "\n", result.Files[Secondary]);
    }

    [DashFact]
    public void TheLastKeyOfThePrimaryFile_IsStillRefused_WhenOnlyTheSecondaryHoldsAKey()
    {
        var files = new Dictionary<string, string>
        {
            [Primary] = KeyA + "\n",
            [Secondary] = KeyB + "\n"
        };
        string type = KeyA.Split(' ')[0];
        string blob = KeyA.Split(' ')[1];
        string script = AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildRemoveKeyCommand(
                type,
                blob,
                false,
                KeyA,
                Primary,
                SshAuthorizedKeysService.OtherFilesInLastKeyScope(AuthorizedKeysFileSet.Default, Primary)));

        Outcome result = RunUnderDash(files, script);

        Assert.Equal(1, result.Exit);
        Assert.Equal(SshAuthorizedKeysService.LastKeyRefusedMarker, result.Stdout);
        Assert.Equal(KeyA + "\n", result.Files[Primary]);
    }

    [DockerImageFact(DebianImage)]
    public void TheLastKeyOfTheSecondaryFile_IsRefused_WhenThePrimaryIsASymlinkOrUnreadable()
    {
        string root = Path.Combine(Path.GetTempPath(), $"heimdall-ak-lastkey-docker-{Guid.NewGuid():N}");
        try
        {
            foreach (string name in new[] { "symlink", "unreadable" })
            {
                string dir = Path.Combine(root, "cases", name);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "script.sh"), RemoveFromSecondaryScript(), new UTF8Encoding(false));
                File.WriteAllBytes(Path.Combine(dir, "primary"), new UTF8Encoding(false).GetBytes(KeyA + "\n"));
                File.WriteAllBytes(Path.Combine(dir, "secondary"), new UTF8Encoding(false).GetBytes(KeyB + "\n"));
            }

            // Written with explicit LF bytes: a CRLF checkout must not reach the container shell. The script runs as
            // an unprivileged user, so a mode 000 file is really unreadable for it.
            string runScript = string.Join(
                "\n",
                "for d in /t/cases/*; do",
                "  n=$(basename \"$d\")",
                "  h=/work/$n",
                "  mkdir -p \"$h/.ssh\" \"/t/out/$n\"",
                "  cp \"$d/secondary\" \"$h/.ssh/authorized_keys2\"",
                "  if [ \"$n\" = symlink ]; then cp \"$d/primary\" \"$h/real_keys\"; ln -s \"$h/real_keys\" \"$h/.ssh/authorized_keys\"; fi",
                "  if [ \"$n\" = unreadable ]; then cp \"$d/primary\" \"$h/.ssh/authorized_keys\"; chmod 000 \"$h/.ssh/authorized_keys\"; fi",
                "  chown -R nobody \"$h\"",
                "  runuser -u nobody -- env HOME=$h PATH=$PATH /bin/sh < \"$d/script.sh\" > \"/t/out/$n/stdout\" 2> \"/t/out/$n/stderr\"",
                "  echo $? > \"/t/out/$n/rc\"",
                "  cp \"$h/.ssh/authorized_keys2\" \"/t/out/$n/secondary\"",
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
            foreach (string arg in new[] { "run", "--rm", "--network", "none", "-v", $"{root}:/t", DebianImage, "sh", "/t/run.sh" })
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi) ?? throw new InvalidOperationException("docker did not start.");
            Task<string> outTask = process.StandardOutput.ReadToEndAsync();
            Task<string> errTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(DockerTimeout))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("docker run exceeded the timeout.");
            }

            string dockerOut = outTask.GetAwaiter().GetResult() + errTask.GetAwaiter().GetResult();
            Assert.True(process.ExitCode == 0, $"docker run failed ({process.ExitCode}): {dockerOut}");

            foreach (string name in new[] { "symlink", "unreadable" })
            {
                string outDir = Path.Combine(root, "out", name);
                int exit = int.Parse(File.ReadAllText(Path.Combine(outDir, "rc")).Trim(), CultureInfo.InvariantCulture);
                Assert.True(exit == 1, $"[{name}] exit {exit}");
                Assert.Equal(SshAuthorizedKeysService.LastKeyRefusedMarker, File.ReadAllText(Path.Combine(outDir, "stdout")).Trim());
                Assert.Equal(KeyB + "\n", File.ReadAllText(Path.Combine(outDir, "secondary")));
            }
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
