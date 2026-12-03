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
/// A refused owner or mode change on a replaced file takes the same exit 76 and the same sentence
/// as a refused attribute copy, through the one guard, and the editor maps that exit to its own
/// metadata-not-preserved outcome.
/// </summary>
public sealed class PrivilegedMetadataGuardTests
{
    private const string Sentence = "Refusing: could not preserve the replaced file metadata.";

    [Fact]
    public void BuildAtomicWriteBody_FoldsChownAndChmodIntoTheAttributeCopyGuard()
    {
        string script = PrivilegedWorkDirectoryTextTests.ScriptOf(PrivilegedFileCommands.BuildAtomicWriteBody("/srv/app.conf"));

        int guard = script.IndexOf("if chown -- \"$original_owner\" payload && chmod -- \"$original_mode\" payload ", StringComparison.Ordinal);
        int copy = script.IndexOf("&& cp --attributes-only", StringComparison.Ordinal);
        int refusal = script.IndexOf(Sentence, StringComparison.Ordinal);

        Assert.True(guard >= 0, "chown and chmod are not the head of the guard.");
        Assert.True(copy > guard && refusal > copy, "the attribute copy is not inside the same guard.");
    }

    [PosixShellFact]
    public async Task Write_AChownThatIsRefusedExitsWith76AndTheSentenceAndLeavesTheTarget()
        => await AssertRefusedAsync("chown() { return 1; }; ");

    [PosixShellFact]
    public async Task Write_AChmodThatIsRefusedExitsWith76AndTheSentenceAndLeavesTheTarget()
        => await AssertRefusedAsync("chmod() { return 1; }; ");

    [Fact]
    public void EditorWrite_Exit76IsTheMetadataNotPreservedOutcomeAndIsNotRetried()
    {
        var refusal = Assert.Throws<SudoMetadataNotPreservedException>(
            () => RemoteFileEditor.EnsureSudoWriteSucceeded(
                new PrivilegedCommandResult(
                    PrivilegedFileCommands.MetadataPreservationFailedExitStatus,
                    string.Empty,
                    PrivilegedFileCommands.InstallStartedMarker + Sentence),
                "/srv/app.conf"));

        Assert.True(RemoteFileEditor.IsDeterministicRefusal(refusal));
    }

    private static async Task AssertRefusedAsync(string shadow)
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-metaguard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "srv"));
        try
        {
            string target = Path.Combine(root, "srv", "out.txt");
            File.WriteAllText(target, "old-content", new UTF8Encoding(false));
            string script = PrivilegedWorkDirectoryTextTests.ScriptOf(
                PrivilegedFileCommands.BuildAtomicWriteBody("srv/out.txt", true));

            (int exit, string stderr) = await RunAsync(root, "umask 022; " + shadow + script, "new-content");

            Assert.Equal(PrivilegedFileCommands.MetadataPreservationFailedExitStatus, exit);
            Assert.Contains(Sentence, stderr, StringComparison.Ordinal);
            Assert.Equal("old-content", File.ReadAllText(target));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(root, "srv"), ".heimdall-*"));
        }
        finally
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
                // Same.
            }
        }
    }

    private static async Task<(int Exit, string Stderr)> RunAsync(string root, string script, string input)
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
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);
        start.ArgumentList.Add("sh");
        start.ArgumentList.Add("srv/out.txt");
        start.Environment["PATH"] = string.Join(
            Path.PathSeparator,
            Path.GetDirectoryName(start.FileName),
            Environment.GetEnvironmentVariable("PATH"));

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        await using (Stream stdin = process.StandardInput.BaseStream)
        {
            try
            {
                await stdin.WriteAsync(Encoding.UTF8.GetBytes(input));
            }
            catch (IOException)
            {
                // The script ended before reading it all; the status says why.
            }
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
        return (process.ExitCode, await stderr);
    }
}
