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

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The real process runner returns within its budget when a grandchild keeps the inherited output
/// streams open after the child it started has exited.
/// </summary>
public sealed class OpenSshProcessRunnerGrandchildTests
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReturnBound = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan PidFileWait = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task ARunnerWhoseChildLeavesAGrandchildHoldingTheStreamsStillReturnsInTime()
    {
        string pidFile = Path.Combine(Path.GetTempPath(), "heimdall-runner-" + Guid.NewGuid().ToString("N") + ".pid");
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string[] arguments =
        [
            "/c", "start", "", "/b", "powershell", "-NoProfile", "-Command",
            "$PID | Set-Content '" + pidFile + "'; Start-Sleep 30"
        ];

        try
        {
            OpenSshProcessRunner runner = new();
            Stopwatch clock = Stopwatch.StartNew();

            OpenSshProcessResult? result = await Task.Run(() => runner.Run(cmd, arguments, RunTimeout))
                .WaitAsync(ReturnBound);

            Assert.True(clock.Elapsed < ReturnBound);
            Assert.Null(result);
        }
        finally
        {
            KillGrandchild(pidFile);
        }
    }

    private static void KillGrandchild(string pidFile)
    {
        DateTime limit = DateTime.UtcNow + PidFileWait;
        while (DateTime.UtcNow < limit)
        {
            try
            {
                string text = File.ReadAllText(pidFile).Trim();
                if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
                {
                    try
                    {
                        using Process process = Process.GetProcessById(pid);
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                    catch (ArgumentException)
                    {
                        // Already gone.
                    }
                    catch (InvalidOperationException)
                    {
                        // Already gone.
                    }

                    File.Delete(pidFile);
                    return;
                }
            }
            catch (IOException)
            {
                // Not written yet.
            }

            Thread.Sleep(100);
        }
    }
}
