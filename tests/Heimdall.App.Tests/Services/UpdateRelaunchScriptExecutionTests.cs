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
using System.IO;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.Core.Security;
using Heimdall.Core.Updates;
using Microsoft.Win32.SafeHandles;

namespace Heimdall.App.Tests.Services;

/// <summary>
/// Runs the text that <see cref="UpdateRelaunchScript.Build"/> actually emits, inside a
/// throwaway sandbox, and parses the branch that cannot be run.
/// </summary>
/// <remarks>
/// Until this file existed, nothing in the repository executed or even parsed the
/// generated script - its tests all asserted on the string. That gap is why the update
/// path was too dangerous to change. The script runs after the application has exited,
/// during file replacement, so a defect in it strands a user on an old version with no
/// recourse; a parse error is worse still, because the bootstrap ends in
/// <c>Invoke-Expression</c>, so a script that does not parse never enters its try and
/// never reaches the finally that brings the application back.
/// <para>
/// Running it here is safe by construction rather than by promise. Build is pure, and
/// every path the script reads, writes, executes or deletes is interpolated from a
/// field of the spec; the only literals in the emitted text are cmdlet names, two throw
/// messages and PowerShell syntax. A test that builds its own spec therefore cannot
/// reach the production one, which is assembled at a single site in
/// <c>UpdateInstaller.BeginInstall</c>. <c>AssertFenced</c> turns that argument into a
/// check that runs before every script.
/// </para>
/// </remarks>
public sealed class UpdateRelaunchScriptExecutionTests
{
    /// <summary>Bound on a single script run, so a hang fails rather than hangs.</summary>
    private static readonly TimeSpan ScriptCeiling = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the timeout path waits for the already-draining readers once the process
    /// tree has been killed. Short on purpose: this only collects what is already there.
    /// </summary>
    private static readonly TimeSpan DrainAfterKillCeiling = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a marker may take to appear. The relaunch is started without -Wait, so
    /// its marker lands asynchronously, after the host has already exited. Polled to a
    /// deadline rather than slept on: a fixed wall-clock wait on pool-scheduled work is
    /// this repository's documented source of rotating CI failures.
    /// </summary>
    private static readonly TimeSpan MarkerDeadline = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How long a missed marker is watched afterwards, to say what missed it.
    /// </summary>
    /// <remarks>
    /// This is not a longer deadline and must never be read as one. The test has already
    /// failed when this starts; the wait only buys a sentence that separates a late child
    /// from an absent one in the next CI record. Kept short so a red run stays cheap: the
    /// whole class holds twelve process-spawning cases.
    /// </remarks>
    private static readonly TimeSpan MarkerGrace = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a sandbox waits, when it is disposed, for a stand-in still running from it.
    /// </summary>
    /// <remarks>
    /// Not a timing assumption: the wait ends as soon as the stand-in exits, which takes
    /// milliseconds once it has recorded its marker. The bound only stops a stand-in that
    /// never exits, such as one held by a hard-error dialog, from hanging the lane.
    /// </remarks>
    private static readonly TimeSpan StandInExitDeadline = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan StandInExitPollInterval = TimeSpan.FromMilliseconds(25);

    /// <summary>
    /// Wait applied to the script's own <c>Wait-Process</c>. Deliberately not the
    /// production default of two minutes: a recycled process id must bound the test
    /// rather than stall it.
    /// </summary>
    private const int TestWaitTimeoutSeconds = 5;

    /// <summary>
    /// How long to let a relaunch that should NOT happen land before asserting it did
    /// not. The relaunch is started without -Wait, so its marker can trail the host's
    /// exit; a negative assertion needs that window closed, and there is nothing to
    /// poll for.
    /// </summary>
    private static readonly TimeSpan SettleAfterHostExit = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Bound on waiting for the stand-in to announce that its marker write was refused.
    /// </summary>
    /// <remarks>
    /// Not a timing assumption: the announcement is guaranteed by construction, because the
    /// competing handle is open before the stand-in starts and is not released until the
    /// announcement arrives. This only stops a broken fixture from hanging the lane.
    /// </remarks>
    private static readonly TimeSpan CollisionDeadline = TimeSpan.FromSeconds(30);

    /// <summary>
    /// What the stand-in prints the first time a marker write has to be retried.
    /// </summary>
    /// <remarks>
    /// A second copy of the stand-in's own constant, because the fixture is referenced with
    /// <c>ReferenceOutputAssembly="false"</c> and its types are not visible here. Drift
    /// announces itself: the wait above ends at its ceiling and says what was actually said.
    /// </remarks>
    private const string StandInMarkerBusyNotice = "heimdall-stub: marker busy, retrying";

    /// <summary>
    /// What the script writes when it cannot obtain an Authenticode verdict. A copy of the
    /// emitted text: the test that withholds the verdict is what keeps the two in step, since it
    /// fails when this no longer appears.
    /// </summary>
    private const string UnavailableVerdictWarning = "Authenticode verdict unavailable";

    private const string InstallerRole = "installer";

    private const string RelaunchRole = "relaunch-target";

    private const string MarkerEnvironmentVariable = "HEIMDALL_UPDATE_STUB_MARKER";

    private const string ExitCodeEnvironmentVariable = "HEIMDALL_UPDATE_STUB_EXIT_CODE";

    public static TheoryData<string> PowerShellHosts()
    {
        var data = new TheoryData<string>();
        foreach (string host in ResolveHosts())
        {
            data.Add(host);
        }

        return data;
    }

    [Fact]
    public void ExecutionHarness_ResolvedAtLeastOnePowerShellHost()
    {
        IReadOnlyList<string> hosts = ResolveHosts();

        // A theory fed by an empty set skips every case and still reports green. This
        // is the assertion that makes that skip visible instead of silent.
        Assert.NotEmpty(hosts);
        Assert.All(hosts, host => Assert.True(File.Exists(host), $"resolved host missing: {host}"));
    }

    [Fact]
    public void Fixture_StandInExecutable_IsPresentAndPassesTheAuthenticodeGate()
    {
        string stub = StubPath();

        Assert.True(File.Exists(stub), $"update stub fixture missing: {stub}");

        // The script refuses anything whose signature status is neither Valid nor
        // NotSigned. Measured: an unsigned apphost reports NotSigned, which is what lets
        // the success-path tests past the gate at all. A copied system binary would
        // report Valid and drag certificate chain building into every run.
        string status = AuthenticodeStatus(stub);
        Assert.True(
            status is "NotSigned" or "Valid",
            $"the stand-in would be refused by the script's own signature gate: {status}");
    }

    /// <summary>
    /// The stand-in starts without a console, as the two executables it stands for do.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The application and the Inno Setup installer are both GUI-subsystem executables. A
    /// console-subsystem stand-in is not: Windows must create a console for it before its first
    /// line runs, because the script starts it with Start-Process and no -NoNewWindow. That
    /// creation fails when many consoles are being created at once, and the process dies in its
    /// loader with 0xc0000142 (STATUS_DLL_INIT_FAILED) and a modal "Application Popup" in the
    /// System log, having recorded nothing.
    /// </para>
    /// <para>
    /// Measured on 2026-10-02: four instances of this class run side by side failed in 3 of 5
    /// rounds, 17 cases in all, under both hosts and across eight cases, with exactly one
    /// popup per failed case. Three red full-solution runs that day carried one such popup
    /// each. Pure CPU load and a concurrent rebuild did not reproduce it. With the stand-in
    /// built as a GUI executable, and nothing else changed, the same experiment passed 5
    /// rounds of 5 with no popup.
    /// </para>
    /// </remarks>
    [Fact]
    public void Fixture_StandInExecutable_NeedsNoConsole()
    {
        using FileStream image = File.OpenRead(StubPath());
        PEHeaders headers = new(image);

        Assert.Equal(Subsystem.WindowsGui, headers.PEHeader!.Subsystem);
    }

    /// <summary>
    /// The id the script waits on keeps naming the exited stand-in until the sandbox is
    /// disposed, so no other process can be given it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked with no clock involved. While a handle to the process object is open the id can
    /// be opened and the process reports an exit code; were the handle released, the id would
    /// be free or reused by a live process, as on CI run 45848223717 (2026-11-26).
    /// <see cref="Process.GetProcessById(int)"/> is no oracle here: it throws for an exited
    /// process whether or not a handle is held.
    /// </para>
    /// <para>
    /// The operating-system check alone cannot kill the mutant that drops the hold, measured
    /// on 2026-11-26: with the stand-in's own handle closed, the id stayed openable for about
    /// 600 ms more, because something else on the machine briefly holds the process object.
    /// So the test also pins the hold itself: the sandbox keeps exactly one open handle for
    /// the id it returned, and closes it on disposal.
    /// </para>
    /// </remarks>
    [Fact]
    public void CreateSpec_KeepsTheWaitedIdBoundToTheExitedStandIn_UntilTheSandboxIsDisposed()
    {
        using var sandbox = new UpdateScriptSandbox();

        UpdateRelaunchSpec spec = sandbox.CreateSpec();

        IReadOnlyList<SafeProcessHandle> held = sandbox.ExitedStandInHandles;
        SafeProcessHandle standIn = Assert.Single(held);
        Assert.False(standIn.IsClosed, "the exited stand-in's handle was released before disposal");

        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, spec.ProcessId);
        try
        {
            Assert.NotEqual(IntPtr.Zero, handle);
            Assert.True(
                GetExitCodeProcess(handle, out uint exitCode),
                "the exit code of the waited process could not be read");
            Assert.NotEqual(StillActive, exitCode);
        }
        finally
        {
            if (handle != IntPtr.Zero)
            {
                CloseHandle(handle);
            }
        }

        sandbox.Dispose();
        Assert.True(standIn.IsClosed, "disposing the sandbox must release the hold on the stand-in");
    }

    /// <summary>Right to ask only whether a process exists and how it ended.</summary>
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>The exit code GetExitCodeProcess reports for a process that has not ended.</summary>
    private const uint StillActive = 259;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task GeneratedScript_ParsesWithoutErrors_InAllFourEmissionVariants(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);

        // The elevated emission is the branch no execution test may ever take, because
        // -Verb RunAs raises a consent prompt. It is also the production default, since
        // the installer targets a directory the user cannot write. Parsing is the only
        // mechanical cover it can have, and a parse error is the failure that strands a
        // user completely.
        var written = new List<string>();
        foreach (bool elevated in new[] { false, true })
        {
            foreach (bool withLog in new[] { false, true })
            {
                UpdateRelaunchSpec spec = sandbox.CreateSpec(
                    requiresElevation: elevated,
                    withLog: withLog);
                UpdateScriptSandbox.AssertFenced(spec, sandbox.Root);
                string path = Path.Combine(
                    sandbox.Root,
                    $"variant-{(elevated ? "elevated" : "plain")}-{(withLog ? "log" : "nolog")}.ps1");
                await File.WriteAllTextAsync(path, UpdateRelaunchScript.Build(spec));
                written.Add(path);
            }
        }

        Assert.Equal(4, written.Count);

        string parserPath = Path.Combine(sandbox.Root, "parse-variants.ps1");
        await File.WriteAllTextAsync(parserPath, ParserScript(written));

        ScriptRun run = await RunHostAsync(powerShellHost, parserPath, markerPath: null);

        Assert.True(
            run.ExitCode == 0,
            $"the generated script does not parse.\nstdout:\n{run.StandardOutput}\nstderr:\n{run.StandardError}");
    }

    /// <summary>
    /// The mandatory gate, reached and refused on its own terms: a properly signed
    /// installer whose bytes do not match the hash the application obtained.
    /// </summary>
    /// <remarks>
    /// Its neighbour is named after this gate but never reaches it - a non-PE file is
    /// turned back at the signature line, recording the Preparation stage. So did any
    /// host where Get-AuthenticodeSignature was unavailable, which is how that test came
    /// to pass on a runner for a reason of its own.
    /// <para>
    /// This one asserts the recorded STAGE rather than merely a non-zero exit code, so
    /// no earlier abort can satisfy it: an abort before the hash is compared records
    /// Preparation, never IntegrityRejected.
    /// </para>
    /// </remarks>
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_HashMismatch_RefusesAtTheMandatoryGate(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();

        // A real, signature-clean executable, so nothing turns it back before the hash.
        sandbox.PlaceInstaller(exitCode: 0);
        sandbox.ExpectedSha256Override = new string('0', 64);

        ScriptRun run = await sandbox.RunAsync(powerShellHost);

        Assert.True(run.ExitCode != 0, "a hash mismatch must not report success");
        Assert.False(
            sandbox.SequenceContainsRole(InstallerRole),
            "an installer whose bytes are not the ones verified must never run");

        string recorded = UpdateScriptSandbox.ReadSharedText(sandbox.FailureRecordPath);
        UpdateFailureRecord? record = JsonSerializer.Deserialize<UpdateFailureRecord>(
            recorded,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(record);
        Assert.Equal(UpdateOutcomeStage.IntegrityRejected, record!.Stage);

        // The refusal must not cost the user their application.
        await sandbox.WaitForRoleAsync(RelaunchRole);
    }

    /// <summary>
    /// The application started from a PowerShell 7 session still gets an Authenticode verdict
    /// from its relauncher.
    /// </summary>
    /// <remarks>
    /// Measured on 2026-10-01 (CI run 36870815225, and on a developer machine): Windows
    /// PowerShell 5.1 handed PowerShell 7's PSModulePath resolves Microsoft.PowerShell.Security
    /// to PowerShell 7's manifest, cannot load it, and has no Get-AuthenticodeSignature. The
    /// script then carries on without a verdict, as it is designed to - but for a reason that
    /// has nothing to do with the package. Discriminating only where PowerShell 7 is installed,
    /// since its home is what the inherited path names; the CI runner has it.
    /// </remarks>
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_InheritedFromAPowerShell7Session_StillObtainsTheAuthenticodeVerdict(
        string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);
        sandbox.ExpectedSha256Override = new string('0', 64);
        sandbox.InheritedModulePathOverride = PowerShell7SessionModulePath();

        ScriptRun run = await sandbox.RunAsync(powerShellHost);

        string transcript = sandbox.ReadTranscript();
        Assert.DoesNotContain(UnavailableVerdictWarning, transcript, StringComparison.Ordinal);

        // Reached the mandatory gate and refused there, so the absence above is a run that got
        // past the signature line rather than one that never reached it.
        UpdateFailureRecord? record = await sandbox.ReadFailureRecordAsync();
        Assert.NotNull(record);
        Assert.Equal(UpdateOutcomeStage.IntegrityRejected, record!.Stage);
        Assert.True(run.ExitCode != 0, "a hash mismatch must not report success");
        await sandbox.WaitForRoleAsync(RelaunchRole);
    }

    /// <summary>
    /// No Authenticode verdict is not a pass: the mandatory hash gate still refuses, and the
    /// missing verdict is said in the transcript rather than skipped in silence.
    /// </summary>
    /// <remarks>
    /// The verdict is advisory by design (PR #247) and the SHA-256 comparison is the gate. Until
    /// now this branch ran only by accident, on a CI runner, under one host; its tests read the
    /// script's text. Run here on purpose under both hosts.
    /// </remarks>
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_AuthenticodeVerdictUnavailable_StillRefusesAtTheHashGateAndSaysSo(
        string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);
        sandbox.ExpectedSha256Override = new string('0', 64);
        sandbox.WithholdAuthenticodeVerdict = true;

        ScriptRun run = await sandbox.RunAsync(powerShellHost);

        Assert.True(run.ExitCode != 0, "a hash mismatch must not report success");
        Assert.False(
            sandbox.SequenceContainsRole(InstallerRole),
            "an installer whose bytes are not the ones verified must never run, verdict or not");

        UpdateFailureRecord? record = await sandbox.ReadFailureRecordAsync();
        Assert.NotNull(record);
        Assert.Equal(UpdateOutcomeStage.IntegrityRejected, record!.Stage);

        string transcript = sandbox.ReadTranscript();
        Assert.Contains(UnavailableVerdictWarning, transcript, StringComparison.Ordinal);
        Assert.Contains(UpdateScriptSandbox.WithheldVerdictMessage, transcript, StringComparison.Ordinal);

        await sandbox.WaitForRoleAsync(RelaunchRole);
    }

    /// <remarks>
    /// Informational rather than blocking, and the reason is a named limitation rather
    /// than a flake - but NOT the limitation this remark used to name. The reading below
    /// replaces one that the runner's own transcript falsified once #243 started
    /// uploading it.
    /// <para>
    /// The failure is confined to Windows PowerShell 5.1. The same test, on the same
    /// runner, in the same run, PASSES under PowerShell 7 - same Start-Process, same
    /// window station - so neither of those can be the cause. What the transcript shows
    /// instead: Microsoft.PowerShell.Security fails to import, its extended type data
    /// declaring members of System.Security.AccessControl.ObjectSecurity that are
    /// already present, so Get-AuthenticodeSignature does not exist and the script
    /// terminates at the signature line under $ErrorActionPreference = 'Stop'.
    /// Start-Process is never reached at all. The installer file being gone afterwards
    /// proves only that the outer finally ran.
    /// </para>
    /// <para>
    /// That was a product defect rather than a harness one, and it is recorded as
    /// BL-0091: the application falls back to powershell.exe wherever PowerShell 7 is
    /// absent, so on such a machine no update could install. Left running rather than
    /// silenced: it still executes, its failure is still reported, and it is a real
    /// oracle under PowerShell 7 and on a developer machine, where the ordering mutant
    /// is also measured.
    /// </para>
    /// <para>
    /// <b>THAT REASON IS FIXED AND NO LONGER APPLIES.</b> PR #247 made obtaining the
    /// Authenticode verdict non-fatal, and four independent post-fix CI runs pass 8 of 8
    /// cases under BOTH hosts, 6 to 7 seconds apiece. The label is kept for a DIFFERENT
    /// and weaker reason, stated here so nobody mistakes one for the other: on
    /// 2026-08-23 this class failed once, 1 case of 16, on a 16-core developer machine,
    /// and the identity of that case was destroyed by re-running before the output was
    /// captured. Four captured runs afterwards were clean.
    /// </para>
    /// <para>
    /// So removal is blocked on CHARACTERISING that observation, not on its absence -
    /// see BL-0067, which exists for this family of process-spawning timeouts. Promoting
    /// these to the blocking lane on the strength of "the old reason is gone" would
    /// replace one unmeasured claim with another.
    /// </para>
    /// </remarks>
    [Trait("Category", "CIUnstable")]
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_InstallerSucceeds_RunsInstallerAndRelaunches(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);

        ScriptRun run = await sandbox.RunAsync(powerShellHost);

        await sandbox.WaitForRoleAsync(InstallerRole);
        await sandbox.WaitForRoleAsync(RelaunchRole);
        Assert.False(File.Exists(sandbox.InstallerPath), "the installer should be removed");
        Assert.False(File.Exists(sandbox.ScriptPath), "the script should delete itself");

        // The success path now leaves an account of itself. Before this, it wrote nothing:
        // a relaunch that ran and a relaunch that never happened produced identical
        // transcripts, and BL-0067 spent a fortnight unable to tell them apart.
        string transcript = sandbox.ReadTranscript();
        Assert.Contains("relaunch starting after stage", transcript, StringComparison.Ordinal);
        Assert.Contains("relaunch started process id", transcript, StringComparison.Ordinal);
        Assert.DoesNotContain("relaunch skipped", transcript, StringComparison.Ordinal);
        Assert.Contains(
            "relaunch skipped",
            "heimdall-update: relaunch skipped, stage ApplicationStillRunning",
            StringComparison.Ordinal);

        // The exit code is pinned by the staging test beside this one, which is the
        // place where a non-zero code has a named cause.
        _ = run;
    }

    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_IntegrityRejected_StillRelaunchesAndCleansUp(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();

        // Measured: a non-PE file reports UnknownError, which is neither Valid nor
        // NotSigned, so the signature gate throws before the installer is ever launched.
        sandbox.PlaceNonExecutableInstaller();

        ScriptRun run = await sandbox.RunAsync(powerShellHost);

        // KNOWN WEAKNESS, recorded rather than left to be rediscovered. Both assertions
        // below are satisfied by ANY abort before the installer launches, so on a host
        // where Get-AuthenticodeSignature is unavailable this test passes without ever
        // exercising the hash gate it exists for - which is exactly what happens on a
        // GitHub runner under Windows PowerShell 5.1. Tightening it to name the stage
        // that failed would make it red there, correctly, which is why it belongs with
        // the fix in BL-0091 rather than ahead of it.
        Assert.True(run.ExitCode != 0, "a rejected installer must not report success");
        Assert.False(sandbox.SequenceContainsRole(InstallerRole), "the installer must never have run");

        // The whole purpose of the outer finally: the user gets their application back
        // even when the update was refused.
        await sandbox.WaitForRoleAsync(RelaunchRole);
        Assert.False(File.Exists(sandbox.ScriptPath), "the script should delete itself");
    }

    /// <remarks>
    /// Measured before the fix: the staging Remove-Item carried no -Recurse, so against
    /// a non-empty directory it asked for confirmation. Under -NonInteractive that
    /// request raises PSInvalidOperationException - "PowerShell is in NonInteractive
    /// mode. Read and Prompt functionality is not available." - and -ErrorAction
    /// SilentlyContinue does NOT suppress it, because it is an InvalidOperation from the
    /// host rather than an error from the cmdlet. With $ErrorActionPreference = 'Stop'
    /// at the top of the script, that terminated the rest of the finally, left the
    /// directory with the installer inside it, and exited the host non-zero.
    /// <para>
    /// This fixture makes staging non-empty by construction - the stand-in is an apphost
    /// and needs companions a real installer does not - so it is the natural place to
    /// pin the cleanup. Informational for the same reason as its neighbours: one
    /// uncharacterised local failure of this family, see BL-0067.
    /// </para>
    /// </remarks>
    [Trait("Category", "CIUnstable")]
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_StagingDirectoryNotEmpty_IsRemovedAndTheHostExitsCleanly(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);

        ScriptRun run = await sandbox.RunAsync(powerShellHost);

        await sandbox.WaitForRoleAsync(InstallerRole);
        await sandbox.WaitForRoleAsync(RelaunchRole);

        Assert.False(
            Directory.Exists(sandbox.StageDirectory),
            $"the staging directory must be removed with everything in it.{Environment.NewLine}{run.StandardError}");
        Assert.True(
            run.ExitCode == 0,
            $"a successful update must leave the host with a clean exit code.{Environment.NewLine}{run.StandardError}");
    }

    /// <summary>
    /// A Wait-Process timeout is an error the script suppresses on purpose, because an
    /// already-exited process reports one too. Before the probe that follows it, the
    /// two were indistinguishable: the installer ran over the live application, which
    /// Inno Setup then force-closed mid-session.
    /// </summary>
    /// <remarks>
    /// The waited process is this test host, which does not exit, and the wait is one
    /// second so the refusal is reached quickly. Nothing may run afterwards: not the
    /// installer, and not a second instance of an application that is still there.
    /// </remarks>
    [Trait("Category", "CIUnstable")]
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_ApplicationStillRunning_RefusesToInstallAndRecordsTheStage(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);
        sandbox.WaitedProcessIdOverride = Environment.ProcessId;
        sandbox.WaitedProcessStartTimeOverride = CurrentProcessStartTimeUtc();
        sandbox.WaitTimeoutSecondsOverride = 1;

        ScriptRun run = await sandbox.RunAsync(powerShellHost);

        Assert.True(run.ExitCode != 0, "a refused update must not report success");
        Assert.False(
            sandbox.SequenceContainsRole(InstallerRole),
            "the installer must never run over a live application");

        UpdateFailureRecord? record = await sandbox.ReadFailureRecordAsync();
        Assert.NotNull(record);
        Assert.Equal(UpdateOutcomeStage.ApplicationStillRunning, record!.Stage);
        Assert.False(record.HasExitCode);

        // The application is still running, so it must not be started again. The host
        // has exited by now, and the relaunch is started without -Wait, so a short
        // settle covers the only window in which a wrong launch could still land.
        await Task.Delay(SettleAfterHostExit);
        Assert.False(
            sandbox.SequenceContainsRole(RelaunchRole),
            "an application that never exited must not be relaunched");

        // And it SAYS so. A relaunch that does not happen used to leave the same silence as
        // one that happened and produced nothing, which is the whole reason BL-0067 could
        // not be read. The control keeps the absence assertion below from being vacuous.
        string transcript = sandbox.ReadTranscript();
        Assert.Contains("relaunch skipped, stage", transcript, StringComparison.Ordinal);
        Assert.DoesNotContain("relaunch started process id", transcript, StringComparison.Ordinal);
        Assert.Contains(
            "relaunch started process id",
            "heimdall-update: relaunch started process id 4242",
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The id the script waits on may belong to an unrelated process: the application exits
    /// before the script reaches its wait, and Windows hands the id on. Waiting on the bare id
    /// waited out the whole timeout and then refused the install AND skipped the relaunch.
    /// </summary>
    /// <remarks>
    /// The reuse is simulated with a live process (this test host) whose start time the spec
    /// gets wrong by one hour, which is what a recycled id looks like to the script. The
    /// timeout is long on purpose: a script that wrongly waits would sit in it and then
    /// record ApplicationStillRunning. The verdict is the stage and the installer having run;
    /// the elapsed time is only a loose backstop. Same lane as its siblings that run the
    /// installer (CIUnstable, informational).
    /// </remarks>
    [Trait("Category", "CIUnstable")]
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_ReusedProcessId_IsTreatedAsExited(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);
        sandbox.WaitedProcessIdOverride = Environment.ProcessId;
        sandbox.WaitedProcessStartTimeOverride = CurrentProcessStartTimeUtc() - ReusedIdStartTimeSkew.Ticks;
        sandbox.WaitTimeoutSecondsOverride = ReusedIdWaitTimeoutSeconds;

        var stopwatch = Stopwatch.StartNew();
        ScriptRun run = await sandbox.RunAsync(powerShellHost);
        stopwatch.Stop();

        await sandbox.WaitForRoleAsync(InstallerRole);
        await sandbox.WaitForRoleAsync(RelaunchRole);

        Assert.True(
            sandbox.SequenceContainsRole(InstallerRole),
            $"the installer must run when the waited id belongs to another process.{Environment.NewLine}{run.StandardError}");
        Assert.Null(await sandbox.ReadFailureRecordAsync());
        Assert.True(sandbox.SequenceContainsRole(RelaunchRole), "the application must be relaunched");
        Assert.Contains(
            "belongs to another process, treated as exited",
            sandbox.ReadTranscript(),
            StringComparison.Ordinal);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(ReusedIdWaitTimeoutSeconds),
            "the script waited out the timeout on a process that is not the application");
    }

    /// <summary>The test host's own start time, the way the application reports its own.</summary>
    private static long CurrentProcessStartTimeUtc()
    {
        using Process current = Process.GetCurrentProcess();
        return current.StartTime.ToFileTimeUtc();
    }

    /// <summary>How far off the reused id's recorded start time is: far beyond the tolerance.</summary>
    private static readonly TimeSpan ReusedIdStartTimeSkew = TimeSpan.FromHours(1);

    /// <summary>A timeout the reused-id test must finish well inside.</summary>
    private const int ReusedIdWaitTimeoutSeconds = 60;

    /// <summary>
    /// The production launch, end to end: the real -EncodedCommand arguments from
    /// <see cref="UpdateRelaunchScript.BuildPowerShellArguments"/>, under the host
    /// production resolves, against the emitted script. Until this test existed the
    /// bootstrap had zero execution coverage; every other case here runs -File.
    /// </summary>
    [Trait("Category", "CIUnstable")]
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Bootstrap_RunsTheEmittedScript_ThroughTheProductionArguments(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);

        ScriptRun run = await sandbox.RunViaBootstrapAsync(powerShellHost);

        await sandbox.WaitForRoleAsync(InstallerRole);
        await sandbox.WaitForRoleAsync(RelaunchRole);
        Assert.False(File.Exists(sandbox.FailureRecordPath), "a successful update leaves no failure record");

        // Exactly one relaunch: the script owns it, and the bootstrap must not add a
        // second instance on top.
        await Task.Delay(SettleAfterHostExit);
        Assert.Equal(1, sandbox.CountRole(RelaunchRole));
        Assert.True(run.ExitCode == 0, $"clean run expected.{Environment.NewLine}{run.StandardError}");
    }

    /// <summary>
    /// All three relaunch forms hand the data directory to the application as one argument,
    /// through a name with a space, an ampersand and an apostrophe.
    /// </summary>
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Relaunch_OnADataDirectory_HandsItToTheApplication(string powerShellHost)
    {
        foreach (string form in new[] { "plain", "command processor", "bootstrap" })
        {
            using var sandbox = new UpdateScriptSandbox();
            sandbox.PlaceInstaller(exitCode: 0);
            string dataRoot = Path.Combine(sandbox.Root, "my data & it's");
            sandbox.DataRootOverride = dataRoot;
            if (form == "command processor")
            {
                sandbox.StandardErrorPathOverride = Path.Combine(sandbox.Root, "logs", "stderr.log");
            }

            if (form == "bootstrap")
            {
                await sandbox.RunViaBootstrapAsync(
                    powerShellHost,
                    tamperAfterHashing: path => File.AppendAllText(path, "#"));
            }
            else
            {
                await sandbox.RunAsync(powerShellHost);
            }

            await sandbox.WaitForRoleAsync(RelaunchRole);
            Assert.Equal(new[] { "--data-dir", dataRoot }, sandbox.RelaunchArguments());
        }
    }

    /// <summary>
    /// The bootstrap's SHA-256 refusal is correct and must stay; what it used to cost
    /// was the application. A script changed on disk after the application pinned its
    /// digest is refused, recorded as a preparation failure, and the application comes
    /// back.
    /// </summary>
    [Trait("Category", "CIUnstable")]
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Bootstrap_ScriptChangedAfterHashing_RefusesAndStillRelaunches(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);

        ScriptRun run = await sandbox.RunViaBootstrapAsync(
            powerShellHost,
            tamperAfterHashing: path => File.AppendAllText(path, "Write-Output 'tampered'"));

        Assert.True(run.ExitCode != 0, "a tampered script must not report success");
        Assert.False(sandbox.SequenceContainsRole(InstallerRole), "a tampered script must never reach the installer");

        UpdateFailureRecord? record = await sandbox.ReadFailureRecordAsync();
        Assert.NotNull(record);
        Assert.Equal(UpdateOutcomeStage.Preparation, record!.Stage);

        await sandbox.WaitForRoleAsync(RelaunchRole);
    }

    /// <summary>
    /// A script that does not parse never runs a single statement, so its own finally
    /// is never installed. The bootstrap is the only thing that can bring the
    /// application back in that case.
    /// </summary>
    [Trait("Category", "CIUnstable")]
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Bootstrap_ScriptThatDoesNotParse_StillRelaunches(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);

        ScriptRun run = await sandbox.RunViaBootstrapAsync(
            powerShellHost,
            scriptTextOverride: "if ($true) {" + Environment.NewLine);

        Assert.True(run.ExitCode != 0, "a script that does not parse must not report success");
        Assert.False(sandbox.SequenceContainsRole(InstallerRole), "nothing of the script may have run");

        UpdateFailureRecord? record = await sandbox.ReadFailureRecordAsync();
        Assert.NotNull(record);
        Assert.Equal(UpdateOutcomeStage.Preparation, record!.Stage);

        await sandbox.WaitForRoleAsync(RelaunchRole);
    }

    /// <summary>
    /// Every value the spec contributes lands inside a single-quoted literal, where
    /// subexpressions, backticks and double quotes are inert. Parsed rather than run:
    /// these paths do not exist, and parsing is the property under test.
    /// </summary>
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task GeneratedScript_WithHostilePaths_StillParses(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);

        string hostileDirectory = Path.Combine(sandbox.Root, "$(Get-Date)`n\"quoted\" o'brien");
        UpdateRelaunchSpec spec = sandbox.CreateSpec() with
        {
            InstallerPath = Path.Combine(hostileDirectory, "setup.exe"),
            TargetExecutablePath = Path.Combine(hostileDirectory, "app.exe"),
            ScriptPath = Path.Combine(hostileDirectory, "relaunch.ps1"),
            StagingDirectory = hostileDirectory,
            LogPath = Path.Combine(hostileDirectory, "log.txt"),
            FailureRecordPath = Path.Combine(hostileDirectory, "failure.json"),
        };
        UpdateScriptSandbox.AssertFenced(spec, sandbox.Root);

        string path = Path.Combine(sandbox.Root, "hostile.ps1");
        await File.WriteAllTextAsync(path, UpdateRelaunchScript.Build(spec));
        string parserPath = Path.Combine(sandbox.Root, "parse-hostile.ps1");
        await File.WriteAllTextAsync(parserPath, ParserScript(new[] { path }));

        ScriptRun run = await RunHostAsync(powerShellHost, parserPath, markerPath: null);

        Assert.True(
            run.ExitCode == 0,
            $"the generated script does not parse with hostile paths.{Environment.NewLine}{run.StandardOutput}{Environment.NewLine}{run.StandardError}");
    }

    /// <summary>
    /// A user profile named with a typographic apostrophe keeps every path intact, in the
    /// script and in the bootstrap, read the way production reads them.
    /// </summary>
    /// <remarks>
    /// PowerShell ends a single-quoted string on U+2018 to U+201B as well as on the apostrophe.
    /// Production hands both texts to the parser intact: the bootstrap travels as UTF-16 through
    /// -EncodedCommand, and the bootstrap reads the script as UTF-8 before Invoke-Expression. So
    /// this parses both from UTF-8 with ParseInput, never with ParseFile, which in Windows
    /// PowerShell reads a file without a byte order mark as ANSI and turns U+2019 into three
    /// harmless characters. The expected value comes from a file, never through the escaper
    /// under test.
    /// </remarks>
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task GeneratedScript_WithTypographicApostropheInProfilePath_KeepsThePathIntact(
        string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: 0);

        string profileDirectory = Path.Combine(sandbox.Root, "O" + (char)0x2019 + "Brien");
        string targetExecutablePath = Path.Combine(profileDirectory, "Heimdall.exe");
        UpdateRelaunchSpec spec = sandbox.CreateSpec() with
        {
            TargetExecutablePath = targetExecutablePath,
            ScriptPath = Path.Combine(profileDirectory, "relaunch.ps1"),
        };
        UpdateScriptSandbox.AssertFenced(spec, sandbox.Root);

        string arguments = UpdateRelaunchScript.BuildPowerShellArguments(
            spec.ScriptPath,
            new string('a', 64),
            targetExecutablePath,
            spec.FailureRecordPath);
        const string encodedMarker = "-EncodedCommand ";
        string bootstrap = Encoding.Unicode.GetString(Convert.FromBase64String(
            arguments[(arguments.IndexOf(encodedMarker, StringComparison.Ordinal) + encodedMarker.Length)..]));

        await File.WriteAllTextAsync(Path.Combine(sandbox.Root, "main.txt"), UpdateRelaunchScript.Build(spec));
        await File.WriteAllTextAsync(Path.Combine(sandbox.Root, "bootstrap.txt"), bootstrap);
        await File.WriteAllTextAsync(Path.Combine(sandbox.Root, "expected.txt"), targetExecutablePath);
        string checkerPath = Path.Combine(sandbox.Root, "check-typographic.ps1");
        await File.WriteAllTextAsync(checkerPath, TypographicPathCheckerScript);

        ScriptRun run = await RunHostAsync(powerShellHost, checkerPath, markerPath: null);

        Assert.True(
            run.ExitCode == 0,
            $"a typographic apostrophe in the profile path broke the relauncher.{Environment.NewLine}"
            + $"{run.StandardOutput}{Environment.NewLine}{run.StandardError}");
    }

    /// <summary>
    /// Parses main.txt and bootstrap.txt beside it as UTF-8 and requires each to parse and to
    /// hold expected.txt as one whole single-quoted string.
    /// </summary>
    private const string TypographicPathCheckerScript = """
        $failed = 0
        $expected = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'expected.txt'), [System.Text.Encoding]::UTF8)
        foreach ($name in 'main.txt', 'bootstrap.txt') {
            $text = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot $name), [System.Text.Encoding]::UTF8)
            $tokens = $null
            $errors = $null
            $ast = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errors)
            if ($errors -and $errors.Count -gt 0) {
                $failed = 1
                Write-Output "PARSE-ERROR $name"
                foreach ($e in $errors) { Write-Output "  $($e.Message)" }
                continue
            }

            $whole = $ast.FindAll({
                param($node)
                $node -is [System.Management.Automation.Language.StringConstantExpressionAst] -and
                $node.StringConstantType -eq 'SingleQuoted' -and
                [System.String]::Equals($node.Value, $expected, [System.StringComparison]::Ordinal)
            }, $true)
            if (@($whole).Count -eq 0) {
                $failed = 1
                Write-Output "PATH-ALTERED $name"
            } else {
                Write-Output "OK $name"
            }
        }

        exit $failed
        """;

    /// <remarks>
    /// The oracle for the whole detection change. Write-Error under ErrorActionPreference
    /// Stop is a TERMINATING error, so a record write placed after it is dead code that
    /// still contains every substring a text assertion could search for, in a plausible
    /// order. Only running the script can tell the two apart.
    /// <para>
    /// Informational for the same reason as its neighbours, and that reason has changed
    /// twice. It used to fail on a GitHub runner under Windows PowerShell 5.1 because
    /// Microsoft.PowerShell.Security would not import and the script died at
    /// Get-AuthenticodeSignature; PR #247 fixed that, and four post-fix runs pass under
    /// both hosts. What keeps the label now is one uncharacterised local failure - see
    /// the fuller account on Execute_InstallerSucceeds_RunsInstallerAndRelaunches, and
    /// BL-0067.
    /// </para>
    /// </remarks>
    [Trait("Category", "CIUnstable")]
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_InstallerExitsNonZero_WritesTheFailureRecordAndStillRelaunches(
        string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: InnoSetupExitCode.FatalInstallError);

        ScriptRun run = await sandbox.RunAsync(powerShellHost);

        await sandbox.WaitForRoleAsync(InstallerRole);

        string recorded = UpdateScriptSandbox.ReadSharedText(sandbox.FailureRecordPath);
        UpdateFailureRecord? record = JsonSerializer.Deserialize<UpdateFailureRecord>(
            recorded,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(record);
        Assert.Equal(UpdateFailureRecord.CurrentSchemaVersion, record!.SchemaVersion);
        Assert.Equal(UpdateOutcomeStage.InstallerExit, record.Stage);
        Assert.Equal(InnoSetupExitCode.FatalInstallError, record.InstallerExitCode);
        Assert.True(record.HasExitCode);

        // The refusal must not cost the user their application.
        await sandbox.WaitForRoleAsync(RelaunchRole);
        Assert.True(run.ExitCode != 0, "a failing installer must not report success");
    }

    /// <remarks>
    /// Waits for the relaunch as well as the installer. It used to stop at the installer, so
    /// both of its cases returned while the relaunched stand-in was still starting, and the
    /// sandbox was deleted under it: on 2026-10-02, 20 runs of 20 left a ".NET Runtime" event
    /// saying the stand-in's own assembly did not exist (exit 0x8000809A), and one lane run left
    /// a modal "0xc0000142" dialog for relaunch-target.exe on the desktop at the second case's
    /// slot. Nothing observed either: the test had already passed.
    /// </remarks>
    [Trait("Category", "CIUnstable")]
    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public async Task Execute_InstallerSucceeds_WritesNoFailureRecord(string powerShellHost)
    {
        using var sandbox = new UpdateScriptSandbox();
        sandbox.PlaceInstaller(exitCode: InnoSetupExitCode.Success);

        await sandbox.RunAsync(powerShellHost);
        await sandbox.WaitForRoleAsync(InstallerRole);

        // Guards the over-correction of recording a failure on every run, which the
        // version check would then have to mop up.
        Assert.False(
            File.Exists(sandbox.FailureRecordPath),
            "a successful install must leave no failure record");

        // The relaunch is part of a successful update, and its marker is the only proof that
        // the relaunched process reached its own code: the transcript says a process was
        // created, not that it started.
        await sandbox.WaitForRoleAsync(RelaunchRole);
    }

    /// <summary>
    /// The recorded sequence stays readable while a stand-in still owns the write handle.
    /// </summary>
    /// <remarks>
    /// A Windows handle outlives the process that opened it by a moment, so a read taken the
    /// instant a stand-in exits can still meet the writer. Opening with the default share mode
    /// then throws - not because the sequence is wrong, but because someone else is holding it -
    /// and the run fails on the reading of a result it had already produced correctly (CI,
    /// 2026-08-26). This pins the sharing rather than the timing: it is deterministic, and it
    /// goes red the moment any of those reads goes back to the default.
    /// </remarks>
    [Fact]
    public void TheRecordedSequence_IsReadable_WhileAWriterStillHoldsTheHandle()
    {
        using UpdateScriptSandbox sandbox = new();
        File.WriteAllText(sandbox.SequencePath, $"{InstallerRole}|0{Environment.NewLine}");

        // The handle a PowerShell child keeps for a moment after it has exited. Its own share
        // mode is permissive: what decides the outcome is the share mode the reader asks for.
        using FileStream stillHeld = new(
            sandbox.SequencePath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);

        Assert.True(
            sandbox.SequenceContainsRole(InstallerRole),
            "the sequence was recorded, so reading it must not depend on whether the writer has "
            + "let go of the file yet");
    }

    /// <summary>Resolves the PowerShell hosts the way the production host does.</summary>
    private static IReadOnlyList<string> ResolveHosts()
    {
        var found = new List<string>();
        string pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string name in new[] { "pwsh.exe", "powershell.exe" })
        {
            foreach (string directory in pathVariable.Split(
                Path.PathSeparator,
                StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(directory.Trim(), name);
                if (File.Exists(candidate))
                {
                    found.Add(candidate);
                    break;
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The stand-in records its marker even while a reader holds the file against writers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is BL-0067, reproduced deterministically. The wait loop polls the marker file
    /// every 25 ms, and its poll used <c>File.ReadAllText</c>, which asks for
    /// <see cref="FileShare.Read"/> - denying writers. The stand-in appended with
    /// <c>File.AppendAllText</c>, with no retry and nothing catching. Landing inside one of
    /// those windows killed it: no marker, no message, and a host that had already exited 0.
    /// Five CI occurrences carried exactly that signature before the cause was found, and
    /// the last of them said "id 7776 is gone, so it exited before this was read".
    /// </para>
    /// <para>
    /// The reader now shares the handle, so this collision should no longer arise in the
    /// harness. The stand-in is hardened anyway, because a stand-in that dies silently when
    /// somebody else opens the file can only be diagnosed once - and this test is what
    /// proves it survives, rather than an argument that the reader will always behave.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task StandIn_RecordsItsMarker_WhileAReaderHoldsTheFileAgainstWriters()
    {
        string marker = Path.Combine(
            Path.GetTempPath(),
            $"heimdall-bl0067-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(marker, $"installer|0{Environment.NewLine}");

        using ManualResetEventSlim release = new(false);
        using ManualResetEventSlim held = new(false);

        // A dedicated thread, not a pool work item: releasing the file must not wait for a
        // pool thread, because the stand-in's retry budget runs while the pool may be starved.
        Exception? holderFailure = null;
        Thread holder = new(() =>
        {
            try
            {
                // Exactly the share mode the old poll used.
                using FileStream denyingWriters = new(
                    marker, FileMode.Open, FileAccess.Read, FileShare.Read);
                held.Set();
                release.Wait();
            }
            catch (Exception ex)
            {
                // Reported by the test's own assertion: an exception on a raw thread would end
                // the test host.
                holderFailure = ex;
            }
            finally
            {
                held.Set();
            }
        })
        {
            IsBackground = true,
            Name = "marker-holder",
        };
        holder.Start();

        try
        {
            // The handle has to be open before the stand-in starts. Start them in the other
            // order and the stand-in can win the race, writing its marker without ever meeting
            // the collision this test exists to reproduce.
            Assert.True(held.Wait(CollisionDeadline), "the competing handle was never opened");
            Assert.True(holderFailure is null, $"the competing handle could not be opened: {holderFailure}");

            using Process stub = Process.Start(new ProcessStartInfo(StubPath())
            {
                ArgumentList = { "--marker", marker, "--role", RelaunchRole, "--exit-code", "0" },
                UseShellExecute = false,
                RedirectStandardError = true,
            }) ?? throw new InvalidOperationException("the stand-in did not start");

            // Waited for, not assumed. The stand-in says so the first time it is refused,
            // and only then is the handle released - so the contention this test exists to
            // reproduce is proved to have happened rather than inferred from a delay that a
            // slow start could sit outside. It also means no clock decides the verdict, so
            // the case belongs in the blocking lane rather than the informational one.
            string announcement = await ReadUntilAsync(
                stub.StandardError, StandInMarkerBusyNotice, CollisionDeadline);

            release.Set();
            Assert.True(holder.Join(CollisionDeadline), "the holder thread did not end");

            string stderr = announcement + await stub.StandardError.ReadToEndAsync();
            await stub.WaitForExitAsync();

            Assert.True(
                stub.ExitCode == 0,
                $"the stand-in died instead of waiting for the reader (exit {stub.ExitCode}): {stderr}");
            Assert.Contains(
                $"{RelaunchRole}|0",
                UpdateScriptSandbox.ReadSharedText(marker),
                StringComparison.Ordinal);
        }
        finally
        {
            release.Set();
            holder.Join(CollisionDeadline);
            File.Delete(marker);
        }
    }

    /// <summary>
    /// A sandbox disposed while a stand-in is still starting from it lets that stand-in run.
    /// </summary>
    /// <remarks>
    /// Deterministic without a clock: the stand-in is started and the sandbox disposed at once,
    /// with nothing between them. A delete that does not wait reaches the companions well before
    /// the stand-in resolves its assembly (measured 2026-10-02: every one of 52 launches, deleted
    /// from 0 to 200 ms after the start, exited 0x8000809A, "the application to execute does not
    /// exist"). So the exit code below is the verdict, and the mutant that drops the wait fails it.
    /// </remarks>
    [Fact]
    public void Dispose_StandInStillStarting_IsLetRunBeforeTheSandboxIsDeleted()
    {
        Process standIn;
        using (var sandbox = new UpdateScriptSandbox())
        {
            var psi = new ProcessStartInfo(sandbox.TargetExecutablePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.Environment.Remove(MarkerEnvironmentVariable);
            psi.Environment.Remove(ExitCodeEnvironmentVariable);
            standIn = Process.Start(psi)
                ?? throw new InvalidOperationException("the stand-in did not start");
        }

        using (standIn)
        {
            Assert.True(
                standIn.WaitForExit(StandInExitDeadline),
                "the stand-in did not exit after the sandbox was disposed");
            Assert.True(
                standIn.ExitCode == 0,
                $"the stand-in died under the sandbox's disposal (exit 0x{standIn.ExitCode:X8})");
        }
    }

    /// <summary>
    /// Reads <paramref name="reader"/> until <paramref name="needle"/> has been seen.
    /// </summary>
    /// <remarks>
    /// Fails rather than waits when the stream ends first, which is what a stand-in that
    /// never retried looks like: it writes its refusal and exits, closing the pipe. That is
    /// how the <c>MarkerWriteBudget</c> mutant is killed structurally instead of by timing.
    /// </remarks>
    private static async Task<string> ReadUntilAsync(
        StreamReader reader,
        string needle,
        TimeSpan ceiling)
    {
        using CancellationTokenSource bound = new(ceiling);
        StringBuilder seen = new();

        while (!seen.ToString().Contains(needle, StringComparison.Ordinal))
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(bound.Token);
            }
            catch (OperationCanceledException)
            {
                Assert.Fail(
                    $"the stand-in never said it had been refused within {ceiling.TotalSeconds:F0} s. "
                    + $"It said: {seen}");
                throw;
            }

            if (line is null)
            {
                Assert.Fail(
                    "the stand-in ended without ever being refused, so the collision this "
                    + $"test reproduces did not happen. It said: {seen}");
            }

            seen.AppendLine(line);
        }

        return seen.ToString();
    }

    /// <summary>
    /// No read of a file the PowerShell host writes may ask for the default share mode.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the oracle for the reader's half of BL-0067, and it is a guard rather than a
    /// case because the defect is a call site, not a behaviour: <c>File.ReadAllText</c> asks
    /// for <see cref="FileShare.Read"/>, which DENIES writers, so a poll taken with it kills
    /// the stand-in that is trying to append. Reverting any of those reads turns this red.
    /// </para>
    /// <para>
    /// It exists because the same lesson has now been learned twice and travelled only
    /// partway both times. On 2026-08-26 three cold reads of the sequence file were moved to
    /// the shared handle and the wait loop's poll - the one read that runs concurrently with
    /// a writer by construction - was left behind. The failure record reads were left behind
    /// again after that. A guard is the only instrument that stops a third round.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryReadOfAFileTheHostWrites_AsksForTheSharedHandle()
    {
        var forbidden = new Regex(
            @"File\.ReadAll(?:Text|Lines|Bytes)(?:Async)?\(\s*(?:sandbox\.)?(?:SequencePath|LogPath|FailureRecordPath)\b",
            RegexOptions.CultureInvariant);

        // The matcher is checked against a sample it must match, so this absence assertion
        // cannot pass because the pattern quietly stopped matching anything at all. The
        // sample is a literal, and literals are blanked out of the scanned text below, so
        // it cannot match itself.
        Assert.Matches(forbidden, "await File.ReadAllTextAsync(SequencePath)");

        string path = Path.Combine(
            ViewSource.RepoRoot(),
            "tests",
            "Heimdall.App.Tests",
            "Services",
            "UpdateRelaunchScriptExecutionTests.cs");
        Assert.True(File.Exists(path), $"the harness source was not found at {path}");

        string source = ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(path));
        MatchCollection offenders = forbidden.Matches(source);

        Assert.True(
            offenders.Count == 0,
            "a file the PowerShell host writes is read with the default share mode, which "
            + "denies the writer and kills it: "
            + string.Join(", ", offenders.Select(m => m.Value)));
    }

    /// <summary>
    /// The module path a PowerShell 7 session hands a child that is not Windows PowerShell, such
    /// as the application: its personal, shared and home module directories first.
    /// </summary>
    private static string PowerShell7SessionModulePath()
    {
        PowerShellModuleRoots roots = PowerShellModuleRoots.ForCurrentUser();
        List<string> entries = [.. roots.PowerShell7];
        string? powerShell7 = ResolveHosts().FirstOrDefault(
            host => !WindowsPowerShellModulePath.IsWindowsPowerShell(host));
        if (powerShell7 is not null)
        {
            entries.Add(Path.Combine(
                Path.GetDirectoryName(powerShell7)!,
                WindowsPowerShellModulePath.ModulesDirectoryName));
        }

        entries.AddRange(roots.WindowsPowerShellDefaults);
        return string.Join(';', entries);
    }

    private static string StubPath()
    {
        string? path = typeof(UpdateRelaunchScriptExecutionTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateStubPath")
            ?.Value;

        Assert.False(
            string.IsNullOrWhiteSpace(path),
            "the build did not inject UpdateStubPath; the fixture reference is broken");
        return path!;
    }

    private static string AuthenticodeStatus(string filePath)
    {
        string host = ResolveHosts().FirstOrDefault()
            ?? throw new InvalidOperationException("no PowerShell host resolved");
        var psi = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(
            $"(Get-AuthenticodeSignature -LiteralPath '{UpdateRelaunchScript.EscapeSingleQuoted(filePath)}').Status");

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start PowerShell");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.Trim();
    }

    private static string ParserScript(IEnumerable<string> scriptPaths)
    {
        var sb = new StringBuilder();
        sb.AppendLine("$failed = 0");
        foreach (string path in scriptPaths)
        {
            sb.AppendLine($"$path = '{UpdateRelaunchScript.EscapeSingleQuoted(path)}'");
            sb.AppendLine("$tokens = $null");
            sb.AppendLine("$errors = $null");
            sb.AppendLine(
                "[void][System.Management.Automation.Language.Parser]::ParseFile("
                + "$path, [ref]$tokens, [ref]$errors)");
            sb.AppendLine("if ($errors -and $errors.Count -gt 0) {");
            sb.AppendLine("    $failed = 1");
            sb.AppendLine("    Write-Output \"PARSE-ERROR $path\"");
            sb.AppendLine("    foreach ($e in $errors) { Write-Output \"  $($e.Message)\" }");
            sb.AppendLine("} else {");
            sb.AppendLine("    Write-Output \"OK $path\"");
            sb.AppendLine("}");
        }

        sb.AppendLine("exit $failed");
        return sb.ToString();
    }

    private static Task<ScriptRun> RunHostAsync(
        string powerShellHost,
        string scriptPath,
        string? markerPath,
        int installerExitCode = 0,
        string? inheritedModulePath = null)
    {
        ProcessStartInfo psi = ProductionStartInfo(powerShellHost, string.Empty, inheritedModulePath);

        // The production flags, read from the production constant, so a change there
        // reaches this harness instead of quietly diverging from it. -File rather than
        // -EncodedCommand: both hosts wrap stderr in CLIXML even on a clean run, which
        // would make stderr useless as an oracle. The bootstrap tests take the other
        // route, through RunBootstrapHostAsync.
        foreach (string flag in UpdateRelaunchScript.PowerShellFlags.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries))
        {
            psi.ArgumentList.Add(flag);
        }

        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);

        return RunHostAsync(psi, powerShellHost, markerPath, installerExitCode);
    }

    /// <summary>
    /// Runs the host exactly as production does: one argument string from
    /// <see cref="UpdateRelaunchScript.BuildPowerShellArguments"/>, so the bootstrap
    /// that -EncodedCommand carries is the thing under test.
    /// </summary>
    private static Task<ScriptRun> RunBootstrapHostAsync(
        string powerShellHost,
        string productionArguments,
        string? markerPath,
        int installerExitCode,
        string? inheritedModulePath)
    {
        ProcessStartInfo psi = ProductionStartInfo(powerShellHost, productionArguments, inheritedModulePath);
        return RunHostAsync(psi, powerShellHost, markerPath, installerExitCode);
    }

    /// <summary>
    /// The start info production builds for the relauncher, with both streams redirected so the
    /// run can be read.
    /// </summary>
    /// <remarks>
    /// Built by the production method rather than beside it. The harness used to start the host
    /// with this process's environment as it stood, and on the CI runner that is a PowerShell 7
    /// session's: every Windows PowerShell case ran without Microsoft.PowerShell.Security, so none
    /// of them ever obtained the Authenticode verdict production obtains (CI run 36870815225).
    /// </remarks>
    /// <param name="inheritedModulePath">
    /// The PSModulePath the application is taken to have inherited; null takes this process's own,
    /// which is what production does.
    /// </param>
    private static ProcessStartInfo ProductionStartInfo(
        string powerShellHost,
        string arguments,
        string? inheritedModulePath)
    {
        ProcessStartInfo psi = SystemUpdateInstallerHost.CreateDetachedStartInfo(
            powerShellHost,
            arguments,
            inheritedModulePath ?? Environment.GetEnvironmentVariable(WindowsPowerShellModulePath.VariableName),
            PowerShellModuleRoots.ForCurrentUser(),
            File.Exists);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        return psi;
    }

    private static async Task<ScriptRun> RunHostAsync(
        ProcessStartInfo psi,
        string powerShellHost,
        string? markerPath,
        int installerExitCode)
    {

        if (markerPath is not null)
        {
            psi.Environment[MarkerEnvironmentVariable] = markerPath;
            psi.Environment[ExitCodeEnvironmentVariable] =
                installerExitCode.ToString(CultureInfo.InvariantCulture);
        }

        Stopwatch sinceStart = Stopwatch.StartNew();
        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException($"failed to start {powerShellHost}");

        // Both streams drained before the wait, or a full pipe buffer deadlocks the run.
        Task<string> stdout = ReadTimedAsync(process.StandardOutput, () => sinceStart.Elapsed);
        Task<string> stderr = ReadTimedAsync(process.StandardError, () => sinceStart.Elapsed);
        using var cts = new CancellationTokenSource(ScriptCeiling);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);

            // Everything this wait already knows goes into the message. It used to report
            // the host and nothing else, so the CI failure of 2026-08-24 - two PS 5.1 runs
            // over the ceiling while a third passed in 7 s - could not be told apart from a
            // script that never printed a line. The readers are already draining both
            // streams; killing the tree closes them, so awaiting here returns whatever the
            // child produced before it was stopped. Bounded, because a reader that does not
            // complete must not turn a timeout into a hang - and its own failure is
            // reported rather than swallowed, since "no output" and "could not read the
            // output" are different findings.
            throw new TimeoutException(
                $"relauncher script exceeded {ScriptCeiling.TotalSeconds} s under {powerShellHost}."
                + $" stdout: {await DrainAfterKillAsync(stdout)}"
                + $" stderr: {await DrainAfterKillAsync(stderr)}");
        }

        return new ScriptRun(process.ExitCode, await stdout, await stderr);
    }

    /// <summary>
    /// Returns what a stream reader captured before the process was killed.
    /// </summary>
    /// <remarks>
    /// Never throws: this runs while a <see cref="TimeoutException"/> is already being
    /// built, and losing the timeout to a secondary failure would replace a diagnosable
    /// report with a confusing one. What went wrong is reported in place of the text.
    /// </remarks>
    internal static async Task<string> DrainAfterKillAsync(Task<string> reader, TimeSpan? ceiling = null)
    {
        TimeSpan bound = ceiling ?? DrainAfterKillCeiling;
        try
        {
            Task finished = await Task.WhenAny(reader, Task.Delay(bound));
            if (!ReferenceEquals(finished, reader))
            {
                return "<not readable within "
                    + bound.TotalSeconds.ToString(CultureInfo.InvariantCulture)
                    + " s of the kill>";
            }

            string text = (await reader).Trim();
            return text.Length == 0 ? "<empty>" : text;
        }
        catch (Exception ex)
        {
            return $"<unreadable: {ex.GetType().Name}: {ex.Message}>";
        }
    }

    /// <summary>
    /// Reads a stream to its end, each line prefixed with the time since the host started.
    /// </summary>
    /// <remarks>
    /// CI run 36870815225 timed out after printing two lines, and nothing said whether the second
    /// came at one second or at fifty-nine, so the stall could not be placed before it or after
    /// it. Measured on 2026-10-01: both hosts flush each line to a redirected stream as it is
    /// written (a line written before a three-second sleep arrives at 0.3 s, not at 3.3 s), so the
    /// arrival time is a fair account of when the line was produced.
    /// </remarks>
    internal static async Task<string> ReadTimedAsync(StreamReader reader, Func<TimeSpan> elapsed)
    {
        StringBuilder read = new();
        while (await reader.ReadLineAsync() is { } line)
        {
            read.Append("[+")
                .Append(elapsed().TotalSeconds.ToString("F1", CultureInfo.InvariantCulture))
                .Append(" s] ")
                .AppendLine(line);
        }

        return read.ToString();
    }

    private sealed record ScriptRun(int ExitCode, string StandardOutput, string StandardError);

    /// <summary>
    /// A disposable directory tree laid out the way production lays one out, plus the
    /// fence that proves a run cannot escape it.
    /// </summary>
    private sealed class UpdateScriptSandbox : IDisposable
    {
        private ScriptRun? _lastRun;

        /// <summary>
        /// The exited stand-ins whose ids were handed to the script, kept open until the sandbox
        /// is disposed.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Windows never reuses a process id while a handle to the process object is open. The
        /// stand-in used to be disposed right after it exited, which released the last handle and
        /// freed the id; the next process created on the machine could then be given it, likely
        /// the PowerShell host started just after, or its console host. The script waits on that
        /// id, then probes it, and found a live process: on CI run 45848223717 (attempt 2,
        /// 2026-11-26, pwsh 7 host) <c>Execute_HashMismatch_RefusesAtTheMandatoryGate</c>
        /// recorded <c>ApplicationStillRunning</c> for that reason.
        /// </para>
        /// <para>
        /// Measured locally on 2026-11-26: an exited process whose handle the parent still holds
        /// is not returned by <c>Get-Process -Id</c>, and <c>Wait-Process -Id</c> returns in about
        /// 200 to 300 ms, under both pwsh 7 and Windows PowerShell 5.1. So holding the handle keeps
        /// the production semantics (an exited application) and removes the reuse window. A list,
        /// because <see cref="CreateSpec"/> can be called several times per sandbox.
        /// </para>
        /// </remarks>
        private readonly List<Process> _exitedStandIns = [];

        /// <summary>
        /// The operating-system handles held on the exited stand-ins, for a test to observe
        /// without a clock: they are open until the sandbox is disposed and closed after it.
        /// </summary>
        internal IReadOnlyList<SafeProcessHandle> ExitedStandInHandles =>
            _exitedStandIns.Select(process => process.SafeHandle).ToList();

        internal UpdateScriptSandbox()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "heimdall-bl0080",
                Guid.NewGuid().ToString("N"));
            StageDirectory = Path.Combine(Root, "stage");
            MarkerDirectory = Path.Combine(Root, "markers");
            RelaunchDirectory = Path.Combine(Root, "app");
            Directory.CreateDirectory(StageDirectory);
            Directory.CreateDirectory(MarkerDirectory);
            Directory.CreateDirectory(RelaunchDirectory);
            Directory.CreateDirectory(Path.Combine(Root, "logs"));

            InstallerPath = Path.Combine(StageDirectory, "installer.exe");
            ScriptPath = Path.Combine(StageDirectory, "relaunch.ps1");
            LogPath = Path.Combine(Root, "logs", "transcript.log");
            FailureRecordPath = Path.Combine(Root, "updates", "update-failure.json");
            Directory.CreateDirectory(Path.Combine(Root, "updates"));

            // Named for the role it reports, because the stand-in identifies itself from
            // its own file name when the script starts it with no arguments at all.
            TargetExecutablePath = Path.Combine(RelaunchDirectory, $"{RelaunchRole}.exe");
            CopyStub(TargetExecutablePath);
        }

        internal string Root { get; }

        internal string StageDirectory { get; }

        internal string MarkerDirectory { get; }

        internal string RelaunchDirectory { get; }

        internal string InstallerPath { get; }

        internal string ScriptPath { get; }

        internal string LogPath { get; }

        internal string FailureRecordPath { get; }

        internal string TargetExecutablePath { get; }

        internal int InstallerExitCode { get; private set; }

        /// <summary>The data directory the application was started on, when it was given one.</summary>
        internal string? DataRootOverride { get; set; }

        internal string? StandardErrorPathOverride { get; set; }

        /// <summary>What the relaunched stand-in was started with, one argument per line.</summary>
        internal string[] RelaunchArguments()
        {
            string path = $"{SequencePath}.{RelaunchRole}.args";
            return File.Exists(path)
                ? ReadSharedText(path).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                : [];
        }

        /// <summary>
        /// The process the script waits on. By default a stand-in that has already
        /// exited, so the wait returns at once and the probe that follows it finds
        /// nothing - which is what production sees when the application has quit.
        /// It used to be this test host, which never exits: every run took the timeout
        /// branch and then asserted that the installer ran anyway, freezing exactly
        /// the behaviour the probe now refuses.
        /// </summary>
        internal int? WaitedProcessIdOverride { get; set; }

        /// <summary>
        /// The start time (FILETIME, UTC) the spec carries for the waited process. Required
        /// whenever <see cref="WaitedProcessIdOverride"/> is set, since there is then no
        /// stand-in to read it from; otherwise it replaces the stand-in's own.
        /// </summary>
        internal long? WaitedProcessStartTimeOverride { get; set; }

        internal int? WaitTimeoutSecondsOverride { get; set; }

        /// <summary>
        /// Refuses to run anything whose spec points outside the sandbox. This is what
        /// makes "it cannot touch the real update path" a check rather than a claim.
        /// </summary>
        internal static void AssertFenced(UpdateRelaunchSpec spec, string root)
        {
            foreach ((string name, string? value) in new (string, string?)[]
            {
                (nameof(spec.InstallerPath), spec.InstallerPath),
                (nameof(spec.TargetExecutablePath), spec.TargetExecutablePath),
                (nameof(spec.ScriptPath), spec.ScriptPath),
                (nameof(spec.StagingDirectory), spec.StagingDirectory),
                (nameof(spec.LogPath), spec.LogPath),
                (nameof(spec.FailureRecordPath), spec.FailureRecordPath),
            })
            {
                if (value is null)
                {
                    continue;
                }

                Assert.True(
                    value.StartsWith(root, StringComparison.OrdinalIgnoreCase),
                    $"{name} escapes the sandbox: {value}");
            }
        }

        internal void PlaceInstaller(int exitCode)
        {
            CopyStub(InstallerPath);
            InstallerExitCode = exitCode;
        }

        /// <summary>
        /// A well-formed hash the installer does not have, so the run reaches the
        /// SHA-256 gate rather than being turned back earlier.
        /// </summary>
        internal string? ExpectedSha256Override { get; set; }

        internal void PlaceNonExecutableInstaller()
        {
            File.WriteAllText(InstallerPath, "this is not a portable executable");
            InstallerExitCode = 0;
        }

        /// <summary>
        /// One file for both roles. The stand-in appends, so a single file carries the
        /// whole sequence in the order it happened, which is more than two files could
        /// say and needs no argument quoting to arrange.
        /// </summary>
        internal string SequencePath => Path.Combine(MarkerDirectory, "sequence.txt");

        internal bool SequenceContainsRole(string role) =>
            File.Exists(SequencePath)
            && ReadSharedText(SequencePath).Contains($"{role}|", StringComparison.Ordinal);

        /// <summary>
        /// Reads a file one of the stand-ins may still hold open.
        /// </summary>
        /// <remarks>
        /// <see cref="File.ReadAllText(string)"/> asks for <see cref="FileShare.Read"/>, so it
        /// throws the moment a writer still owns the handle - and a PowerShell child releases its
        /// handle some time after it exits, not at the instant it does. <see cref="WaitForRoleAsync"/>
        /// learned that and swallows the exception, but the lesson never travelled to the three
        /// other reads of the same file: on 2026-08-26 a run that had already recorded the right
        /// sequence failed on the reading of it. Sharing the handle removes the race instead of
        /// retrying around it.
        /// </remarks>
        internal static string ReadSharedText(string path)
        {
            using FileStream stream = new(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader reader = new(stream);
            return reader.ReadToEnd();
        }

        /// <summary>
        /// The transcript the emitted script wrote, read through the shared handle.
        /// </summary>
        /// <remarks>
        /// Through <see cref="ReadSharedText"/> for the reason recorded there: a Windows
        /// handle outlives the process that closed it for a moment, and a plain read taken
        /// right after the host exits meets the writer. Returns empty when the script never
        /// got as far as starting a transcript, which is a state, not an error.
        /// </remarks>
        internal string ReadTranscript() => File.Exists(LogPath) ? ReadSharedText(LogPath) : string.Empty;

        internal UpdateRelaunchSpec CreateSpec(bool requiresElevation = false, bool withLog = true)
        {
            int waitedProcessId;
            long waitedStartTime;
            if (WaitedProcessIdOverride is { } overriddenId)
            {
                waitedProcessId = overriddenId;
                waitedStartTime = WaitedProcessStartTimeOverride
                    ?? throw new InvalidOperationException(
                        "a waited id override needs a start time override: it has no stand-in to read one from");
            }
            else
            {
                waitedProcessId = ExitedStandInProcessId(out long standInStartTime);
                waitedStartTime = WaitedProcessStartTimeOverride ?? standInStartTime;
            }

            return new UpdateRelaunchSpec(
                InstallerPath: InstallerPath,
                ExpectedInstallerSha256:
                    ExpectedSha256Override ?? Sha256OfFileOrPlaceholder(InstallerPath),
                TargetExecutablePath: TargetExecutablePath,
                ProcessId: waitedProcessId,
                ProcessStartTimeUtc: waitedStartTime,
                ScriptPath: ScriptPath,
                StagingDirectory: StageDirectory,
                RequiresElevation: requiresElevation,

                // No quotes and no paths in the argument list, deliberately. Windows
                // PowerShell 5.1 and pwsh 7 do not agree on how a quoted path inside a
                // single -ArgumentList string is split, and the disagreement showed up
                // only on a CI runner: 5.1 failed while 7 passed. The stand-in takes its
                // marker path from the environment instead, which both hosts pass to a
                // child identically - and which the relaunch already had to use, because
                // the script starts the target with no arguments at all.
                InstallerArguments: $"--role {InstallerRole} --exit-code {InstallerExitCode}",
                WaitTimeoutSeconds: WaitTimeoutSecondsOverride ?? TestWaitTimeoutSeconds,
                LogPath: withLog ? LogPath : null,
                FailureRecordPath: FailureRecordPath,
                StandardErrorPath: StandardErrorPathOverride,
                DataRoot: DataRootOverride);
        }

        /// <summary>
        /// Starts the stand-in with no marker and lets it exit, returning the id the
        /// script will wait on. No marker is set on this process, so it records nothing.
        /// </summary>
        private int ExitedStandInProcessId(out long startTimeUtc)
        {
            var psi = new ProcessStartInfo(TargetExecutablePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.Environment.Remove(MarkerEnvironmentVariable);

            Process process = Process.Start(psi)
                ?? throw new InvalidOperationException("failed to start the waited stand-in");
            process.WaitForExit();

            // Held, not disposed: see _exitedStandIns.
            _exitedStandIns.Add(process);

            // Readable only because the handle above is held: the start time is what the
            // script identifies the waited process by, as the application's own is in production.
            startTimeUtc = process.StartTime.ToFileTimeUtc();
            return process.Id;
        }

        /// <summary>
        /// Writes the emitted script, pins its digest the way <c>UpdateInstaller</c>
        /// does, optionally tampers with the file afterwards, and runs the host with the
        /// production arguments.
        /// </summary>
        /// <param name="scriptTextOverride">
        /// Replaces the emitted script entirely, for a case about the bootstrap alone.
        /// The digest is computed over this text, so the bootstrap accepts it.
        /// </param>
        /// <param name="tamperAfterHashing">
        /// Applied to the script file after the digest was pinned, so the bootstrap
        /// refuses it.
        /// </param>
        internal async Task<ScriptRun> RunViaBootstrapAsync(
            string powerShellHost,
            string? scriptTextOverride = null,
            Action<string>? tamperAfterHashing = null)
        {
            UpdateRelaunchSpec spec = CreateSpec();
            AssertFenced(spec, Root);
            string scriptText = scriptTextOverride ?? UpdateRelaunchScript.Build(spec);

            // UTF-8 without a byte-order mark, as SecureFileWriter writes it: the digest
            // is over the file bytes, and a mark would be bytes the text does not have.
            byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(scriptText);
            await File.WriteAllBytesAsync(ScriptPath, bytes);
            string digest = Convert.ToHexString(SHA256.HashData(bytes));
            tamperAfterHashing?.Invoke(ScriptPath);

            string arguments = UpdateRelaunchScript.BuildPowerShellArguments(
                ScriptPath,
                digest,
                TargetExecutablePath,
                FailureRecordPath,
                DataRootOverride);

            _lastRun = await RunBootstrapHostAsync(
                powerShellHost,
                arguments,
                SequencePath,
                InstallerExitCode,
                InheritedModulePathOverride);
            return _lastRun;
        }

        /// <summary>
        /// The PSModulePath the application is taken to have inherited. Null is this process's
        /// own, as in production.
        /// </summary>
        internal string? InheritedModulePathOverride { get; set; }

        /// <summary>
        /// Runs the emitted script on a host where Get-AuthenticodeSignature cannot produce a
        /// verdict, whichever host that is.
        /// </summary>
        /// <remarks>
        /// The only way to reach the script's unavailable-verdict branch on purpose. The CI
        /// runner used to reach it by accident, under Windows PowerShell 5.1 only, because the
        /// host inherited PowerShell 7's module path; once the harness launches the host the way
        /// production does, nothing reaches it any more. A function shadows the cmdlet - command
        /// lookup prefers it - and fails the way an unloadable module does, from inside the
        /// script's own try.
        /// </remarks>
        internal bool WithholdAuthenticodeVerdict { get; set; }

        /// <summary>The message the withholding stand-in fails with.</summary>
        internal const string WithheldVerdictMessage = "Get-AuthenticodeSignature withheld by the test harness.";

        internal async Task<UpdateFailureRecord?> ReadFailureRecordAsync()
        {
            if (!File.Exists(FailureRecordPath))
            {
                return null;
            }

            string recorded = ReadSharedText(FailureRecordPath);
            return JsonSerializer.Deserialize<UpdateFailureRecord>(
                recorded,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }

        internal int CountRole(string role)
        {
            if (!File.Exists(SequencePath))
            {
                return 0;
            }

            string marker = $"{role}|";
            string text = ReadSharedText(SequencePath);
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += marker.Length;
            }

            return count;
        }

        internal async Task<ScriptRun> RunAsync(string powerShellHost)
        {
            UpdateRelaunchSpec spec = CreateSpec();
            AssertFenced(spec, Root);
            await File.WriteAllTextAsync(ScriptPath, UpdateRelaunchScript.Build(spec));

            string entryPoint = ScriptPath;
            if (WithholdAuthenticodeVerdict)
            {
                entryPoint = Path.Combine(Root, "withhold-verdict.ps1");
                await File.WriteAllTextAsync(entryPoint, WithholdingEntryPoint(ScriptPath));
            }

            // Both roles learn where to record through the environment: the script starts
            // the relaunch target with no arguments at all, and the installer takes the
            // same channel so no path has to survive -ArgumentList quoting.
            _lastRun = await RunHostAsync(
                powerShellHost,
                entryPoint,
                SequencePath,
                InstallerExitCode,
                InheritedModulePathOverride);
            return _lastRun;
        }

        private static string WithholdingEntryPoint(string scriptPath)
        {
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.AppendLine("function Get-AuthenticodeSignature {");
            sb.AppendLine($"    throw '{UpdateRelaunchScript.EscapeSingleQuoted(WithheldVerdictMessage)}'");
            sb.AppendLine("}");
            sb.AppendLine($"& '{UpdateRelaunchScript.EscapeSingleQuoted(scriptPath)}'");
            return sb.ToString();
        }

        internal async Task WaitForRoleAsync(string role)
        {
            string marker = $"{role}|";
            DateTime deadline = DateTime.UtcNow + MarkerDeadline;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    // Through the shared handle, and this is the hot one: it runs every
                    // 25 ms for the whole wait, which makes it the most frequent reader in
                    // the harness by a wide margin. File.ReadAllText asks for
                    // FileShare.Read, which DENIES writers - so every one of those polls
                    // was a window in which the stand-in's own append failed. The 2026-08-26
                    // lesson reached the three cold reads of this file and never reached
                    // this one; BL-0067 is what that cost.
                    if (File.Exists(SequencePath)
                        && ReadSharedText(SequencePath).Contains(marker, StringComparison.Ordinal))
                    {
                        return;
                    }
                }
                catch (IOException)
                {
                    // Still being written; fall through and retry.
                }

                await Task.Delay(25);
            }

            // The bound has expired and this test will fail whatever happens next. The
            // grace below exists to make the NEXT occurrence decidable, which is a
            // different job from making this one pass. Twice on CI - 2026-09-06 07:37
            // under Windows PowerShell 5.1, 2026-09-07 08:31 under PowerShell 7 - this
            // wait expired while the host exited 0 with an empty stderr and the installer
            // role already recorded. Neither record could say whether the relaunch child
            // had been started late or never started at all, and those two have different
            // causes and different remedies. Nothing else in the payload separates them.
            string afterTheBound = await ObserveAfterTheBoundAsync(marker);

            throw new TimeoutException(
                $"'{role}' never recorded within {MarkerDeadline.TotalSeconds} s.{Environment.NewLine}"
                    + $"{afterTheBound}{Environment.NewLine}{Diagnose()}");
        }

        /// <summary>
        /// Watches one marker past its expired deadline, only to report what happened.
        /// </summary>
        /// <remarks>
        /// A marker that lands during the grace is a child that ran late on a loaded
        /// runner. Silence through the grace is a child that never wrote at all. This
        /// never rescues the test: the deadline is the contract, and it has already been
        /// missed by the time this runs.
        /// </remarks>
        private async Task<string> ObserveAfterTheBoundAsync(string marker)
        {
            DateTime start = DateTime.UtcNow;
            DateTime graceDeadline = start + MarkerGrace;

            while (DateTime.UtcNow < graceDeadline)
            {
                try
                {
                    if (File.Exists(SequencePath)
                        && ReadSharedText(SequencePath).Contains(marker, StringComparison.Ordinal))
                    {
                        double lateBy = (DateTime.UtcNow - start).TotalMilliseconds;
                        return "after the bound: the marker LANDED "
                            + lateBy.ToString("F0", CultureInfo.InvariantCulture)
                            + " ms past the deadline, so the child ran and was late, not absent.";
                    }
                }
                catch (IOException)
                {
                    // Still being written; fall through and retry.
                }

                await Task.Delay(100);
            }

            return "after the bound: still absent "
                + MarkerGrace.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)
                + " s later, so this is not a slow child.";
        }

        /// <summary>
        /// Everything known about the run, gathered for a failure message.
        /// </summary>
        /// <remarks>
        /// The first CI failure of this harness reported only that a marker had not
        /// appeared, which said nothing about why and could not be reproduced locally.
        /// A timeout here is worth nothing without the script's own account of itself.
        /// </remarks>
        private string Diagnose()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"host exit code: {_lastRun?.ExitCode.ToString(CultureInfo.InvariantCulture) ?? "not run"}");
            sb.AppendLine($"host stdout: {_lastRun?.StandardOutput}");
            sb.AppendLine($"host stderr: {_lastRun?.StandardError}");
            sb.AppendLine($"installer still present: {File.Exists(InstallerPath)}");
            sb.AppendLine($"script still present: {File.Exists(ScriptPath)}");
            sb.AppendLine(
                $"sequence file: {(File.Exists(SequencePath) ? ReadSharedText(SequencePath) : "absent")}");
            sb.AppendLine(
                $"marker directory: {string.Join(", ", Directory.GetFiles(MarkerDirectory))}");

            string transcript = File.Exists(LogPath) ? ReadSharedText(LogPath) : "absent";
            sb.AppendLine($"relaunch child: {DescribeRelaunchChild(transcript)}");
            sb.AppendLine($"transcript: {transcript}");
            return sb.ToString();
        }

        /// <summary>
        /// What became of the process the relaunch started, read back from the transcript.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The instrumentation shipped with the relaunch answers the first question - the
        /// launch was reached, and the operating system created a process. On 2026-09-07 a
        /// CI failure carried "relaunch started process id 4416" and no marker, which moves
        /// the question one step downstream: a process existed and never wrote.
        /// </para>
        /// <para>
        /// So this reads the id back and says what became of it. "exited with code N" and
        /// "still running" have different causes: the first is a child that ran and failed,
        /// the second is a child that never got as far as its first write. Neither can be
        /// inferred from the marker's absence, which is why the last two occurrences were
        /// indecidable.
        /// </para>
        /// </remarks>
        private static string DescribeRelaunchChild(string transcript)
        {
            Match match = Regex.Match(
                transcript,
                @"relaunch started process id (?<id>\d+)",
                RegexOptions.None,
                TimeSpan.FromSeconds(5));

            if (!match.Success)
            {
                return "the transcript names no launched process";
            }

            string id = match.Groups["id"].Value;
            if (id == "0")
            {
                return "the launch returned no process at all (id 0)";
            }

            try
            {
                using Process child = Process.GetProcessById(int.Parse(id, CultureInfo.InvariantCulture));
                return child.HasExited
                    ? $"id {id} exited with code {child.ExitCode.ToString(CultureInfo.InvariantCulture)}"
                    : $"id {id} is still running";
            }
            catch (ArgumentException)
            {
                // The id is not a live process any more, and Windows keeps no record once
                // the last handle to it is gone. That is itself the answer: it ran and left.
                return $"id {id} is gone, so it exited before this was read";
            }
            catch (InvalidOperationException ex)
            {
                return $"id {id} could not be read: {ex.Message}";
            }
        }

        public void Dispose()
        {
            ReleaseExitedStandIns();
            WaitForStandInsToExit();

            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
                // A stand-in that outlived the bound above still holds its image; the root is
                // disposable.
            }
            catch (UnauthorizedAccessException)
            {
                // Same.
            }
        }

        /// <summary>
        /// Releases the handles held on the exited stand-ins, which frees their ids.
        /// </summary>
        /// <remarks>
        /// Never throws, for the reason recorded on <see cref="WaitForStandInsToExit"/>: each
        /// disposal has its own guard so one failure cannot skip the others or the cleanup that
        /// follows.
        /// </remarks>
        private void ReleaseExitedStandIns()
        {
            foreach (Process process in _exitedStandIns)
            {
                try
                {
                    process.Dispose();
                }
                catch (Exception)
                {
                    // Nothing useful can be done with a handle that refuses to close.
                }
            }

            _exitedStandIns.Clear();
        }

        /// <summary>
        /// Deletes the stand-in executables first, retrying while a process still runs from one.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A recursive delete removes a running stand-in's companions and fails only on the
        /// executable itself, because Windows refuses to delete a mapped image. A stand-in still
        /// starting at that moment loses its own assembly and dies before its first line, with
        /// nobody watching. So the image goes first: its deletion succeeds exactly when no
        /// process is running from it, which needs no process id, and nothing else is touched
        /// until then.
        /// </para>
        /// <para>
        /// Never throws. This runs in the disposal of a test that may already have failed, and a
        /// second exception would replace the first one's diagnostics. Whether the relaunch
        /// started is the marker's question, asked by <see cref="WaitForRoleAsync"/>.
        /// </para>
        /// </remarks>
        private void WaitForStandInsToExit()
        {
            DateTime deadline = DateTime.UtcNow + StandInExitDeadline;
            foreach (string image in new[] { TargetExecutablePath, InstallerPath })
            {
                while (File.Exists(image))
                {
                    try
                    {
                        File.Delete(image);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        if (DateTime.UtcNow >= deadline)
                        {
                            return;
                        }

                        Thread.Sleep(StandInExitPollInterval);
                    }
                }
            }
        }

        /// <summary>
        /// Copies the stand-in and the companions an apphost needs beside it. Without
        /// the managed assembly and its runtime config the copy starts and immediately
        /// fails with nothing to run - which would look exactly like the script failing.
        /// </summary>
        private static void CopyStub(string destination)
        {
            string sourceDirectory = Path.GetDirectoryName(StubPath())!;
            string targetDirectory = Path.GetDirectoryName(destination)!;
            string stubBaseName = Path.GetFileNameWithoutExtension(StubPath());

            File.Copy(StubPath(), destination, overwrite: true);
            foreach (string companion in Directory.GetFiles(sourceDirectory, $"{stubBaseName}.*"))
            {
                if (companion.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Copy(
                    companion,
                    Path.Combine(targetDirectory, Path.GetFileName(companion)),
                    overwrite: true);
            }
        }

        private static string Sha256OfFileOrPlaceholder(string path)
        {
            if (!File.Exists(path))
            {
                return new string('0', 64);
            }

            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
    }
}
