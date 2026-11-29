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
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// Runs the scope-aware scripts (atomic replace, removal from a named file, last-key guard over several files)
/// in Git for Windows' dash. Logic only: the byte-exact Linux cases stay in <c>AuthorizedKeysRemovalShellTests</c>.
/// </summary>
public sealed class AuthorizedKeysScopeShellTests
{
    private const string Primary = ".ssh/authorized_keys";
    private const string Secondary = ".ssh/authorized_keys2";
    private static readonly TimeSpan ShellTimeout = TimeSpan.FromSeconds(60);

    private static readonly string KeyA = Line("alice@laptop");
    private static readonly string KeyB = Line("bob@desktop");

    private static string Line(string comment)
    {
        var pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment);
        return pair.PublicKeyOpenSsh.Trim();
    }

    private static string TypeOf(string line) => line.Split(' ')[0];

    private static string BlobOf(string line) => line.Split(' ')[1];

    private sealed record Outcome(int Exit, string Stdout, Dictionary<string, string> Files, string Listing);

    private static Outcome Run(Dictionary<string, string> files, string script, string listingDirectory = ".ssh")
    {
        string dash = ShellTestEnvironment.DashPath!;
        string home = Path.Combine(Path.GetTempPath(), $"heimdall-ak-scope-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(home, ".ssh"));
        try
        {
            foreach ((string relative, string content) in files)
            {
                string path = Path.Combine(home, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(content));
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
            process.StandardInput.Write(script);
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

            string dir = Path.Combine(home, listingDirectory.Replace('/', Path.DirectorySeparatorChar));
            string listing = string.Join(
                ",",
                Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).OrderBy(static n => n, StringComparer.Ordinal));
            return new Outcome(process.ExitCode, stdout.Trim(), after, listing);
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
    public void Replace_RewritesEveryLineWithTheKeyAsOneRestrictedLineAndKeepsTheOthers()
    {
        string restricted = "restrict,from=\"10.0.0.1\" " + KeyA;
        var files = new Dictionary<string, string>
        {
            [Primary] = KeyA + "\n" + KeyB + "\nno-pty " + KeyA + "\n"
        };

        string command = SshAuthorizedKeysService.BuildReplaceKeyCommand(TypeOf(KeyA), BlobOf(KeyA), restricted, Primary);
        Outcome result = Run(files, AuthorizedKeysRemovalScript.DecodeScript(command));

        Assert.Equal(0, result.Exit);
        Assert.Equal(SshAuthorizedKeysService.KeyReplacedMarker, result.Stdout);
        Assert.Equal(KeyB + "\n" + restricted + "\n", result.Files[Primary]);
        Assert.DoesNotContain("no-pty", result.Files[Primary], StringComparison.Ordinal);
        Assert.Equal("authorized_keys", result.Listing);
    }

    [DashFact]
    public void Replace_OfAKeyThatIsNotInTheFile_ChangesNothingAndReportsNotFound()
    {
        string original = KeyB + "\n";
        var files = new Dictionary<string, string> { [Primary] = original };

        string command = SshAuthorizedKeysService.BuildReplaceKeyCommand(
            TypeOf(KeyA), BlobOf(KeyA), "restrict " + KeyA, Primary);
        Outcome result = Run(files, AuthorizedKeysRemovalScript.DecodeScript(command));

        Assert.Equal(1, result.Exit);
        Assert.Equal(AuthorizedKeysRemovalScript.KeyNotFoundMarker, result.Stdout);
        Assert.Equal(original, result.Files[Primary]);
        Assert.Equal("authorized_keys", result.Listing);
    }

    [DashFact]
    public void Replace_OfTheOnlyKeyIsNotRefusedByTheLastKeyGuardBecauseTheNewLineIsInTheStagedFile()
    {
        string restricted = "restrict " + KeyA;
        var files = new Dictionary<string, string> { [Primary] = KeyA + "\n" };

        string command = SshAuthorizedKeysService.BuildReplaceKeyCommand(TypeOf(KeyA), BlobOf(KeyA), restricted, Primary);
        Outcome result = Run(files, AuthorizedKeysRemovalScript.DecodeScript(command));

        Assert.Equal(0, result.Exit);
        Assert.Equal(restricted + "\n", result.Files[Primary]);
    }

    [DashFact]
    public void Removal_FromTheSecondFile_LeavesTheFirstFileUntouchedAndStagesBesideTheTarget()
    {
        var files = new Dictionary<string, string>
        {
            [Primary] = KeyA + "\n",
            [Secondary] = KeyA + "\n" + KeyB + "\n"
        };

        string command = SshAuthorizedKeysService.BuildRemoveKeyCommand(
            TypeOf(KeyA), BlobOf(KeyA), false, KeyA, Secondary);
        Outcome result = Run(files, AuthorizedKeysRemovalScript.DecodeScript(command));

        Assert.Equal(0, result.Exit);
        Assert.Equal(SshAuthorizedKeysService.KeyRemovedMarker, result.Stdout);
        Assert.Equal(KeyA + "\n", result.Files[Primary]);
        Assert.Equal(KeyB + "\n", result.Files[Secondary]);
        Assert.Equal("authorized_keys,authorized_keys2", result.Listing);
    }

    [DashFact]
    public void LastKeyGuard_CountsTheOtherEffectiveFiles_AndStaysPerFileWithoutThem()
    {
        var files = new Dictionary<string, string>
        {
            [Primary] = KeyA + "\n",
            [Secondary] = KeyB + "\n"
        };

        // The server really reads both files: the first file may become empty.
        string withOthers = SshAuthorizedKeysService.BuildRemoveKeyCommand(
            TypeOf(KeyA), BlobOf(KeyA), false, KeyA, Primary, [Secondary]);
        Outcome allowed = Run(files, AuthorizedKeysRemovalScript.DecodeScript(withOthers));
        Assert.Equal(0, allowed.Exit);
        Assert.Equal(SshAuthorizedKeysService.KeyRemovedMarker, allowed.Stdout);
        Assert.Equal(string.Empty, allowed.Files[Primary]);

        // Default source: the guard stays per file and refuses.
        string perFile = SshAuthorizedKeysService.BuildRemoveKeyCommand(
            TypeOf(KeyA), BlobOf(KeyA), false, KeyA, Primary);
        Outcome refused = Run(files, AuthorizedKeysRemovalScript.DecodeScript(perFile));
        Assert.Equal(1, refused.Exit);
        Assert.Equal(SshAuthorizedKeysService.LastKeyRefusedMarker, refused.Stdout);
        Assert.Equal(KeyA + "\n", refused.Files[Primary]);
        Assert.Equal("authorized_keys,authorized_keys2", refused.Listing);
    }

    [DashFact]
    public void LastKeyGuard_StillRefusesWhenTheOtherFilesHoldNoUsableKey()
    {
        var files = new Dictionary<string, string>
        {
            [Primary] = KeyA + "\n",
            [Secondary] = "# only a comment\n\n"
        };

        string command = SshAuthorizedKeysService.BuildRemoveKeyCommand(
            TypeOf(KeyA), BlobOf(KeyA), false, KeyA, Primary, [Secondary]);
        Outcome result = Run(files, AuthorizedKeysRemovalScript.DecodeScript(command));

        Assert.Equal(1, result.Exit);
        Assert.Equal(SshAuthorizedKeysService.LastKeyRefusedMarker, result.Stdout);
        Assert.Equal(KeyA + "\n", result.Files[Primary]);
    }

    [DashFact]
    public void LastKeyGuard_IgnoresAMissingOtherFile()
    {
        var files = new Dictionary<string, string> { [Primary] = KeyA + "\n" };

        string command = SshAuthorizedKeysService.BuildRemoveKeyCommand(
            TypeOf(KeyA), BlobOf(KeyA), false, KeyA, Primary, [Secondary]);
        Outcome result = Run(files, AuthorizedKeysRemovalScript.DecodeScript(command));

        Assert.Equal(1, result.Exit);
        Assert.Equal(SshAuthorizedKeysService.LastKeyRefusedMarker, result.Stdout);
    }

    [DashFact]
    public void AddCommand_WritesToTheFirstFileOnlyAndSeesAKeyAlreadyInALaterFile()
    {
        string wanted = KeyA;
        string[] set = [Primary, Secondary];

        // Absent everywhere: appended to the first file.
        var absent = new Dictionary<string, string> { [Primary] = KeyB + "\n", [Secondary] = string.Empty };
        Outcome added = Run(absent, SshAuthorizedKeysService.BuildAddKeyCommand(wanted, null, set));
        Assert.Equal(0, added.Exit);
        Assert.Equal(SshAuthorizedKeysService.KeyAddedMarker, added.Stdout);
        Assert.Equal(KeyB + "\n" + wanted + "\n", added.Files[Primary]);
        Assert.Equal(string.Empty, added.Files[Secondary]);

        // Already in the second file: nothing is written.
        var present = new Dictionary<string, string> { [Primary] = KeyB + "\n", [Secondary] = wanted + "\n" };
        Outcome exists = Run(present, SshAuthorizedKeysService.BuildAddKeyCommand(wanted, null, set));
        Assert.Equal(0, exists.Exit);
        Assert.Equal(SshAuthorizedKeysService.KeyExistsMarker, exists.Stdout);
        Assert.Equal(KeyB + "\n", exists.Files[Primary]);
    }
}
