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

using System.Text;
using Heimdall.Core.Updates;

namespace Heimdall.Core.Tests;

public sealed class UpdateRelaunchScriptTests
{
    private static readonly string InstallerSha256 = new('a', 64);
    private static readonly string ScriptSha256 = new('b', 64);

    private const string FailureRecordPath = @"C:\Temp\updates\update-failure.json";

    /// <summary>A plausible positive FILETIME, with no separators in its invariant form.</summary>
    private const long SampleStartTimeUtc = 133_800_000_000_000_000L;

    private static UpdateRelaunchSpec SampleSpec(
        long processStartTimeUtc = SampleStartTimeUtc,
        bool requiresElevation = false,
        string? logPath = null,
        string installerPath = @"C:\Temp\HeimdallSetup.exe",
        string targetExecutablePath = @"C:\Program Files\Heimdall\Heimdall.exe",
        string scriptPath = @"C:\Temp\heimdall_relaunch.ps1",
        string? failureRecordPath = null,
        string? standardErrorPath = null) =>
        new(
            InstallerPath: installerPath,
            ExpectedInstallerSha256: InstallerSha256,
            TargetExecutablePath: targetExecutablePath,
            ProcessId: 4242,
            ProcessStartTimeUtc: processStartTimeUtc,
            ScriptPath: scriptPath,
            StagingDirectory: @"C:\Temp\update-stage",
            RequiresElevation: requiresElevation,
            LogPath: logPath,
            FailureRecordPath: failureRecordPath,
            StandardErrorPath: standardErrorPath);

    [Fact]
    public void EscapeSingleQuoted_DoublesSingleQuotes()
    {
        Assert.Equal("it''s", UpdateRelaunchScript.EscapeSingleQuoted("it's"));
        Assert.Equal("''a''b''", UpdateRelaunchScript.EscapeSingleQuoted("'a'b'"));
    }

    /// <summary>
    /// PowerShell ends a single-quoted string on four typographic quotes too, so a profile
    /// path typed with one ended the literal and broke the relauncher.
    /// </summary>
    [Theory]
    [InlineData(0x2018)]
    [InlineData(0x2019)]
    [InlineData(0x201A)]
    [InlineData(0x201B)]
    public void EscapeSingleQuoted_DoublesTypographicQuotes(int codePoint)
    {
        string quote = ((char)codePoint).ToString();

        string escaped = UpdateRelaunchScript.EscapeSingleQuoted($@"C:\Users\O{quote}Brien");

        Assert.Equal($@"C:\Users\O{quote}{quote}Brien", escaped);
    }

    [Fact]
    public void EscapeSingleQuoted_LeavesNormalPathUnchanged()
    {
        const string path = @"C:\Program Files\Heimdall\Heimdall.exe";
        Assert.Equal(path, UpdateRelaunchScript.EscapeSingleQuoted(path));
    }

    [Fact]
    public void EscapeSingleQuoted_HandlesEmptyString()
    {
        Assert.Equal(string.Empty, UpdateRelaunchScript.EscapeSingleQuoted(string.Empty));
    }

    private const string RelaunchTarget = @"C:\Program Files\Heimdall\Heimdall.exe";

    private static string DecodeBootstrap(string args)
    {
        string encoded = args[(args.IndexOf("-EncodedCommand ", StringComparison.Ordinal)
            + "-EncodedCommand ".Length)..];
        return Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
    }

    [Fact]
    public void BuildPowerShellArguments_ContainsHostFlagsAndVerifiedBootstrap()
    {
        const string scriptPath = @"C:\Temp\heimdall_relaunch.ps1";
        string args = UpdateRelaunchScript.BuildPowerShellArguments(
            scriptPath,
            ScriptSha256,
            RelaunchTarget);

        Assert.Contains("-NoProfile", args);
        Assert.Contains("-NonInteractive", args);
        Assert.Contains("-ExecutionPolicy Bypass", args);
        Assert.Contains("-WindowStyle Hidden", args);
        Assert.Contains("-EncodedCommand ", args);

        string bootstrap = DecodeBootstrap(args);
        Assert.Contains(
            "Join-Path $PSHOME 'Modules\\Microsoft.PowerShell.Security\\Microsoft.PowerShell.Security.psd1'",
            bootstrap);
        Assert.Contains("Import-Module -Name $securityModulePath", bootstrap);
        Assert.Contains($"$scriptPath = '{scriptPath}'", bootstrap);
        Assert.Contains($"$expectedScriptSha256 = '{ScriptSha256}'", bootstrap);
        Assert.Contains("[System.IO.FileShare]::Read", bootstrap);
        Assert.Contains("$scriptStream.CopyTo($memory)", bootstrap);
        Assert.Contains("$sha256.ComputeHash($scriptBytes)", bootstrap);
        Assert.Contains("Invoke-Expression $scriptText", bootstrap);

        // The host argument, with its delimiters: the bootstrap's own relaunch uses
        // -FilePath, which is a different token.
        Assert.DoesNotContain(" -File ", bootstrap);
        Assert.DoesNotContain(" -File ", args);
    }

    /// <summary>
    /// The bootstrap's own failure path. Everything before Invoke-Expression can fail,
    /// and every one of those failures used to end the host with the application
    /// already gone: no relaunch, no record, nothing in any log.
    /// </summary>
    /// <remarks>
    /// Text can prove what was emitted, never that it is reached; the execution
    /// harness runs the real -EncodedCommand arguments against a tampered script and a
    /// script that does not parse. This pins the shape so a refactor cannot quietly
    /// move the relaunch back inside the try.
    /// </remarks>
    [Fact]
    public void BuildPowerShellArguments_BootstrapRelaunchesAndRecordsWhenTheScriptNeverStarts()
    {
        string bootstrap = DecodeBootstrap(UpdateRelaunchScript.BuildPowerShellArguments(
            @"C:\Temp\heimdall_relaunch.ps1",
            ScriptSha256,
            RelaunchTarget,
            FailureRecordPath));

        string owned = $"${UpdateRelaunchScript.RelaunchOwnedVariable}";
        int flagIndex = bootstrap.IndexOf($"{owned} = $false", StringComparison.Ordinal);
        int tryIndex = bootstrap.IndexOf("try {", StringComparison.Ordinal);
        int invokeIndex = bootstrap.IndexOf("Invoke-Expression $scriptText", StringComparison.Ordinal);
        int catchIndex = bootstrap.IndexOf(Environment.NewLine + "} catch {", StringComparison.Ordinal);
        int recordIndex = bootstrap.IndexOf("[System.IO.File]::WriteAllText", StringComparison.Ordinal);
        int errorIndex = bootstrap.IndexOf("Write-Error $_", StringComparison.Ordinal);
        int finallyIndex = bootstrap.IndexOf(Environment.NewLine + "} finally {", StringComparison.Ordinal);
        int relaunchIndex = bootstrap.IndexOf("Start-Process -FilePath $relaunchTarget", StringComparison.Ordinal);

        Assert.True(flagIndex >= 0 && flagIndex < tryIndex, "the ownership flag is initialised before the try");
        Assert.True(tryIndex < invokeIndex && invokeIndex < catchIndex, "Invoke-Expression sits inside the try");

        // The record names the preparation stage and is written before the terminating
        // Write-Error, guarded by the flag so a script that started keeps its own account.
        Assert.True(catchIndex < recordIndex && recordIndex < errorIndex, "the record is written in the catch, before Write-Error");
        Assert.Contains($"if (-not {owned}) {{", bootstrap[catchIndex..recordIndex]);
        Assert.Contains($"'{UpdateOutcomeStage.Preparation}'", bootstrap[catchIndex..errorIndex]);
        Assert.Contains($"'{FailureRecordPath}'", bootstrap);

        // And the relaunch is in the finally, guarded by the same flag.
        Assert.True(finallyIndex > errorIndex && relaunchIndex > finallyIndex, "the relaunch sits in the finally");
        Assert.Contains($"if (-not {owned}) {{", bootstrap[finallyIndex..relaunchIndex]);
        Assert.Contains($"$relaunchTarget = '{RelaunchTarget}'", bootstrap);
    }

    /// <remarks>
    /// The import is the exact module whose failure to load under Windows PowerShell
    /// 5.1 is documented (BL-0091). PR #247 made the Authenticode call itself
    /// non-fatal inside the script; the bootstrap had kept a fatal import of the same
    /// module one level up, outside any try, where no finally could bring the
    /// application back.
    /// </remarks>
    [Fact]
    public void BuildPowerShellArguments_SecurityModuleImportIsAdvisory()
    {
        string bootstrap = DecodeBootstrap(UpdateRelaunchScript.BuildPowerShellArguments(
            @"C:\Temp\heimdall_relaunch.ps1",
            ScriptSha256,
            RelaunchTarget));

        int importIndex = bootstrap.IndexOf("Import-Module -Name $securityModulePath", StringComparison.Ordinal);
        int tryIndex = bootstrap.LastIndexOf("try {", importIndex, StringComparison.Ordinal);
        int catchIndex = bootstrap.IndexOf("} catch {", importIndex, StringComparison.Ordinal);
        int firstStatementAfterCatch = bootstrap.IndexOf("$scriptPath = ", StringComparison.Ordinal);

        Assert.True(tryIndex >= 0 && tryIndex < importIndex, "the import is not inside a try");
        Assert.True(
            catchIndex > importIndex && catchIndex < firstStatementAfterCatch,
            "the import's try is not closed by a catch before the next statement");
        Assert.Contains("Write-Warning", bootstrap[catchIndex..firstStatementAfterCatch]);
    }

    /// <summary>The script's first statement claims the relaunch from the bootstrap.</summary>
    [Fact]
    public void Build_FirstStatementClaimsTheRelaunch()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec());

        Assert.StartsWith(
            $"${UpdateRelaunchScript.RelaunchOwnedVariable} = $true",
            script,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A Wait-Process timeout is reported as an error that the script suppresses, so it
    /// used to be indistinguishable from the process having exited: the installer was
    /// started over a live application, which Inno Setup then force-closed mid-session.
    /// </summary>
    [Fact]
    public void Build_ApplicationStillRunning_IsRefusedBeforeTheInstaller()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec());

        int waitIndex = script.IndexOf("Get-Process -Id 4242 -ErrorAction Stop", StringComparison.Ordinal);
        int probeIndex = script.IndexOf(".WaitForExit(", StringComparison.Ordinal);
        int stageIndex = script.IndexOf(
            $"$updateStage = '{UpdateOutcomeStage.ApplicationStillRunning}'", StringComparison.Ordinal);
        int signatureIndex = script.IndexOf("Get-AuthenticodeSignature", StringComparison.Ordinal);

        Assert.True(waitIndex >= 0 && probeIndex > waitIndex, "the probe follows the wait");
        Assert.True(stageIndex > probeIndex && stageIndex < signatureIndex, "the refusal precedes every verification");
        Assert.True(
            script.IndexOf("throw", stageIndex, StringComparison.Ordinal) < signatureIndex,
            "the refusal throws");

        // The application never exited, so it must not be started a second time.
        int finallyIndex = script.IndexOf(Environment.NewLine + "} finally {", StringComparison.Ordinal);
        int relaunchIndex = script.IndexOf($"Start-Process -FilePath '{RelaunchTarget}'", StringComparison.Ordinal);
        Assert.True(relaunchIndex > finallyIndex, "the relaunch sits in the finally");
        Assert.Contains(
            $"if ($updateStage -ne '{UpdateOutcomeStage.ApplicationStillRunning}') {{",
            script[finallyIndex..relaunchIndex]);
    }

    /// <summary>The start time is a bare invariant integer, with no quoting and no separators.</summary>
    [Fact]
    public void Build_EmitsTheStartTimeAsAnInvariantInteger()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec());

        Assert.Contains(
            $"$app.StartTime.ToFileTimeUtc() - {SampleStartTimeUtc}) -gt "
            + UpdateRelaunchScript.StartTimeToleranceFileTimeTicks,
            script,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Handle first: without it StartTime and the wait each reopen the process by id,
    /// which reopens the race between them.
    /// </summary>
    [Fact]
    public void Build_ReadsTheHandleBeforeTheStartTimeAndTheWait()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec());

        int handleIndex = script.IndexOf("$null = $app.Handle", StringComparison.Ordinal);
        int startTimeIndex = script.IndexOf("$app.StartTime", StringComparison.Ordinal);
        int waitIndex = script.IndexOf("$app.WaitForExit(", StringComparison.Ordinal);

        Assert.True(handleIndex >= 0, "the handle is never read");
        Assert.True(handleIndex < startTimeIndex, "the handle must be opened before StartTime is read");
        Assert.True(startTimeIndex < waitIndex, "the identity check must precede the wait");
    }

    [Fact]
    public void Build_HasNoIdOnlyWaitOrSecondProbe()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec());

        Assert.DoesNotContain("Wait-Process", script, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(script, "Get-Process -Id"));
    }

    /// <summary>A process that cannot be opened or read is not the application.</summary>
    [Fact]
    public void Build_AFailureToOpenOrReadTheProcess_MeansItIsNotTheApplication()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec());

        int tryIndex = script.IndexOf("Get-Process -Id", StringComparison.Ordinal);
        int catchIndex = script.IndexOf("    } catch {", tryIndex, StringComparison.Ordinal);
        int waitIndex = script.IndexOf("$app.WaitForExit(", StringComparison.Ordinal);

        Assert.True(catchIndex > tryIndex && catchIndex < waitIndex, "the catch sits between the reads and the wait");
        Assert.Contains("$app = $null", script[catchIndex..waitIndex], StringComparison.Ordinal);
        Assert.Contains(
            "belongs to another process, treated as exited",
            script[tryIndex..catchIndex],
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void Build_RejectsAStartTimeThatIsNotPositive(long startTime)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => UpdateRelaunchScript.Build(SampleSpec(processStartTimeUtc: startTime)));
    }

    [Fact]
    public void Build_RejectsAWaitTimeoutWhoseMillisecondsWouldNotFitAnInt()
    {
        UpdateRelaunchSpec spec = SampleSpec() with
        {
            WaitTimeoutSeconds = UpdateRelaunchScript.MaxWaitTimeoutSeconds + 1,
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => UpdateRelaunchScript.Build(spec));
        Assert.Contains(
            $".WaitForExit({UpdateRelaunchScript.MaxWaitTimeoutSeconds * UpdateRelaunchScript.MillisecondsPerSecond})",
            UpdateRelaunchScript.Build(spec with { WaitTimeoutSeconds = UpdateRelaunchScript.MaxWaitTimeoutSeconds }),
            StringComparison.Ordinal);
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    /// <summary>
    /// A declined consent prompt never starts the installer, so no Inno exit code can
    /// describe it. It arrives as ERROR_CANCELLED in the launch exception's chain.
    /// </summary>
    [Fact]
    public void Build_DeclinedElevation_IsRecordedAsItsOwnStage()
    {
        string script = UpdateRelaunchScript.Build(
            SampleSpec(requiresElevation: true, failureRecordPath: FailureRecordPath));

        int catchIndex = OuterCatchIndex(script);
        int inspectIndex = script.IndexOf(
            $"$inspected.NativeErrorCode -eq {UpdateRelaunchScript.Win32ErrorCancelled}", StringComparison.Ordinal);
        int stageIndex = script.IndexOf(
            $"$updateStage = '{UpdateOutcomeStage.ElevationDeclined}'", StringComparison.Ordinal);
        int recordIndex = script.IndexOf("[System.IO.File]::WriteAllText", StringComparison.Ordinal);

        Assert.True(inspectIndex > catchIndex, "the exception chain is inspected in the catch");
        Assert.True(stageIndex > inspectIndex && stageIndex < recordIndex, "the stage is set before the record is written");
        Assert.Contains("$inspected = $inspected.InnerException", script);
        Assert.Contains(
            $"if ($updateStage -eq '{UpdateOutcomeStage.InstallerLaunch}') {{",
            script[catchIndex..inspectIndex]);
    }

    /// <summary>Losing the transcript must not lose the update.</summary>
    [Fact]
    public void Build_TranscriptFailure_DoesNotAbortTheUpdate()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec(logPath: @"C:\Temp\heimdall_update.log"));

        int transcriptIndex = script.IndexOf("Start-Transcript", StringComparison.Ordinal);
        int tryIndex = script.LastIndexOf("try {", transcriptIndex, StringComparison.Ordinal);
        int catchIndex = script.IndexOf("} catch {", transcriptIndex, StringComparison.Ordinal);
        int waitIndex = script.IndexOf("Get-Process -Id", StringComparison.Ordinal);

        Assert.True(tryIndex >= 0 && tryIndex < transcriptIndex, "Start-Transcript is not inside a try");
        Assert.True(
            catchIndex > transcriptIndex && catchIndex < waitIndex,
            "the transcript's try is not closed by a catch before the wait");
        Assert.Contains("Write-Warning", script[catchIndex..waitIndex]);
    }

    [Theory]
    [InlineData("C:\\Temp\\bad\nname\\setup.exe")]
    [InlineData("C:\\Temp\\bad\rname\\setup.exe")]
    [InlineData("C:\\Temp\\bad\0name\\setup.exe")]
    public void Build_PathWithControlCharacter_Throws(string installerPath)
    {
        Assert.Throws<ArgumentException>(
            () => UpdateRelaunchScript.Build(SampleSpec(installerPath: installerPath)));
    }

    /// <summary>
    /// Everything PowerShell would expand in a double-quoted or bare context stays
    /// inert inside the single-quoted literal the value is emitted into.
    /// </summary>
    [Fact]
    public void Build_HostileCharactersStayInsideTheSingleQuotedLiteral()
    {
        const string hostile = @"C:\Temp\$(Get-Date)`n""quoted""\o'brien\setup.exe";
        string script = UpdateRelaunchScript.Build(SampleSpec(installerPath: hostile));

        Assert.Contains(
            @"$installerPath = 'C:\Temp\$(Get-Date)`n""quoted""\o''brien\setup.exe'",
            script);
    }

    [Fact]
    public void Build_EmbedsProcessIdTimeoutPathsAndArguments()
    {
        var spec = SampleSpec();
        var script = UpdateRelaunchScript.Build(spec);

        Assert.Contains("-Id 4242", script);
        Assert.Contains(
            $".WaitForExit({UpdateRelaunchScript.DefaultWaitTimeoutSeconds * UpdateRelaunchScript.MillisecondsPerSecond})",
            script);
        Assert.Contains($"'{spec.InstallerPath}'", script);
        Assert.Contains($"'{spec.TargetExecutablePath}'", script);
        Assert.Contains($"'{spec.ScriptPath}'", script);
        Assert.Contains($"'{spec.ExpectedInstallerSha256}'", script);
        Assert.Contains($"-ArgumentList '{UpdateRelaunchScript.DefaultInstallerArguments}'", script);
    }

    /// <remarks>
    /// Without /DIR the destination came from Inno's previous-install lookup in the
    /// hive matching the current elevation, decided separately by the writability
    /// probe; when the two disagreed the update went to the default directory and
    /// the old copy was relaunched.
    /// </remarks>
    [Theory]
    [InlineData(@"C:\Program Files\Heimdall", @"/SILENT /NORESTART /DIR=""C:\Program Files\Heimdall""")]
    [InlineData(@"C:\Program Files\Heimdall\", @"/SILENT /NORESTART /DIR=""C:\Program Files\Heimdall""")]
    public void InstallerArgumentsFor_AppendsTheQuotedInstallDirectory(string directory, string expected)
    {
        Assert.Equal(expected, UpdateRelaunchScript.InstallerArgumentsFor(directory));
    }

    [Fact]
    public void Build_EmitsSelfDeleteOfScriptPath()
    {
        var spec = SampleSpec();
        var script = UpdateRelaunchScript.Build(spec);

        Assert.Contains(
            $"Remove-Item -LiteralPath '{spec.ScriptPath}' -Force -ErrorAction SilentlyContinue",
            script);
        Assert.Contains(
            $"Remove-Item -LiteralPath '{spec.InstallerPath}' -Force -ErrorAction SilentlyContinue",
            script);
        // -Recurse on the staging directory: without it a non-empty directory asks for
        // confirmation, which under -NonInteractive is a host error that truncates the
        // rest of the finally and leaves the installer on disk. Measured.
        Assert.Contains(
            $"Remove-Item -LiteralPath '{spec.StagingDirectory}' -Recurse -Force -ErrorAction SilentlyContinue",
            script);
    }

    [Fact]
    public void Build_WithElevation_EmitsRunAsVerb()
    {
        var script = UpdateRelaunchScript.Build(SampleSpec(requiresElevation: true));
        Assert.Contains("-Verb RunAs", script);
    }

    [Fact]
    public void Build_WithoutElevation_OmitsRunAsVerb()
    {
        var script = UpdateRelaunchScript.Build(SampleSpec(requiresElevation: false));
        Assert.DoesNotContain("-Verb RunAs", script);
    }

    [Fact]
    public void Build_WithLogPath_EmitsTranscriptStartAndStop()
    {
        const string logPath = @"C:\Temp\heimdall_update.log";
        var script = UpdateRelaunchScript.Build(SampleSpec(logPath: logPath));

        Assert.Contains($"Start-Transcript -Path '{logPath}' -Append", script);
        Assert.Contains("Stop-Transcript", script);
    }

    /// <remarks>
    /// The relaunch used to write nothing at all on the success path, and no failure record
    /// is written when nothing throws: "the application did not come back" and "the relaunch
    /// was never attempted" left the same silence. Twice on CI, once on master, a test
    /// watched for the relaunch marker and could not tell the two apart.
    /// <para>
    /// Asserted by ORDER rather than by presence, because presence is satisfied by a line
    /// emitted after Stop-Transcript, where nothing would ever read it.
    /// </para>
    /// </remarks>
    [Fact]
    public void Build_RecordsItsRelaunchDecisionWhileTheTranscriptIsStillOpen()
    {
        const string logPath = @"C:\Temp\heimdall_update.log";
        string script = UpdateRelaunchScript.Build(SampleSpec(logPath: logPath));

        int finallyIndex = script.LastIndexOf("} finally {", StringComparison.Ordinal);
        int decisionIndex = script.IndexOf("relaunch starting after stage", StringComparison.Ordinal);
        int launchIndex = script.IndexOf(
            $"Start-Process -FilePath '{RelaunchTarget}'",
            StringComparison.Ordinal);
        int idIndex = script.IndexOf("relaunch started process id", StringComparison.Ordinal);
        int elseIndex = script.IndexOf(
            Environment.NewLine + "    } else {",
            idIndex,
            StringComparison.Ordinal);
        int skipIndex = script.IndexOf("relaunch skipped, stage", StringComparison.Ordinal);
        int stopIndex = script.IndexOf("Stop-Transcript", StringComparison.Ordinal);

        Assert.True(finallyIndex < decisionIndex, "the decision is recorded inside the finally");
        Assert.True(decisionIndex < launchIndex, "the decision is recorded before the launch");
        Assert.True(launchIndex < idIndex, "the process id is recorded after the launch");

        // The skip line is the ELSE of the decision, not a second unconditional line: a
        // transcript that says both "starting" and "skipped" describes nothing.
        Assert.True(idIndex < elseIndex && elseIndex < skipIndex, "the skip line is the else branch");
        Assert.True(skipIndex < stopIndex, "everything is written while the transcript is open");
    }

    /// <remarks>
    /// The id must be MEASURED from the process the launch returned, and reported even when
    /// there is none. Printing a constant, or hoisting the line inside the null guard so a
    /// failed launch says nothing, both leave the finding exactly where it was.
    /// </remarks>
    [Fact]
    public void Build_MeasuresTheRelaunchProcessIdAndReportsItEvenWhenThereIsNone()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec(logPath: @"C:\Temp\heimdall_update.log"));

        Assert.Contains("-PassThru", script[
            script.IndexOf($"Start-Process -FilePath '{RelaunchTarget}'", StringComparison.Ordinal)..script.IndexOf("relaunch started process id", StringComparison.Ordinal)]);
        Assert.Contains("$relaunchProcessId = [int]$relaunchProcess.Id", script);

        // Eight spaces: the branch's own depth. The guard's inner statements sit at twelve,
        // so hoisting the line into the guard fails here.
        Assert.Contains(
            Environment.NewLine + "        Write-Output ('heimdall-update: relaunch started process id ",
            script);
    }

    [Fact]
    public void Build_WithoutLogPath_EmitsNoTranscript()
    {
        var script = UpdateRelaunchScript.Build(SampleSpec(logPath: null));

        Assert.DoesNotContain("Start-Transcript", script);
        Assert.DoesNotContain("Stop-Transcript", script);
    }

    [Fact]
    public void Build_PlacesRelaunchInsideFinallyBlock()
    {
        var spec = SampleSpec();
        var script = UpdateRelaunchScript.Build(spec);

        var finallyIndex = script.IndexOf("finally", StringComparison.Ordinal);
        var relaunchIndex = script.IndexOf(
            $"Start-Process -FilePath '{spec.TargetExecutablePath}'", StringComparison.Ordinal);

        Assert.True(finallyIndex >= 0, "script must contain a finally block");
        Assert.True(relaunchIndex > finallyIndex, "relaunch must appear after the finally token");
    }

    /// <remarks>
    /// The test above does not pin what its name promises, which is why this one exists
    /// beside it rather than replacing it. Its <c>IndexOf("finally")</c> matches the
    /// FIRST occurrence of that substring, and the first one in the emitted text is the
    /// inner SHA-256 disposal - inside the try, before the catch. Moving the relaunch
    /// out of the outer finally and into the try, the exact regression the backlog warns
    /// against, still leaves it after that index and keeps the older test green.
    /// <para>
    /// Anchoring on the outer <c>} catch {</c> and the outer <c>} finally {</c> makes the
    /// ordering unambiguous. This is a fast tripwire, not the oracle: text can prove what
    /// was emitted but never that it is reached. The execution harness is the oracle.
    /// </para>
    /// </remarks>
    [Fact]
    public void Build_RelaunchFollowsTheOuterFinallyThatFollowsTheOuterCatch()
    {
        var spec = SampleSpec();
        var script = UpdateRelaunchScript.Build(spec);

        var outerCatchIndex = script.IndexOf("} catch {", StringComparison.Ordinal);
        Assert.True(outerCatchIndex >= 0, "script must contain the outer catch");

        var outerFinallyIndex = script.IndexOf(
            "} finally {", outerCatchIndex, StringComparison.Ordinal);
        Assert.True(outerFinallyIndex > outerCatchIndex, "the outer finally must follow the outer catch");

        var relaunchIndex = script.IndexOf(
            $"Start-Process -FilePath '{spec.TargetExecutablePath}'", StringComparison.Ordinal);
        Assert.True(
            relaunchIndex > outerFinallyIndex,
            "the relaunch must sit inside the outer finally, so it runs on every path");
    }

    /// <remarks>
    /// The installer's exit code was never read: Start-Process ran it with -Wait and no
    /// -PassThru, so an installer that ran and failed raised nothing and the catch was
    /// never entered. That, and not the catch, is where the silence came from.
    /// </remarks>
    [Fact]
    public void Build_CapturesTheInstallerAndChecksItsExitCode()
    {
        var script = UpdateRelaunchScript.Build(SampleSpec());

        Assert.Contains("-Wait -PassThru", script);

        // The guard wraps the property ACCESS, not merely the null object: reading
        // ExitCode can itself throw, and an unreadable code must degrade to today's
        // behaviour rather than be reported as a failure nobody measured.
        int readIndex = script.IndexOf("$installerProcess.ExitCode", StringComparison.Ordinal);
        Assert.True(readIndex > 0, "the exit code must be read");
        int tryIndex = script.LastIndexOf("try {", readIndex, StringComparison.Ordinal);
        Assert.True(tryIndex >= 0 && tryIndex < readIndex, "the exit-code read must be guarded");

        // BOTH conditions, deliberately: an unknown code is never a failure.
        Assert.Contains("$installerExitKnown -eq 1 -and $installerExitCode -ne 0", script);

        int launchIndex = script.IndexOf("-Wait -PassThru", StringComparison.Ordinal);
        int checkIndex = script.IndexOf("$installerExitKnown -eq 1", StringComparison.Ordinal);
        Assert.True(launchIndex < checkIndex, "the check must follow the launch");
        Assert.True(checkIndex < OuterCatchIndex(script), "the check must sit inside the try");
    }

    /// <summary>Index of the OUTER catch, which is the only one at column zero.</summary>
    /// <remarks>
    /// A bare <c>IndexOf("} catch {")</c> matches the INNER catch that guards the
    /// exit-code read, because the outer form is a substring of the indented one. That is
    /// the same mistake as <see cref="Build_PlacesRelaunchInsideFinallyBlock"/>'s search
    /// for the first "finally", which resolves to the inner SHA-256 disposal - and it was
    /// made again here, in a test written to avoid it. Anchor on the line start.
    /// </remarks>
    private static int OuterCatchIndex(string script)
    {
        int index = script.IndexOf(
            Environment.NewLine + "} catch {",
            StringComparison.Ordinal);
        Assert.True(index > 0, "the script must contain an outer catch at column zero");
        return index;
    }

    /// <remarks>
    /// Write-Error under ErrorActionPreference Stop is a TERMINATING error: it abandons
    /// the rest of the catch. A record write placed after it is dead code, and any text
    /// assertion would still find both substrings present in a plausible order. This
    /// pins the order; the execution harness is what proves the statement is reached.
    /// </remarks>
    [Fact]
    public void Build_WritesTheFailureRecordBeforeWriteError()
    {
        var script = UpdateRelaunchScript.Build(
            SampleSpec(failureRecordPath: FailureRecordPath));

        int catchIndex = OuterCatchIndex(script);
        int writeIndex = script.IndexOf("[System.IO.File]::WriteAllText", StringComparison.Ordinal);
        int errorIndex = script.IndexOf("Write-Error", StringComparison.Ordinal);

        Assert.True(writeIndex > catchIndex, "the record write must sit inside the catch");
        Assert.True(writeIndex < errorIndex, "the record write must precede Write-Error");

        // No free text reaches the record: a closed-vocabulary token and two integers.
        // A field that could carry an exception message or a path is a field that can
        // produce malformed JSON on the one run that matters.
        Assert.Contains("$updateStage", script);
        Assert.Contains("$installerExitKnown", script);
        Assert.DoesNotContain("ConvertTo-Json", script);
    }

    [Fact]
    public void Build_WithoutFailureRecordPath_EmitsNoRecordWrite()
    {
        var script = UpdateRelaunchScript.Build(SampleSpec(failureRecordPath: null));

        // Mirrors Build_WithoutLogPath_EmitsNoTranscript: the field stays genuinely
        // optional, so the emission before this change remains reachable and diffable.
        Assert.DoesNotContain("WriteAllText", script);
    }

    [Fact]
    public void Build_PathWithSingleQuote_IsEscapedInScript()
    {
        var spec = SampleSpec(installerPath: @"C:\Temp\o'brien\setup.exe");
        var script = UpdateRelaunchScript.Build(spec);

        Assert.Contains(@"'C:\Temp\o''brien\setup.exe'", script);
    }

    [Fact]
    public void Build_VerifiesAuthenticodeThenHeldInstallerBeforeStartProcess()
    {
        var script = UpdateRelaunchScript.Build(SampleSpec());

        int openIndex = script.IndexOf("[System.IO.File]::Open", StringComparison.Ordinal);
        int hashIndex = script.IndexOf("$sha256.ComputeHash($installerStream)", StringComparison.Ordinal);
        int comparisonIndex = script.IndexOf(
            "Installer SHA-256 verification failed at the execution boundary.",
            StringComparison.Ordinal);
        int signatureIndex = script.IndexOf("Get-AuthenticodeSignature", StringComparison.Ordinal);
        int installerStartIndex = script.IndexOf(
            "Start-Process -FilePath $installerPath",
            StringComparison.Ordinal);
        int disposeIndex = script.IndexOf("$installerStream.Dispose()", StringComparison.Ordinal);

        Assert.True(openIndex >= 0);
        Assert.True(openIndex > signatureIndex);
        Assert.True(hashIndex > openIndex);
        Assert.True(comparisonIndex > hashIndex);
        Assert.True(installerStartIndex > comparisonIndex);
        Assert.True(disposeIndex > installerStartIndex);
        Assert.Contains("[System.IO.FileShare]::Read", script);
        Assert.Contains("$signature.Status -ne 'Valid'", script);
        Assert.Contains("$signature.Status -ne 'NotSigned'", script);
    }

    /// <summary>
    /// Failing to OBTAIN a signature verdict must not refuse the update; only a verdict
    /// that is present and bad may.
    /// </summary>
    /// <remarks>
    /// Measured on a GitHub runner: Windows PowerShell 5.1 can fail to import
    /// Microsoft.PowerShell.Security, so Get-AuthenticodeSignature does not exist and,
    /// under ErrorActionPreference Stop, the script died at that line before the
    /// installer ever launched. The application falls back to that host wherever
    /// PowerShell 7 is absent, so on such a machine no update could install at all.
    /// <para>
    /// Refusing on an unobtainable verdict was also stricter than the policy the script
    /// states: NotSigned is accepted outright. What guards the boundary is the SHA-256
    /// comparison below, which stays mandatory.
    /// </para>
    /// </remarks>
    [Fact]
    public void Build_UnobtainableSignatureVerdict_DoesNotRefuseTheUpdate()
    {
        var script = UpdateRelaunchScript.Build(SampleSpec());

        int initIndex = script.IndexOf("$signature = $null", StringComparison.Ordinal);
        int tryIndex = script.IndexOf("try {", initIndex, StringComparison.Ordinal);
        int callIndex = script.IndexOf("Get-AuthenticodeSignature", StringComparison.Ordinal);
        int catchIndex = script.IndexOf("} catch {", callIndex, StringComparison.Ordinal);
        int guardIndex = script.IndexOf(
            "if ($null -ne $signature -and $signature.Status -ne 'Valid'",
            StringComparison.Ordinal);
        int refusalIndex = script.IndexOf(
            "Installer Authenticode signature is present but invalid.",
            StringComparison.Ordinal);
        int hashComparisonIndex = script.IndexOf(
            "Installer SHA-256 verification failed at the execution boundary.",
            StringComparison.Ordinal);

        // The call is wrapped, so a host that cannot provide the command does not end
        // the update.
        Assert.True(initIndex >= 0, "the verdict is not initialised");
        Assert.True(tryIndex > initIndex);
        Assert.True(callIndex > tryIndex);
        Assert.True(catchIndex > callIndex, "the call is not wrapped");

        // And the refusal is reached only when a verdict actually exists. Without this
        // guard a null verdict would compare unequal to both accepted values and refuse
        // the update on the strength of nothing at all.
        Assert.True(guardIndex > catchIndex, "the refusal is not guarded by a verdict");
        Assert.True(refusalIndex > guardIndex);

        // Unchanged and load-bearing: the mandatory gate still follows.
        Assert.True(hashComparisonIndex > refusalIndex);
    }

    [Fact]
    public void Build_InvalidInstallerHash_Throws()
    {
        UpdateRelaunchSpec spec = SampleSpec() with
        {
            ExpectedInstallerSha256 = "not-a-hash",
        };

        Assert.Throws<ArgumentException>(() => UpdateRelaunchScript.Build(spec));
    }

    [Fact]
    public void BuildPowerShellArguments_InvalidScriptHash_Throws()
    {
        Assert.Throws<ArgumentException>(
            () => UpdateRelaunchScript.BuildPowerShellArguments(
                @"C:\Temp\relaunch.ps1",
                "not-a-hash",
                RelaunchTarget));
    }

    private const string StandardErrorPath = @"C:\Users\someone\AppData\Local\Heimdall\crash\stderr.log";

    /// <summary>
    /// A session with nowhere to preserve emits exactly the script it emitted before.
    /// </summary>
    /// <remarks>
    /// This is the ordinary case - no launcher, no redirection - and it is the one that must not
    /// change. The whole design turns on it: the relaunch is only rewritten for a session that
    /// actually has an error stream on disk, which is why nothing else in the updater, and no
    /// existing test of it, has to move.
    /// </remarks>
    [Fact]
    public void Build_NoErrorStreamOnDisk_RelaunchesExactlyAsBefore()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec());

        Assert.Contains(
            $"$relaunchProcess = Start-Process -FilePath '{RelaunchTarget}' -PassThru",
            script,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ComSpec", script, StringComparison.Ordinal);
        Assert.DoesNotContain(UpdateRelaunchScript.RelaunchStandardErrorVariable, script, StringComparison.Ordinal);
    }

    /// <summary>
    /// A session whose error stream is a file hands that same file to its successor, in append mode.
    /// </summary>
    [Fact]
    public void Build_ErrorStreamOnDisk_ReopensTheSameFileInAppendMode()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec(standardErrorPath: StandardErrorPath));

        Assert.Contains(
            $"$env:{UpdateRelaunchScript.RelaunchTargetVariable} = '{RelaunchTarget}'",
            script,
            StringComparison.Ordinal);
        Assert.Contains(
            $"$env:{UpdateRelaunchScript.RelaunchStandardErrorVariable} = '{StandardErrorPath}'",
            script,
            StringComparison.Ordinal);
        Assert.Contains("-FilePath $env:ComSpec", script, StringComparison.Ordinal);
        Assert.Contains(
            $"'2>>\"%{UpdateRelaunchScript.RelaunchStandardErrorVariable}%\"'",
            script,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Neither switch that was considered and rejected may appear.
    /// </summary>
    /// <remarks>
    /// <c>-NoNewWindow</c> would make the child inherit every standard handle, including a pipe,
    /// which an application outliving the script then holds open against a reader waiting for its
    /// end - measured, it deadlocks the relauncher's own execution tests.
    /// <c>-RedirectStandardError</c> truncates its target, erasing the crash written before the
    /// update.
    /// </remarks>
    [Theory]
    [InlineData(null)]
    [InlineData(StandardErrorPath)]
    public void Build_NeverInheritsEveryHandleAndNeverTruncates(string? standardErrorPath)
    {
        string script = UpdateRelaunchScript.Build(SampleSpec(standardErrorPath: standardErrorPath));

        Assert.DoesNotContain("-NoNewWindow", script, StringComparison.Ordinal);
        Assert.DoesNotContain("-RedirectStandardError", script, StringComparison.Ordinal);
    }

    /// <summary>
    /// No path reaches the command line: the argument list is fixed tokens and variable names.
    /// </summary>
    /// <remarks>
    /// Two reasons at once. A quoted path inside a single <c>-ArgumentList</c> string is split
    /// differently by Windows PowerShell 5.1 and PowerShell 7, and this script runs under both;
    /// and a path that never reaches the command line cannot carry anything into it.
    /// </remarks>
    [Fact]
    public void Build_ErrorStreamOnDisk_KeepsThePathsOutOfTheArgumentList()
    {
        const string hostile = @"C:\Temp\a b\he said ''hi'' & echo\stderr.log";
        string script = UpdateRelaunchScript.Build(SampleSpec(standardErrorPath: hostile));

        int argumentsAt = script.IndexOf("-ArgumentList", StringComparison.Ordinal);
        Assert.True(argumentsAt >= 0, "the relaunch no longer goes through the command processor");

        int endOfStatement = script.IndexOf('\n', argumentsAt);
        string statement = endOfStatement < 0 ? script[argumentsAt..] : script[argumentsAt..endOfStatement];

        Assert.DoesNotContain("stderr.log", statement, StringComparison.Ordinal);
        Assert.DoesNotContain("Heimdall.exe", statement, StringComparison.Ordinal);
    }

    /// <summary>
    /// A path the command processor cannot carry is declined, not mangled.
    /// </summary>
    /// <remarks>
    /// A percent sign would be re-expanded while the command line is parsed, and a double quote
    /// would close the argument early. Both fall back to the plain relaunch: the session simply
    /// keeps no diagnostic, which is what every session did before this existed.
    /// </remarks>
    [Theory]
    [InlineData(@"C:\Temp\100%\stderr.log")]
    [InlineData("C:\\Temp\\quote\"here\\stderr.log")]
    public void Build_AnErrorStreamPathTheProcessorCannotCarry_FallsBack(string awkward)
    {
        string script = UpdateRelaunchScript.Build(SampleSpec(standardErrorPath: awkward));

        Assert.Contains(
            $"$relaunchProcess = Start-Process -FilePath '{RelaunchTarget}' -PassThru",
            script,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ComSpec", script, StringComparison.Ordinal);
    }

    /// <summary>
    /// A relative error-stream path would resolve against System32 when cmd.exe runs, so it falls
    /// back to the plain relaunch instead of opening an unexpected or unwritable location.
    /// </summary>
    [Theory]
    [InlineData(@"UNC\srv\share\err.log")]
    [InlineData(@"logs\stderr.log")]
    [InlineData("stderr.log")]
    public void Build_ARelativeErrorStreamPath_FallsBack(string relativePath)
    {
        string script = UpdateRelaunchScript.Build(SampleSpec(standardErrorPath: relativePath));

        Assert.Contains(
            $"$relaunchProcess = Start-Process -FilePath '{RelaunchTarget}' -PassThru",
            script,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ComSpec", script, StringComparison.Ordinal);
    }

    private const string DataRoot = @"D:\Heimdall data\it's";

    private const string QuotedDataRootArgument = @"-ArgumentList '--data-dir ""D:\Heimdall data\it''s""'";

    /// <summary>
    /// A copy started on its own data directory comes back on it, not on the everyday profile.
    /// </summary>
    [Fact]
    public void Build_DataRootGiven_RelaunchesOnIt()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec() with { DataRoot = DataRoot + "\\" });

        Assert.Contains(
            $"$relaunchProcess = Start-Process -FilePath '{RelaunchTarget}' {QuotedDataRootArgument} -PassThru",
            script,
            StringComparison.Ordinal);
    }

    /// <summary>A drive root keeps its separator, doubled so that it does not escape the quote.</summary>
    [Fact]
    public void Build_DataRootIsADriveRoot_DoublesTheSeparator()
    {
        string script = UpdateRelaunchScript.Build(SampleSpec() with { DataRoot = @"D:\" });

        Assert.Contains(@"-ArgumentList '--data-dir ""D:\\""'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_DataRootAndErrorStream_CarriesTheDirectoryThroughTheEnvironment()
    {
        string script = UpdateRelaunchScript.Build(
            SampleSpec(standardErrorPath: StandardErrorPath) with { DataRoot = DataRoot });

        Assert.Contains(
            $"$env:{UpdateRelaunchScript.RelaunchDataRootVariable} = 'D:\\Heimdall data\\it''s'",
            script,
            StringComparison.Ordinal);
        Assert.Contains(
            $"'\"%{UpdateRelaunchScript.RelaunchTargetVariable}%\"','--data-dir',"
                + $"'\"%{UpdateRelaunchScript.RelaunchDataRootVariable}%\"',",
            script,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Build_DataRootTheProcessorCannotCarry_FallsBackAndKeepsTheDirectory()
    {
        string script = UpdateRelaunchScript.Build(
            SampleSpec(standardErrorPath: StandardErrorPath) with { DataRoot = @"D:\50%" });

        Assert.DoesNotContain("ComSpec", script, StringComparison.Ordinal);
        Assert.Contains(@"-ArgumentList '--data-dir ""D:\50%""'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildPowerShellArguments_DataRootGiven_TheBootstrapRelaunchesOnIt()
    {
        string bootstrap = DecodeBootstrap(UpdateRelaunchScript.BuildPowerShellArguments(
            @"C:\Temp\heimdall_relaunch.ps1",
            ScriptSha256,
            RelaunchTarget,
            FailureRecordPath,
            DataRoot));

        Assert.Contains(
            $"Start-Process -FilePath $relaunchTarget {QuotedDataRootArgument}",
            bootstrap,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(@"C:\Temp\stderr.log", true)]
    [InlineData(@"\\srv\share\stderr.log", true)]
    [InlineData(@"UNC\srv\share\err.log", false)]
    [InlineData(@"C:\Temp\50%\stderr.log", false)]
    [InlineData("C:\\Temp\\q\"uote.log", false)]
    public void CanCarryThroughCommandProcessor_AnswersPerPath(string? path, bool expected)
        => Assert.Equal(expected, UpdateRelaunchScript.CanCarryThroughCommandProcessor(path));
}
