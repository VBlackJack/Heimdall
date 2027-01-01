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

using System.Globalization;
using System.Text;
using Heimdall.Core.Security;

namespace Heimdall.Core.Updates;

/// <summary>
/// Inputs for the detached relauncher script: which installer to run, which
/// executable to relaunch, the process to wait on, and where the script lives.
/// </summary>
/// <param name="ProcessStartTimeUtc">
/// The start time of the process to wait on, as a Windows FILETIME in UTC. It identifies
/// the process: a process id alone can be reused by an unrelated process once the
/// application has exited. Must be positive.
/// </param>
public sealed record UpdateRelaunchSpec(
    string InstallerPath,
    string ExpectedInstallerSha256,
    string TargetExecutablePath,
    int ProcessId,
    long ProcessStartTimeUtc,
    string ScriptPath,
    string StagingDirectory,
    bool RequiresElevation = false,
    string InstallerArguments = UpdateRelaunchScript.DefaultInstallerArguments,
    int WaitTimeoutSeconds = UpdateRelaunchScript.DefaultWaitTimeoutSeconds,
    string? LogPath = null,
    string? FailureRecordPath = null,
    string? StandardErrorPath = null,
    string? DataRoot = null);

/// <summary>
/// Pure builder for the detached PowerShell relauncher used by the in-app updater.
/// The running executable is file-locked while the installer overwrites it and the
/// silent installer does not relaunch the app, so a hidden PowerShell host waits for
/// the app to exit, runs the installer, relaunches the app, and self-deletes.
/// Every member is deterministic from its inputs: no I/O, no process launching.
/// </summary>
public static class UpdateRelaunchScript
{
    /// <summary>Default silent installer arguments (Inno Setup compatible).</summary>
    public const string DefaultInstallerArguments = "/SILENT /NORESTART";

    /// <summary>
    /// The silent arguments plus the destination, so the installer replaces the copy
    /// that is running rather than the one its own registry lookup names.
    /// </summary>
    /// <remarks>
    /// Without <c>/DIR</c> the destination came from Inno's previous-install lookup in
    /// the hive matching the current elevation, which is decided separately by the
    /// writability probe. Whenever the two disagreed - a per-user install whose
    /// directory was later made read-only, a cleaned registry, an MSI deployment -
    /// the update went to the default directory and the old copy was relaunched.
    /// </remarks>
    public static string InstallerArgumentsFor(string installDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);
        string trimmed = installDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return DefaultInstallerArguments + " /DIR=\"" + trimmed + "\"";
    }

    /// <summary>Default number of seconds to wait for the app process to exit.</summary>
    public const int DefaultWaitTimeoutSeconds = 120;

    /// <summary>One second in FILETIME ticks (100 ns units).</summary>
    public const long FileTimeTicksPerSecond = 10_000_000L;

    /// <summary>
    /// How far the waited process's start time may differ from the one the application
    /// captured before it still counts as the application: one second, as
    /// <c>PlinkSizeSessionJanitor.StartTimeTolerance</c> does for the same comparison.
    /// </summary>
    public const long StartTimeToleranceFileTimeTicks = FileTimeTicksPerSecond;

    /// <summary>Milliseconds in a second, for the wait conversion.</summary>
    public const int MillisecondsPerSecond = 1000;

    /// <summary>
    /// Largest timeout whose millisecond value still fits an <see cref="int"/>
    /// (about 24 days), which is what <c>Process.WaitForExit(int)</c> takes.
    /// </summary>
    public const int MaxWaitTimeoutSeconds = int.MaxValue / MillisecondsPerSecond;

    /// <summary>
    /// Flags passed to the PowerShell host so the relauncher runs hidden, without
    /// loading a profile and without interactive prompts.
    /// </summary>
    public const string PowerShellFlags =
        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden";

    /// <summary>
    /// Win32 <c>ERROR_CANCELLED</c>: what ShellExecute reports when the user declines
    /// the elevation consent prompt. It surfaces from <c>Start-Process -Verb RunAs</c>
    /// as a <c>Win32Exception</c>, usually wrapped in an <c>InvalidOperationException</c>.
    /// </summary>
    public const int Win32ErrorCancelled = 1223;

    /// <summary>
    /// The variable through which the script tells the bootstrap that the relaunch is
    /// now its responsibility. The bootstrap initialises it to <c>$false</c> and the
    /// script's very first statement sets it to <c>$true</c>; both run in one scope
    /// because the bootstrap executes the script with <c>Invoke-Expression</c>.
    /// </summary>
    /// <remarks>
    /// This is what lets the two guarantees compose. A script that never starts - the
    /// file was tampered with, or it does not parse, so no statement of it runs - leaves
    /// the flag false and the bootstrap brings the application back. A script that
    /// starts and then fails has its own <c>finally</c> for that, and the flag stops the
    /// bootstrap from starting a second instance on top of it.
    /// </remarks>
    public const string RelaunchOwnedVariable = "relaunchOwnedByScript";

    /// <summary>
    /// Escapes a value for embedding inside a PowerShell single-quoted literal, through
    /// <see cref="PowerShellSingleQuotedString.EscapeContent"/>: the apostrophe and the four
    /// typographic single quotes are each doubled.
    /// </summary>
    public static string EscapeSingleQuoted(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return PowerShellSingleQuotedString.EscapeContent(value);
    }

    /// <summary>Environment variable carrying the executable to the command processor.</summary>
    public const string RelaunchTargetVariable = "HEIMDALL_RELAUNCH_TARGET";

    /// <summary>The application's option naming the data directory it runs on.</summary>
    public const string DataDirectoryOption = "--data-dir";

    /// <summary>Environment variable carrying the data directory to the command processor.</summary>
    public const string RelaunchDataRootVariable = "HEIMDALL_RELAUNCH_DATA_ROOT";

    /// <summary>Environment variable carrying the error-stream file to the command processor.</summary>
    public const string RelaunchStandardErrorVariable = "HEIMDALL_RELAUNCH_STDERR";

    /// <summary>
    /// Whether a path can be handed to the command processor through an environment variable.
    /// </summary>
    /// <remarks>
    /// The command processor expands <c>%NAME%</c> while parsing, so a path containing a percent
    /// sign would be re-expanded against whatever else happens to be defined, and a path containing
    /// a double quote would end the quoted argument early. Neither is worth handling: both are
    /// refused, the relaunch falls back to the plain form, and the diagnostic is simply not
    /// preserved for that session. A best-effort diagnostic that declines awkward input is better
    /// than a relaunch that opens the wrong file - or none at all.
    /// </remarks>
    public static bool CanCarryThroughCommandProcessor(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path)
        && !path.Contains('%', StringComparison.Ordinal)
        && !path.Contains('"', StringComparison.Ordinal);

    /// <summary>
    /// Writes the statement that starts the application again, preserving the error stream when
    /// the session being replaced had one pointed at a file.
    /// </summary>
    /// <remarks>
    /// <para><b>Why this is not simply <c>-NoNewWindow</c>.</b> That switch would make the child
    /// inherit this script's standard handles, which does carry a redirected error stream - and
    /// everything else with it. A handle that is a pipe would then be held open by an application
    /// that outlives the script, and whoever is reading the other end waits for an end that never
    /// comes. Measured on 2026-09-14: it deadlocks the relauncher's own execution tests, which read
    /// the host's output to completion, and it would deadlock any caller that does the same.</para>
    /// <para><b>Why not <c>-RedirectStandardError</c>.</b> It truncates its target, which would
    /// erase the crash written before the update - the one record worth keeping.</para>
    /// <para>So the file is reopened, in append mode, by the command processor, which then hands it
    /// to the application and exits. Nothing is inherited from this script, and nothing is
    /// truncated.</para>
    /// <para><b>Why the paths travel in the environment.</b> A quoted path inside a single
    /// <c>-ArgumentList</c> string is split differently by Windows PowerShell 5.1 and PowerShell 7,
    /// and this script is executed under both. Carrying them as variables leaves the argument list
    /// made of fixed tokens, which also means a hostile path cannot reach the command line at
    /// all.</para>
    /// </remarks>
    private static void AppendRelaunchInvocation(StringBuilder sb, UpdateRelaunchSpec spec)
    {
        string target = EscapeSingleQuoted(spec.TargetExecutablePath);
        bool hasDataRoot = !string.IsNullOrEmpty(spec.DataRoot);

        if (!CanCarryThroughCommandProcessor(spec.StandardErrorPath)
            || !CanCarryThroughCommandProcessor(spec.TargetExecutablePath)
            || (hasDataRoot && !CanCarryThroughCommandProcessor(spec.DataRoot)))
        {
            sb.AppendLine(
                $"            $relaunchProcess = Start-Process -FilePath '{target}'"
                    + $"{DataDirectoryArgumentList(spec.DataRoot)} -PassThru");
            return;
        }

        string dataRootTokens = string.Empty;
        if (hasDataRoot)
        {
            sb.AppendLine(
                $"            $env:{RelaunchDataRootVariable} = "
                    + $"'{EscapeSingleQuoted(CommandLineDirectory(spec.DataRoot!))}'");
            dataRootTokens = $"'{DataDirectoryOption}','\"%{RelaunchDataRootVariable}%\"',";
        }

        sb.AppendLine($"            $env:{RelaunchTargetVariable} = '{target}'");
        sb.AppendLine(
            $"            $env:{RelaunchStandardErrorVariable} = "
                + $"'{EscapeSingleQuoted(spec.StandardErrorPath!)}'");

        // -PassThru hands back the command processor, not the application: what follows logs the
        // id descriptively and never acts on it, and the alternative - resolving the application's
        // own id afterwards - would be a lookup by name racing every other instance.
        sb.AppendLine(
            "            $relaunchProcess = Start-Process -FilePath $env:ComSpec -ArgumentList "
                + $"'/c','start','\"\"','/b','\"%{RelaunchTargetVariable}%\"',{dataRootTokens}"
                + $"'2>>\"%{RelaunchStandardErrorVariable}%\"' -WindowStyle Hidden -PassThru");
    }

    /// <summary>
    /// The <c>-ArgumentList</c> that starts the application on <paramref name="dataRoot"/>
    /// again, or nothing when it runs on the ordinary profile. One string, which both
    /// PowerShell hosts pass to the command line as it is.
    /// </summary>
    private static string DataDirectoryArgumentList(string? dataRoot) =>
        string.IsNullOrEmpty(dataRoot)
            ? string.Empty
            : $" -ArgumentList '{DataDirectoryOption} "
                + $"\"{EscapeSingleQuoted(CommandLineDirectory(dataRoot))}\"'";

    /// <summary>
    /// A directory as it goes between double quotes on a command line. A backslash before the
    /// closing quote would escape it, so the trailing separator is dropped, and the one a
    /// drive root must keep is doubled.
    /// </summary>
    private static string CommandLineDirectory(string directory)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(directory);
        int trailingBackslashes = trimmed.Length - trimmed.TrimEnd('\\').Length;
        return trimmed + new string('\\', trailingBackslashes);
    }

    /// <summary>
    /// Builds the command-line arguments for a trusted in-memory bootstrap. The
    /// bootstrap reads the script once under a deny-write handle, verifies its pinned
    /// SHA-256, and executes those verified bytes without reopening the script path.
    /// </summary>
    /// <param name="scriptPath">The script the bootstrap reads and verifies.</param>
    /// <param name="expectedScriptSha256">The digest the script bytes must match.</param>
    /// <param name="targetExecutablePath">
    /// The application to bring back if the script never gets to run. The script has
    /// its own relaunch for every failure after it starts; this one covers the failures
    /// before that, which used to leave the user with no application at all.
    /// </param>
    /// <param name="failureRecordPath">
    /// Where to record a failure that happened before the script started, so the next
    /// startup can say so. Null records nothing.
    /// </param>
    /// <param name="dataRoot">
    /// The data directory the application was started on with <see cref="DataDirectoryOption"/>,
    /// or null for the ordinary profile.
    /// </param>
    public static string BuildPowerShellArguments(
        string scriptPath,
        string expectedScriptSha256,
        string targetExecutablePath,
        string? failureRecordPath = null,
        string? dataRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);
        ValidateSha256(expectedScriptSha256, nameof(expectedScriptSha256));
        ArgumentException.ThrowIfNullOrWhiteSpace(targetExecutablePath);
        ValidateOptionalLiteral(dataRoot, nameof(dataRoot));

        string bootstrap = BuildScriptBootstrap(
            scriptPath,
            expectedScriptSha256,
            targetExecutablePath,
            failureRecordPath,
            dataRoot);
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrap));
        return $"{PowerShellFlags} -EncodedCommand {encoded}";
    }

    /// <summary>
    /// Builds the full relauncher script text from a spec. The relaunch and cleanup
    /// run inside a <c>finally</c> block so the user is never left without the app.
    /// </summary>
    public static string Build(UpdateRelaunchSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateSha256(spec.ExpectedInstallerSha256, nameof(spec.ExpectedInstallerSha256));
        ValidateLiteral(spec.InstallerPath, nameof(spec.InstallerPath));
        ValidateLiteral(spec.TargetExecutablePath, nameof(spec.TargetExecutablePath));
        ValidateLiteral(spec.ScriptPath, nameof(spec.ScriptPath));
        ValidateLiteral(spec.StagingDirectory, nameof(spec.StagingDirectory));
        ValidateLiteral(spec.InstallerArguments, nameof(spec.InstallerArguments));
        ValidateOptionalLiteral(spec.LogPath, nameof(spec.LogPath));
        ValidateOptionalLiteral(spec.FailureRecordPath, nameof(spec.FailureRecordPath));
        ValidateOptionalLiteral(spec.DataRoot, nameof(spec.DataRoot));

        // Never fall back to matching on the id alone: that is the defect this value fixes.
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            spec.ProcessStartTimeUtc, 0L, nameof(spec.ProcessStartTimeUtc));

        // A negative value would mean "wait forever" to WaitForExit, and a value above the
        // int range would overflow the millisecond conversion.
        ArgumentOutOfRangeException.ThrowIfNegative(spec.WaitTimeoutSeconds, nameof(spec.WaitTimeoutSeconds));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            spec.WaitTimeoutSeconds, MaxWaitTimeoutSeconds, nameof(spec.WaitTimeoutSeconds));
        int waitMilliseconds = spec.WaitTimeoutSeconds * MillisecondsPerSecond;

        bool hasLog = !string.IsNullOrEmpty(spec.LogPath);
        bool hasFailureRecord = !string.IsNullOrEmpty(spec.FailureRecordPath);
        string elevation = spec.RequiresElevation ? " -Verb RunAs" : string.Empty;
        string installerPath = EscapeSingleQuoted(spec.InstallerPath);
        string expectedInstallerSha256 = EscapeSingleQuoted(spec.ExpectedInstallerSha256);

        StringBuilder sb = new();

        // The first statement, before anything that can fail: from here on the script
        // owns the relaunch, and the bootstrap must not start a second instance.
        sb.AppendLine($"${RelaunchOwnedVariable} = $true");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine("$transcriptStarted = $false");
        sb.AppendLine("$installerStream = $null");
        sb.AppendLine($"$installerPath = '{installerPath}'");
        sb.AppendLine($"$expectedInstallerSha256 = '{expectedInstallerSha256}'");
        sb.AppendLine($"$updateStage = '{UpdateOutcomeStage.Preparation}'");
        sb.AppendLine("$installerExitCode = 0");
        sb.AppendLine("$installerExitKnown = 0");
        sb.AppendLine("try {");

        if (hasLog)
        {
            // Losing the transcript must not lose the update: a log path held open by
            // an earlier relauncher, or transcription disabled by policy, is not a
            // reason to leave the user on the old version.
            sb.AppendLine("    try {");
            sb.AppendLine($"        Start-Transcript -Path '{EscapeSingleQuoted(spec.LogPath!)}' -Append");
            sb.AppendLine("        $transcriptStarted = $true");
            sb.AppendLine("    } catch {");
            sb.AppendLine("        Write-Warning ('Transcript unavailable: ' + $_)");
            sb.AppendLine("    }");
        }

        // Waiting on the application, in one step that cannot be fooled by a recycled id.
        //
        // Nothing holds a handle to the application while this script starts (about one
        // second of PowerShell startup), so if the application exits first Windows may
        // hand its id to an unrelated process. Waiting on the bare id then waited out the
        // whole timeout (two minutes in production) and recorded ApplicationStillRunning,
        // which refuses the install AND skips the relaunch: neither the update nor the
        // application. The same race produced a CI flake in the execution tests on
        // 2026-11-26 (run 45848223717).
        //
        // So the process is opened once and identified by its start time, which the
        // application captured before it left:
        //  - Reading Handle opens and caches a handle. Without it, StartTime and the wait
        //    would each reopen the process by id, which reopens the race between them.
        //    With it, the identity check and the wait act on one kernel object.
        //  - A process that cannot be opened or read is "not the application". The script
        //    host inherits the application's token (UseShellExecute is false in
        //    SystemUpdateInstallerHost), so it can always open the real application.
        //  - The start time is compared within a tolerance of one second. A process that
        //    reuses the id started after the application exited, seconds later at the
        //    least, so the tolerance costs nothing, whereas a false "different process"
        //    is the dangerous direction: the installer would then run over the live
        //    application, which Inno Setup force-closes mid-session.
        //  - WaitForExit returns false on a timeout and true on an exit, so the two are
        //    told apart here without the error Wait-Process raised for both. The
        //    refusal keeps its meaning: an installer must not start over a live
        //    application.
        // The timeout is converted to milliseconds in C#, where the range is checked,
        // and emitted as a literal.
        sb.AppendLine("    $app = $null");
        sb.AppendLine("    try {");
        sb.AppendLine($"        $app = Get-Process -Id {spec.ProcessId} -ErrorAction Stop");
        sb.AppendLine("        $null = $app.Handle");
        sb.AppendLine(
            "        if ([Math]::Abs($app.StartTime.ToFileTimeUtc() - "
            + $"{spec.ProcessStartTimeUtc.ToString(CultureInfo.InvariantCulture)}) "
            + $"-gt {StartTimeToleranceFileTimeTicks.ToString(CultureInfo.InvariantCulture)}) {{");
        sb.AppendLine(
            "            Write-Output ('heimdall-update: process id "
            + $"{spec.ProcessId} belongs to another process, treated as exited')");
        sb.AppendLine("            $app = $null");
        sb.AppendLine("        }");
        sb.AppendLine("    } catch {");
        sb.AppendLine("        $app = $null");
        sb.AppendLine("    }");
        sb.AppendLine(
            "    if ($null -ne $app -and -not $app.WaitForExit("
            + $"{waitMilliseconds.ToString(CultureInfo.InvariantCulture)})) {{");
        sb.AppendLine($"        $updateStage = '{UpdateOutcomeStage.ApplicationStillRunning}'");
        sb.AppendLine("        throw 'The application is still running after the wait timeout.'");
        sb.AppendLine("    }");

        // Obtaining a verdict and judging one are separate things, and only the second
        // is a reason to refuse. Measured on a GitHub runner: Windows PowerShell 5.1 can
        // fail to import Microsoft.PowerShell.Security, so the command does not exist at
        // all, and under ErrorActionPreference Stop that aborted the update before the
        // installer ever launched - for a reason with nothing to do with the package.
        //
        // Treating an unobtainable verdict as fatal was also stricter than the policy
        // below states: NotSigned is accepted outright, so an unsigned installer already
        // passes here. What actually guards the boundary is the SHA-256 comparison that
        // follows, which is mandatory and cannot be skipped.
        sb.AppendLine("    $signature = $null");
        sb.AppendLine("    try {");
        sb.AppendLine(
            "        $signature = Get-AuthenticodeSignature -LiteralPath $installerPath");
        sb.AppendLine("    } catch {");
        sb.AppendLine(
            "        Write-Warning ('Authenticode verdict unavailable: ' + $_)");
        sb.AppendLine("    }");
        sb.AppendLine(
            "    if ($null -ne $signature -and $signature.Status -ne 'Valid' "
            + "-and $signature.Status -ne 'NotSigned') {");
        sb.AppendLine("        throw 'Installer Authenticode signature is present but invalid.'");
        sb.AppendLine("    }");
        sb.AppendLine(
            "    $installerStream = [System.IO.File]::Open($installerPath, "
            + "[System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, "
            + "[System.IO.FileShare]::Read)");
        sb.AppendLine("    $sha256 = [System.Security.Cryptography.SHA256]::Create()");
        sb.AppendLine("    try {");
        sb.AppendLine(
            "        $actualInstallerSha256 = "
            + "([System.BitConverter]::ToString($sha256.ComputeHash($installerStream))).Replace('-', '')");
        sb.AppendLine("    } finally {");
        sb.AppendLine("        $sha256.Dispose()");
        sb.AppendLine("    }");
        sb.AppendLine($"    $updateStage = '{UpdateOutcomeStage.IntegrityRejected}'");
        sb.AppendLine(
            "    if (-not [System.String]::Equals($actualInstallerSha256, "
            + "$expectedInstallerSha256, [System.StringComparison]::OrdinalIgnoreCase)) {");
        sb.AppendLine("        throw 'Installer SHA-256 verification failed at the execution boundary.'");
        sb.AppendLine("    }");
        sb.AppendLine($"    $updateStage = '{UpdateOutcomeStage.InstallerLaunch}'");
        sb.AppendLine(
            $"    $installerProcess = Start-Process -FilePath $installerPath{elevation} "
            + $"-ArgumentList '{EscapeSingleQuoted(spec.InstallerArguments)}' -Wait -PassThru");

        // The guard wraps the property ACCESS, not merely the null object. Reading
        // ExitCode can throw depending on how the process was started, and an
        // unreadable code must degrade to exactly today's behaviour rather than be
        // reported as a failure that was never measured.
        sb.AppendLine("    if ($null -ne $installerProcess) {");
        sb.AppendLine("        try {");
        sb.AppendLine("            $installerExitCode = [int]$installerProcess.ExitCode");
        sb.AppendLine("            $installerExitKnown = 1");
        sb.AppendLine("        } catch {");
        sb.AppendLine("            $installerExitKnown = 0");
        sb.AppendLine("        }");
        sb.AppendLine("    }");

        // Both conditions, deliberately: an unknown code is never a failure.
        sb.AppendLine(
            "    if ($installerExitKnown -eq 1 -and $installerExitCode -ne 0) {");
        sb.AppendLine($"        $updateStage = '{UpdateOutcomeStage.InstallerExit}'");
        sb.AppendLine("        throw 'Installer reported a non-zero exit code.'");
        sb.AppendLine("    }");
        sb.AppendLine("} catch {");

        // A declined consent prompt never reaches the installer, so no Inno exit code
        // can describe it: it arrives as ERROR_CANCELLED from ShellExecute, somewhere in
        // the exception chain of the launch. Only the launch stage is inspected; the
        // same code raised anywhere else would be a coincidence, not a decision.
        sb.AppendLine($"    if ($updateStage -eq '{UpdateOutcomeStage.InstallerLaunch}') {{");
        sb.AppendLine("        $inspected = $_.Exception");
        sb.AppendLine("        while ($null -ne $inspected) {");
        sb.AppendLine(
            "            if ($inspected -is [System.ComponentModel.Win32Exception] "
            + $"-and $inspected.NativeErrorCode -eq {Win32ErrorCancelled.ToString(CultureInfo.InvariantCulture)}) {{");
        sb.AppendLine($"                $updateStage = '{UpdateOutcomeStage.ElevationDeclined}'");
        sb.AppendLine("            }");
        sb.AppendLine("            $inspected = $inspected.InnerException");
        sb.AppendLine("        }");
        sb.AppendLine("    }");

        // STRICTLY BEFORE Write-Error, and that ordering is the whole point. Under
        // $ErrorActionPreference = 'Stop' a Write-Error inside a catch is a TERMINATING
        // error: it abandons the rest of the block. Anything appended after it is dead
        // code that no text assertion can tell from live code.
        //
        // Wrapped in its own try/catch because failing to explain a failure must never
        // become a second failure - the finally below still has to bring the
        // application back.
        if (hasFailureRecord)
        {
            AppendFailureRecordWrite(sb, "    ", spec.FailureRecordPath!, stageExpression: "$updateStage");
        }

        sb.AppendLine("    Write-Error $_");
        sb.AppendLine("} finally {");
        sb.AppendLine("    if ($null -ne $installerStream) {");
        sb.AppendLine("        $installerStream.Dispose()");
        sb.AppendLine("    }");

        // The relaunch says what it decided, into the transcript, while the transcript is
        // still open. Nothing here wrote anything on the success path: "the application did
        // not come back" and "the relaunch was never attempted" left exactly the same
        // silence, and no failure record is written when nothing throws. Twice on CI - and
        // the second time on master - a test watched for the relaunch and could not tell
        // which of the two had happened.
        //
        // The one case in which the application must NOT be started: it never exited,
        // so it is still there. A second instance would only hand over to it.
        sb.AppendLine("    $relaunchProcess = $null");
        sb.AppendLine("    $relaunchProcessId = 0");
        sb.AppendLine($"    if ($updateStage -ne '{UpdateOutcomeStage.ApplicationStillRunning}') {{");
        sb.AppendLine(
            "        Write-Output ('heimdall-update: relaunch starting after stage ' + $updateStage)");
        sb.AppendLine("        try {");
        AppendRelaunchInvocation(sb, spec);
        sb.AppendLine("        } catch {");
        sb.AppendLine("            Write-Warning $_");
        sb.AppendLine("        }");

        // Guarded exactly like the installer's ExitCode read above, and for the same
        // measured reason: reading a property of a process object can throw depending on
        // how the process was started, and failing to describe the relaunch must never
        // become a second failure. The line sits outside that guard so an id of 0 is
        // reported rather than omitted.
        sb.AppendLine("        if ($null -ne $relaunchProcess) {");
        sb.AppendLine("            try {");
        sb.AppendLine("                $relaunchProcessId = [int]$relaunchProcess.Id");
        sb.AppendLine("            } catch {");
        sb.AppendLine("                $relaunchProcessId = 0");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine(
            "        Write-Output ('heimdall-update: relaunch started process id ' + $relaunchProcessId)");
        sb.AppendLine("    } else {");
        sb.AppendLine(
            "        Write-Output ('heimdall-update: relaunch skipped, stage ' + $updateStage)");
        sb.AppendLine("    }");

        if (hasLog)
        {
            sb.AppendLine("    if ($transcriptStarted) {");
            sb.AppendLine("        Stop-Transcript -ErrorAction SilentlyContinue");
            sb.AppendLine("    }");
        }

        sb.AppendLine(
            $"    Remove-Item -LiteralPath '{installerPath}' -Force -ErrorAction SilentlyContinue");
        sb.AppendLine(
            $"    Remove-Item -LiteralPath '{EscapeSingleQuoted(spec.ScriptPath)}' -Force -ErrorAction SilentlyContinue");

        // -Recurse, because without it a non-empty directory asks for confirmation, and
        // under -NonInteractive that request is an invalid-operation error from the host
        // that -ErrorAction SilentlyContinue does not cover. Measured: it truncated the
        // rest of the finally and left the directory, with the installer inside it.
        sb.AppendLine(
            $"    Remove-Item -LiteralPath '{EscapeSingleQuoted(spec.StagingDirectory)}' "
            + "-Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("}");

        return sb.ToString();
    }

    /// <summary>
    /// The bootstrap that <c>-EncodedCommand</c> runs. It has its own failure path,
    /// because the script's guarantees only start once the script starts.
    /// </summary>
    /// <remarks>
    /// Everything before <c>Invoke-Expression</c> can fail - a script file that was
    /// deleted, locked or tampered with, a script that does not parse - and every one
    /// of those failures used to end the host silently, with the application already
    /// gone. The <c>finally</c> here brings it back whenever the script did not get far
    /// enough to do so itself, and the <c>catch</c> records a preparation failure so the
    /// next startup can say what happened.
    /// </remarks>
    internal static string BuildScriptBootstrap(
        string scriptPath,
        string expectedScriptSha256,
        string targetExecutablePath,
        string? failureRecordPath,
        string? dataRoot = null)
    {
        StringBuilder sb = new();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine($"${RelaunchOwnedVariable} = $false");
        sb.AppendLine($"$relaunchTarget = '{EscapeSingleQuoted(targetExecutablePath)}'");
        sb.AppendLine("try {");

        // Advisory, matching the policy the script itself states: the Authenticode
        // verdict is optional and the SHA-256 comparison is the gate. This import is the
        // exact module whose failure to load under Windows PowerShell 5.1 is documented
        // (BL-0091), and the host started here is always Windows PowerShell.
        sb.AppendLine(
            "    $securityModulePath = Join-Path $PSHOME "
            + "'Modules\\Microsoft.PowerShell.Security\\Microsoft.PowerShell.Security.psd1'");
        sb.AppendLine("    try {");
        sb.AppendLine("        Import-Module -Name $securityModulePath -ErrorAction Stop");
        sb.AppendLine("    } catch {");
        sb.AppendLine("        Write-Warning ('Security module unavailable: ' + $_)");
        sb.AppendLine("    }");
        sb.AppendLine($"    $scriptPath = '{EscapeSingleQuoted(scriptPath)}'");
        sb.AppendLine(
            $"    $expectedScriptSha256 = '{EscapeSingleQuoted(expectedScriptSha256)}'");
        sb.AppendLine(
            "    $scriptStream = [System.IO.File]::Open($scriptPath, "
            + "[System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, "
            + "[System.IO.FileShare]::Read)");
        sb.AppendLine("    try {");
        sb.AppendLine("        $memory = New-Object System.IO.MemoryStream");
        sb.AppendLine("        try {");
        sb.AppendLine("            $scriptStream.CopyTo($memory)");
        sb.AppendLine("            $scriptBytes = $memory.ToArray()");
        sb.AppendLine("        } finally {");
        sb.AppendLine("            $memory.Dispose()");
        sb.AppendLine("        }");
        sb.AppendLine("    } finally {");
        sb.AppendLine("        $scriptStream.Dispose()");
        sb.AppendLine("    }");
        sb.AppendLine("    $sha256 = [System.Security.Cryptography.SHA256]::Create()");
        sb.AppendLine("    try {");
        sb.AppendLine(
            "        $actualScriptSha256 = "
            + "([System.BitConverter]::ToString($sha256.ComputeHash($scriptBytes))).Replace('-', '')");
        sb.AppendLine("    } finally {");
        sb.AppendLine("        $sha256.Dispose()");
        sb.AppendLine("    }");
        sb.AppendLine(
            "    if (-not [System.String]::Equals($actualScriptSha256, "
            + "$expectedScriptSha256, [System.StringComparison]::OrdinalIgnoreCase)) {");
        sb.AppendLine("        throw 'Relauncher script SHA-256 verification failed.'");
        sb.AppendLine("    }");
        sb.AppendLine("    $scriptText = [System.Text.Encoding]::UTF8.GetString($scriptBytes)");
        sb.AppendLine("    Invoke-Expression $scriptText");
        sb.AppendLine("} catch {");

        // Only when the script never started: once it has, its own record is the
        // account of what happened, and this one would overwrite it with less.
        if (!string.IsNullOrEmpty(failureRecordPath))
        {
            sb.AppendLine($"    if (-not ${RelaunchOwnedVariable}) {{");
            AppendFailureRecordWrite(
                sb,
                "        ",
                failureRecordPath,
                stageExpression: $"'{UpdateOutcomeStage.Preparation}'",
                scriptVariablesDefined: false);
            sb.AppendLine("    }");
        }

        sb.AppendLine("    Write-Error $_");
        sb.AppendLine("} finally {");
        sb.AppendLine($"    if (-not ${RelaunchOwnedVariable}) {{");
        sb.AppendLine("        try {");
        sb.AppendLine($"            Start-Process -FilePath $relaunchTarget{DataDirectoryArgumentList(dataRoot)}");
        sb.AppendLine("        } catch {");
        sb.AppendLine("            Write-Warning $_");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// Emits the guarded write of a failure record. One emitter for both the script and
    /// the bootstrap, so the two cannot drift into writing different JSON.
    /// </summary>
    /// <remarks>
    /// The stage is an expression rather than a value because the script reports the
    /// stage it reached, held in a variable, while the bootstrap always reports
    /// preparation. The exit-code fields come from the script's variables only when
    /// the script defined them: the bootstrap writes before the script ran, and an
    /// undefined variable concatenates as empty text, which would leave a hole in the
    /// JSON on the one run that matters.
    /// </remarks>
    private static void AppendFailureRecordWrite(
        StringBuilder sb,
        string indent,
        string failureRecordPath,
        string stageExpression,
        bool scriptVariablesDefined = true)
    {
        string exitCodeExpression = scriptVariablesDefined ? "$installerExitCode" : "'0'";
        string exitKnownExpression = scriptVariablesDefined ? "$installerExitKnown" : "'0'";

        sb.AppendLine($"{indent}try {{");
        sb.AppendLine(
            $"{indent}    [System.IO.File]::WriteAllText('"
            + EscapeSingleQuoted(failureRecordPath)
            + "', '{\"schemaVersion\":"
            + UpdateFailureRecord.CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture)
            + ",\"stage\":\"' + " + stageExpression + " + '\",\"installerExitCode\":' "
            + "+ " + exitCodeExpression + " + ',\"installerExitCodeKnown\":' "
            + "+ " + exitKnownExpression + " + '}')");
        sb.AppendLine($"{indent}}} catch {{");
        sb.AppendLine($"{indent}}}");
    }

    private static void ValidateSha256(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length != 64 || !value.All(Uri.IsHexDigit))
        {
            throw new ArgumentException(
                "Expected SHA-256 must contain exactly 64 hexadecimal characters.",
                parameterName);
        }
    }

    /// <summary>
    /// Refuses a value that could not survive a single-quoted literal intact. Quotes are
    /// escaped; control characters are not representable and are refused instead.
    /// </summary>
    /// <remarks>
    /// A single-quoted PowerShell literal spans lines, so a newline cannot break out of
    /// it. It can, however, make the emitted text mean something other than a path, and
    /// no Windows path legitimately contains one. Refusing at the boundary keeps the
    /// invariant "every interpolated value is a quoted literal" checkable in one place.
    /// </remarks>
    private static void ValidateLiteral(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Any(char.IsControl))
        {
            throw new ArgumentException(
                "Values embedded in the relauncher script must not contain control characters.",
                parameterName);
        }
    }

    private static void ValidateOptionalLiteral(string? value, string parameterName)
    {
        if (value is not null)
        {
            ValidateLiteral(value, parameterName);
        }
    }
}
