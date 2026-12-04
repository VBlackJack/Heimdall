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
using Heimdall.Core.Ssh;

namespace Heimdall.Core.Tests;

/// <summary>
/// A process that is already gone cannot join the kill-on-close job, and asking is not an error.
/// </summary>
public sealed class PlinkProcessJobExitedProcessTests
{
    [Fact]
    public void TryAssign_ExitedProcess_ReturnsFalseWithoutThrowing()
    {
        string cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        using Process child = Process.Start(new ProcessStartInfo(cmd, "/c exit 0")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("The child process did not start.");
        try
        {
            child.WaitForExit();

            bool assigned = PlinkProcessJob.TryAssign(child);

            Assert.False(assigned);
        }
        finally
        {
            KillQuietly(child);
        }
    }

    [Fact]
    public void TryAssign_ProcessNeverStarted_ReturnsFalseWithoutThrowing()
    {
        using Process notStarted = new Process();

        Assert.False(PlinkProcessJob.TryAssign(notStarted));
    }

    private static void KillQuietly(Process child)
    {
        try
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit();
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }
}
