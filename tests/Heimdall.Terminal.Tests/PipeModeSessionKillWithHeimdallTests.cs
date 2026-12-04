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
using System.Runtime.InteropServices;
using Heimdall.Core.Ssh;
using Microsoft.Win32.SafeHandles;

namespace Heimdall.Terminal.Tests;

/// <summary>
/// A pipe-mode session joins the kill-on-close job only when its owner asks for it.
/// </summary>
/// <remarks>
/// The job also ends its processes on a normal exit, so the default must stay out of it: a local
/// shell would otherwise take the children a user started with it.
/// </remarks>
public sealed class PipeModeSessionKillWithHeimdallTests
{
    private const string WaitingChildArguments = "/c pause";

    [Fact]
    public async Task KillWithHeimdall_True_PutsTheStartedProcessInTheJob()
    {
        Assert.True(await IsStartedProcessInJobAsync(killWithHeimdall: true));
    }

    [Fact]
    public async Task KillWithHeimdall_Default_LeavesTheStartedProcessOutOfTheJob()
    {
        Assert.False(await IsStartedProcessInJobAsync(killWithHeimdall: false));
    }

    private static async Task<bool> IsStartedProcessInJobAsync(bool killWithHeimdall)
    {
        string cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        SafeFileHandle? job = PlinkProcessJob.JobHandleForTests;
        Assert.NotNull(job);
        Assert.False(job.IsInvalid);

        using PipeModeSession session = killWithHeimdall
            ? new PipeModeSession { KillWithHeimdall = true }
            : new PipeModeSession();
        Process? own = null;
        try
        {
            await session.StartAsync(cmd, WaitingChildArguments);
            own = Process.GetProcessById(session.ProcessId ?? throw new InvalidOperationException("No process id."));

            Assert.True(IsProcessInJob(own.SafeHandle, job, out bool inJob));
            return inJob;
        }
        finally
        {
            if (own is not null)
            {
                try
                {
                    own.Kill(entireProcessTree: true);
                    own.WaitForExit();
                }
                catch (InvalidOperationException)
                {
                    // Already gone.
                }

                own.Dispose();
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(
        SafeProcessHandle process,
        SafeFileHandle job,
        [MarshalAs(UnmanagedType.Bool)] out bool result);
}
