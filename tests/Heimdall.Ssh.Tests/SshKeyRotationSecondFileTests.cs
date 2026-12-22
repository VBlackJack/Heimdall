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

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A rotation does not announce the old key as removed while <c>authorized_keys2</c> still holds it. The scripts
/// run in Git for Windows' dash.
/// </summary>
public sealed class SshKeyRotationSecondFileTests
{
    private static readonly TimeSpan ShellTimeout = TimeSpan.FromSeconds(60);

    private static readonly string OldKey = NewKeyLine("old");
    private static readonly string NewKey = NewKeyLine("new");

    private static string NewKeyLine(string comment) =>
        SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment).PublicKeyOpenSsh.Trim();

    [DashFact]
    public void AnOldKeyInBothFiles_IsRemovedFromTheFirstAndReportedForTheSecond()
    {
        string second = $"restrict {OldKey}\n";

        var run = RunRemoval($"{OldKey}\n{NewKey}\n", second);

        Assert.False(run.Result.Success);
        Assert.Equal(SshKeyRotationErrorCode.OldKeyStillInSecondFile, run.Result.ErrorCode);
        Assert.Equal(NewKey + "\n", run.First);
        Assert.Equal(second, run.Second);
    }

    [DashFact]
    public void ACommentedOldKeyInTheSecondFile_IsARemoval()
    {
        var run = RunRemoval($"{OldKey}\n{NewKey}\n", $"  # {OldKey}\n");

        Assert.True(run.Result.Success);
        Assert.Equal(NewKey + "\n", run.First);
    }

    [DashFact]
    public void AnOldKeyOnlyInTheSecondFile_IsReportedThereAndNotAsNotFound()
    {
        string second = $"from=\"10.0.0.1\" {OldKey}\n";
        var removal = RunRemoval($"{NewKey}\n", second);
        Assert.Equal(SshKeyRotationErrorCode.KeyNotFound, removal.Result.ErrorCode);

        string command = SshKeyRotator.BuildSecondFileCheckCommand(OldKey);
        var check = Run($"{NewKey}\n", second, AuthorizedKeysRemovalScript.DecodeScript(command));

        Assert.Equal(
            SshKeyRotationErrorCode.OldKeyStillInSecondFile,
            SshKeyRotator.ApplySecondFileCheck(removal.Result, check.Output).ErrorCode);
        Assert.Equal(second, check.Second);
    }

    [DashFact]
    public void AnOldKeyInNeitherFile_StaysNotFound()
    {
        string command = SshKeyRotator.BuildSecondFileCheckCommand(OldKey);
        var check = Run($"{NewKey}\n", $"{NewKey}\n", AuthorizedKeysRemovalScript.DecodeScript(command));
        var notFound = new SshKeyRotationStepResult(false, ErrorCode: SshKeyRotationErrorCode.KeyNotFound);

        Assert.Same(notFound, SshKeyRotator.ApplySecondFileCheck(notFound, check.Output));
    }

    private static (SshKeyRotationStepResult Result, string First, string Second) RunRemoval(string first, string second)
    {
        string script = AuthorizedKeysRemovalScript.DecodeScript(SshKeyRotator.BuildRemoveOldKeyCommand(OldKey, NewKey));
        var run = Run(first, second, script);
        return (SshKeyRotator.ParseRemoveOldKeyResponse(run.Exit, run.Output, string.Empty), run.First, run.Second);
    }

    private static (int Exit, string Output, string First, string Second) Run(string? first, string second, string script)
    {
        string dash = ShellTestEnvironment.DashPath!;
        string home = Path.Combine(Path.GetTempPath(), $"heimdall-rotate-ak2-{Guid.NewGuid():N}");
        string firstPath = Path.Combine(home, ".ssh", "authorized_keys");
        string secondPath = firstPath + "2";
        Directory.CreateDirectory(Path.Combine(home, ".ssh"));
        try
        {
            if (first is not null)
            {
                File.WriteAllBytes(firstPath, Encoding.UTF8.GetBytes(first));
            }

            File.WriteAllBytes(secondPath, Encoding.UTF8.GetBytes(second));

            var psi = new ProcessStartInfo(dash)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = home
            };
            string full = Path.GetFullPath(home);
            psi.Environment["PATH"] = Path.GetDirectoryName(dash)!;
            psi.Environment["HOME"] = "/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
            psi.Environment["LANG"] = "C";

            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Shell did not start.");
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            process.StandardInput.Write(script);
            process.StandardInput.Close();
            if (!process.WaitForExit(ShellTimeout))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("Shell run exceeded the timeout.");
            }

            _ = error.GetAwaiter().GetResult();
            return (
                process.ExitCode,
                output.GetAwaiter().GetResult(),
                File.Exists(firstPath) ? File.ReadAllText(firstPath) : string.Empty,
                File.ReadAllText(secondPath));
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
}
