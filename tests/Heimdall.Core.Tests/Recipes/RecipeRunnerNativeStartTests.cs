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
using System.Text;
using Heimdall.Core.Recipes;

namespace Heimdall.Core.Tests.Recipes;

/// <summary>
/// Real-process runs of the creation path: the process joins its job before it runs, a failed
/// start is a Win32Exception, and the child ends of the pipes are closed in the parent. Every
/// child the tests wait on is a private copy of waitfor.exe under a name of its own, so that no
/// other test or program on the machine can be mistaken for it, and each one is held by handle,
/// so that a process identifier cannot be reused under the test.
/// </summary>
public sealed class RecipeRunnerNativeStartTests : IDisposable
{
    private const int Repeats = 10;

    private static readonly TimeSpan OrphanWait = TimeSpan.FromSeconds(5);

    private readonly ScratchFolder _scratch = new();

    public void Dispose() => _scratch.Dispose();

    private static string System32(string tool) => System.IO.Path.Combine(Environment.SystemDirectory, tool);

    private static Recipe MakeRecipe(int timeoutSeconds = 120)
        => RecipeTestData.Minimal() with { Stderr = RecipeStderrMode.Separate, TimeoutSeconds = timeoutSeconds, SuccessExitCodes = [0] };

    private string EmptyFolder() => _scratch.Dir("work-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// A private copy of a system tool named (prefix)-(guid), returned as its short path (so that it
    /// needs no quotes on a cmd line) and its process name. A path that still holds a space (a volume
    /// without 8.3 names) fails the test loudly rather than breaking the command lines.
    /// </summary>
    private (string Path, string Name) CopyTool(string tool, string prefix)
    {
        string name = prefix + "-" + Guid.NewGuid().ToString("N");
        string path = System.IO.Path.Combine(_scratch.Dir("copy-" + name), name + ".exe");
        File.Copy(System32(tool), path);
        StringBuilder shortPath = new(520);
        uint length = GetShortPathNameW(path, shortPath, (uint)shortPath.Capacity);
        string usable = length > 0 && length < shortPath.Capacity ? shortPath.ToString() : path;
        Assert.False(usable.Contains(' ', StringComparison.Ordinal), $"The copy path holds a space and has no short form: {usable}");
        return (usable, name);
    }

    private (string Path, string Name) CopyWaitFor() => CopyTool("waitfor.exe", "hd-wf");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string path, StringBuilder shortPath, uint size);

    /// <summary>Waits, with a bound, for at least <paramref name="count"/> processes of this name, and returns them with their handles open.</summary>
    private static async Task<List<Process>> WaitForChildrenAsync(string name, int count)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (true)
        {
            Process[] found = Process.GetProcessesByName(name);
            if (found.Length >= count)
            {
                return OpenHandles(found);
            }

            foreach (Process process in found)
                process.Dispose();

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "The test children did not start.");
            await Task.Delay(100);
        }
    }

    /// <summary>Opens a handle on each process now; returns the ones that have one, and drops (disposes) the others, which are already gone.</summary>
    private static List<Process> OpenHandles(IEnumerable<Process> processes)
    {
        List<Process> opened = [];
        foreach (Process process in processes)
        {
            try
            {
                _ = process.SafeHandle;
                opened.Add(process);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                process.Dispose();
            }
        }

        return opened;
    }

    /// <summary>Ends what is still running (by handle) and disposes every held process; never throws.</summary>
    private static void ReleaseAll(List<Process> held)
    {
        foreach (Process process in held)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // Gone in the meantime.
            }
            finally
            {
                process.Dispose();
            }
        }

        held.Clear();
    }

    /// <summary>Waits on the held handles for every process to end; ends the ones that do not (by handle), then fails. The caller releases them.</summary>
    private static async Task AssertGoneAsync(List<Process> held, TimeSpan wait)
    {
        Stopwatch clock = Stopwatch.StartNew();
        int left = 0;
        foreach (Process process in held)
        {
            TimeSpan remaining = wait - clock.Elapsed;
            bool exited = process.HasExited;
            if (!exited && remaining > TimeSpan.Zero)
            {
                using CancellationTokenSource bound = new(remaining);
                try
                {
                    await process.WaitForExitAsync(bound.Token);
                    exited = true;
                }
                catch (OperationCanceledException)
                {
                    exited = false;
                }
            }

            if (!exited)
            {
                left++;
                try
                {
                    process.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Gone in the meantime.
                }
            }
        }

        Assert.True(left == 0, $"{left} test child process(es) outlived the run.");
    }

    [Fact]
    public async Task AProgramThatDoesNotExist_IsAStartFailure_OfTypeWin32Exception()
    {
        string missing = System32("heimdall-no-such-tool-zz9.exe");

        RecipeRunResult result = await new RecipeRunner().RunAsync(MakeRecipe(), missing, [], EmptyFolder());

        Assert.Equal(RecipeRunStatus.FailedToStart, result.Status);
        Assert.Equal("Win32Exception", result.StartFailureType);
    }

    [Fact]
    public async Task AChildStartedByTheProgram_IsEndedWithTheRun_EveryTime()
    {
        // cmd starts the private waitfor in the background and exits at once. A copy left behind means
        // the process was not in its job when cmd started it. The deterministic mutant is "TryAssign
        // result ignored / job disposed before Resume": the run then reports JobUnavailable (and
        // the job is gone), which Assert.False refuses. Removing CREATE_SUSPENDED is only a
        // probabilistic mutant: the child escapes only on a run where the placement came late.
        (string waitFor, string name) = CopyWaitFor();
        string[] arguments = ["/c", "start", "/b", waitFor, "/T", "120", "HeimdallRecipeTestSignalWindow", "&", "exit", "0"];
        List<Process> held = [];

        try
        {
            for (int run = 0; run < Repeats; run++)
            {
                RecipeRunResult result = await new RecipeRunner().RunAsync(MakeRecipe(), System32("cmd.exe"), arguments, EmptyFolder());

                Assert.Equal(RecipeRunStatus.Succeeded, result.Status);
                Assert.False(result.JobUnavailable);

                held.AddRange(OpenHandles(Process.GetProcessesByName(name)));
            }

            await AssertGoneAsync(held, OrphanWait);
        }
        finally
        {
            ReleaseAll(held);
        }
    }

    [Fact]
    public async Task ACancelledRun_LeavesNoChildBehind()
    {
        (string waitFor, string name) = CopyWaitFor();
        using CancellationTokenSource cancel = new();

        Task<RecipeRunResult> run = new RecipeRunner().RunAsync(
            MakeRecipe(),
            System32("cmd.exe"),
            ["/c", "start", "/b", waitFor, "/T", "120", "HeimdallRecipeTestSignalCancelChild", "&", waitFor, "/T", "120", "HeimdallRecipeTestSignalCancelMain"],
            EmptyFolder(),
            cancel.Token);
        List<Process> held = [];
        try
        {
            held = await WaitForChildrenAsync(name, 2);
            await cancel.CancelAsync();
            RecipeRunResult result = await run.WaitAsync(TimeSpan.FromSeconds(60));

            Assert.Equal(RecipeRunStatus.Cancelled, result.Status);
            await AssertGoneAsync(held, OrphanWait);
        }
        finally
        {
            ReleaseAll(held);
        }
    }

    [Fact]
    public async Task KillTree_EndsAProcessThatIsNoLongerReachableThroughItsParents()
    {
        // The inner cmd (a private copy, so that it can be told apart) starts the private waitfor,
        // stays alive a few seconds on a short stall, then exits: the waitfor copy then has no
        // living parent, so killing the tree from the root cannot reach it. Only the job can, and it
        // must do so at the kill, before the process is disposed. The kill waits for the inner
        // cmd's exit itself, not for a delay.
        (string waitFor, string name) = CopyWaitFor();
        (string stall, _) = CopyTool("waitfor.exe", "hd-st");
        (string innerCmd, string innerName) = CopyTool("cmd.exe", "hd-cmd");
        ProcessStartInfo info = RecipeRunner.BuildStartInfo(
            System32("cmd.exe"),
            [
                "/c", "start", "/b", innerCmd, "/c", "start", "/b", waitFor, "/T", "120", "HeimdallRecipeTestSignalOrphanKill", "^&", stall, "/T", "3", "HeimdallRecipeTestSignalStall",
                "&", waitFor, "/T", "120", "HeimdallRecipeTestSignalRootKill",
            ],
            EmptyFolder(),
            Encoding.UTF8);

        IRecipeProcess process = new SystemRecipeProcessLauncher().Start(info);
        List<Process> held = [];
        List<Process> inner = [];
        try
        {
            Assert.False(process.JobUnavailable);
            inner = await WaitForChildrenAsync(innerName, 1);
            held = await WaitForChildrenAsync(name, 2);

            using CancellationTokenSource bound = new(TimeSpan.FromSeconds(30));
            await inner[0].WaitForExitAsync(bound.Token);

            process.KillTree();

            await AssertGoneAsync(held, OrphanWait);
        }
        finally
        {
            ReleaseAll(inner);
            ReleaseAll(held);
            process.Dispose();
        }
    }

    [Fact]
    public async Task APrintingProgram_ThatExits_EndsItsOutputRightAfterItsExit_NotAfterTheDrainGrace()
    {
        // The parent holds no copy of the child's end of the pipe, so the reader sees the end of the
        // output when the program exits. A copy kept here would hold the pipe open and the end would
        // never come. The bound is relative to the exit, not to the start, so a slow machine before
        // the exit does not count: the end must follow the exit within half the drain grace.
        ProcessStartInfo info = RecipeRunner.BuildStartInfo(System32("cmd.exe"), ["/c", "echo hello"], EmptyFolder(), Encoding.UTF8);
        IRecipeProcess process = new SystemRecipeProcessLauncher().Start(info);
        try
        {
            process.CloseStandardInput();
            Task<string> read = Task.Run(async () =>
            {
                using MemoryStream captured = new();
                await process.StandardOutput.CopyToAsync(captured);
                return Encoding.UTF8.GetString(captured.ToArray());
            });

            using CancellationTokenSource bound = new(TimeSpan.FromSeconds(60));
            await process.WaitForExitAsync(bound.Token);

            Task finished = await Task.WhenAny(read, Task.Delay(RecipeLimits.DrainGraceMilliseconds / 2));
            Assert.True(ReferenceEquals(finished, read), "The end of the output did not follow the exit.");
            Assert.Contains("hello", await read, StringComparison.Ordinal);
        }
        finally
        {
            process.Dispose();
        }
    }

    [Fact]
    public void TheStringFormOfTheArguments_IsRefused_BecauseOnlyTheArgumentListIsBuilt()
    {
        // The command line comes from the argument list alone; a text in Arguments would be silently
        // ignored, so the start is refused instead.
        ProcessStartInfo info = RecipeRunner.BuildStartInfo(System32("hostname.exe"), [], EmptyFolder(), Encoding.UTF8);
        info.Arguments = "ignored";

        Assert.Throws<NotSupportedException>(() => new SystemRecipeProcessLauncher().Start(info));
    }
}
