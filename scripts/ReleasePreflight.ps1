<#
.SYNOPSIS
    Checks, before a Release run bumps the version, that the tree it is about to ship is
    the one CI verified; decides what the release gates' findings do to the run; builds
    the `gh release create` arguments, pinned to the release commit.

.DESCRIPTION
    Dot-source this file to get Invoke-ReleasePreflight, Resolve-ReleaseGateOutcome,
    Get-ReleaseGateOverrideNotes, Get-ReleaseCreateArgs and Invoke-NativeCapture.

    Build.ps1 used to check only that the application project had no pending change. A
    release could therefore be built from a feature branch, from a master behind or ahead
    of origin, from uncommitted edits anywhere else in the tree, or from a commit CI had
    not finished with: v2026.102702 was published 28 seconds after its push. And
    `gh release create` took no --target, so the tag pointed at whatever the default
    branch was when GitHub processed the call.

    The preflight runs four checks and reports every failure, not only the first:
      1. the whole working tree is clean (`git status --porcelain` is empty);
      2. the current branch is master;
      3. after `git fetch origin master`, HEAD is origin/master;
      4. the latest ci.yml run of the push event whose headSha is HEAD completed with
         conclusion success. The pull request run of the same change carries another
         SHA (GitHub's merge commit), so only the push run of master vouches for HEAD.
         "No run", "in progress" and "failed" are reported separately; with -WaitForCi
         a run in progress is polled every CiPollIntervalSeconds for at most
         CiMaxWaitSeconds.

    Build.ps1 makes a failure fatal under -Publish and prints it as a warning under
    -DryRun or a plain Release build. The one override of the whole release gate set,
    this preflight and the WebView2 runtime age alike, is -AcceptCiFailure "<reason>":
    the publish continues and the reason, with the findings it overrode, goes into the
    generated release notes. There is no other override.

    Git, gh and the wait are reached through injectable script blocks so the suite can
    feed them recorded outputs. Git and gh receive an argument array and return an
    object with ExitCode and Lines; the wait receives a number of seconds.

.NOTES
    Copyright 2026 Julien Bombled
    Licensed under the Apache License, Version 2.0

    Kept compatible with Windows PowerShell 5.1: Build.ps1 is invoked through
    powershell.exe, so no PowerShell 7 only syntax here.
#>

# The -AcceptCiFailure reason is published, so it goes through the release-notes guard.
. (Join-Path $PSScriptRoot 'NotesTypographyGuard.ps1')

$script:ReleaseBranch = 'master'
$script:ReleaseRemote = 'origin'
$script:ReleaseWorkflow = 'ci.yml'
$script:ReleaseCiEvent = 'push'
# How many dirty entries a failure message lists before it summarises the rest.
$script:ReleasePreflightListedEntries = 10
# A CI run of this repository takes about 25 minutes; poll every 30 s for at most 40 min.
$script:CiPollIntervalSeconds = 30
$script:CiMaxWaitSeconds = 2400

function Invoke-NativeCapture {
    <#
    .SYNOPSIS
        Runs a native command with stderr folded in, never throwing on stderr output.
    #>
    param(
        [Parameter(Mandatory = $true)] [string]$FilePath,
        [string[]]$ArgumentList = @()
    )

    $prevEAP = $ErrorActionPreference
    $prevPrompt = $env:GIT_TERMINAL_PROMPT
    $ErrorActionPreference = 'Continue'
    $env:GIT_TERMINAL_PROMPT = '0'
    try {
        $lines = @(& $FilePath @ArgumentList 2>&1 | ForEach-Object { "$_" })
        $exitCode = $LASTEXITCODE
    } catch {
        $lines = @("$_")
        $exitCode = -1
    } finally {
        $ErrorActionPreference = $prevEAP
        if ($null -eq $prevPrompt) {
            Remove-Item Env:\GIT_TERMINAL_PROMPT -ErrorAction SilentlyContinue
        } else {
            $env:GIT_TERMINAL_PROMPT = $prevPrompt
        }
    }
    return [pscustomobject]@{ ExitCode = $exitCode; Lines = $lines }
}

function Get-CiRunState {
    <#
    .SYNOPSIS
        Queries the latest push run of the workflow for one SHA and names its state:
        Success, InProgress, NoRun, Failed or QueryFailed, with a message.
    #>
    param(
        [Parameter(Mandatory = $true)] [scriptblock]$Gh,
        [Parameter(Mandatory = $true)] [string]$Sha,
        [Parameter(Mandatory = $true)] [string]$Workflow,
        [Parameter(Mandatory = $true)] [string]$EventName,
        [Parameter(Mandatory = $true)] [scriptblock]$Describe
    )

    $state = {
        param($Name, $Message)
        return [pscustomobject]@{ State = $Name; Message = $Message }
    }

    $runs = & $Gh @('run', 'list', '--workflow', $Workflow, '--event', $EventName, '--commit', $Sha,
        '--limit', '1', '--json', 'status,conclusion,headSha,url')
    if ($runs.ExitCode -ne 0) {
        return (& $state 'QueryFailed' "gh run list failed ($(& $Describe $runs)).")
    }

    $text = ((@($runs.Lines)) -join "`n").Trim()
    $parsed = $null
    $isJson = -not [string]::IsNullOrWhiteSpace($text)
    if ($isJson) {
        try { $parsed = ConvertFrom-Json -InputObject $text } catch { $isJson = $false }
    }
    if (-not $isJson) {
        return (& $state 'QueryFailed' "gh run list returned output that is not JSON ($(& $Describe $runs)).")
    }

    # PowerShell 7 enumerates a JSON array, 5.1 returns it whole; piping flattens both,
    # and an empty array becomes an empty list either way. A run of another commit is
    # not this commit's run, whatever the filter was supposed to return.
    $matching = @($parsed | Where-Object { $null -ne $_ -and [string]$_.headSha -eq $Sha })
    if ($matching.Count -eq 0) {
        return (& $state 'NoRun' "No $Workflow $EventName run found for $Sha. Push master and wait for CI to start, then retry.")
    }

    $latest = $matching[0]
    if ([string]$latest.status -ne 'completed') {
        return (& $state 'InProgress' "The $Workflow $EventName run for $Sha is still '$($latest.status)': $($latest.url)")
    }
    if ([string]$latest.conclusion -ne 'success') {
        return (& $state 'Failed' "The $Workflow $EventName run for $Sha concluded '$($latest.conclusion)', not success: $($latest.url)")
    }
    return (& $state 'Success' "CI green for $Sha")
}

function Invoke-ReleasePreflight {
    <#
    .SYNOPSIS
        Runs the release preflight.
    .OUTPUTS
        An object with Passed (bool), HeadSha (or $null), CiState and Failures (messages).
    #>
    [CmdletBinding()]
    param(
        [scriptblock]$Git = { param([string[]]$GitArgs) Invoke-NativeCapture -FilePath 'git' -ArgumentList $GitArgs },
        [scriptblock]$Gh = { param([string[]]$GhArgs) Invoke-NativeCapture -FilePath 'gh' -ArgumentList $GhArgs },
        [scriptblock]$Wait = { param([int]$Seconds) Start-Sleep -Seconds $Seconds },
        [switch]$WaitForCi,
        [int]$PollIntervalSeconds = $script:CiPollIntervalSeconds,
        [int]$MaxWaitSeconds = $script:CiMaxWaitSeconds,
        [string]$Branch = $script:ReleaseBranch,
        [string]$Remote = $script:ReleaseRemote,
        [string]$Workflow = $script:ReleaseWorkflow,
        [string]$EventName = $script:ReleaseCiEvent
    )

    $failures = New-Object System.Collections.Generic.List[string]
    $describe = {
        param($Result)
        $text = (@($Result.Lines) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) -join ' / '
        if ([string]::IsNullOrWhiteSpace($text)) { "exit code $($Result.ExitCode)" } else { "exit code $($Result.ExitCode): $text" }
    }

    # 1. Whole tree clean.
    $status = & $Git @('status', '--porcelain')
    if ($status.ExitCode -ne 0) {
        $failures.Add("git status failed ($(& $describe $status)).")
    } else {
        $dirty = @(@($status.Lines) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($dirty.Count -gt 0) {
            $listed = @($dirty | Select-Object -First $script:ReleasePreflightListedEntries) -join '; '
            $more = if ($dirty.Count -gt $script:ReleasePreflightListedEntries) { " and $($dirty.Count - $script:ReleasePreflightListedEntries) more" } else { '' }
            $failures.Add("The working tree is not clean ($($dirty.Count) entries: $listed$more). A release ships what was committed and verified, nothing else.")
        }
    }

    # 2. On the release branch.
    $branchResult = & $Git @('rev-parse', '--abbrev-ref', 'HEAD')
    $currentBranch = (@($branchResult.Lines) | Select-Object -First 1)
    if ($branchResult.ExitCode -ne 0) {
        $failures.Add("Cannot read the current branch ($(& $describe $branchResult)).")
    } elseif ([string]$currentBranch -ne $Branch) {
        $failures.Add("The current branch is '$currentBranch', not '$Branch'.")
    }

    # 3. In step with the remote, fetched first so the comparison is with origin as it is now.
    $headSha = $null
    $fetch = & $Git @('fetch', $Remote, $Branch)
    if ($fetch.ExitCode -ne 0) {
        $failures.Add("git fetch $Remote $Branch failed ($(& $describe $fetch)).")
    }
    $head = & $Git @('rev-parse', 'HEAD')
    if ($head.ExitCode -ne 0) {
        $failures.Add("Cannot read HEAD ($(& $describe $head)).")
    } else {
        $headSha = ([string](@($head.Lines) | Select-Object -First 1)).Trim()
    }
    if ($fetch.ExitCode -eq 0) {
        $remoteRef = "refs/remotes/$Remote/$Branch"
        $remoteHead = & $Git @('rev-parse', $remoteRef)
        if ($remoteHead.ExitCode -ne 0) {
            $failures.Add("Cannot read $remoteRef ($(& $describe $remoteHead)).")
        } elseif ($null -ne $headSha) {
            $remoteSha = ([string](@($remoteHead.Lines) | Select-Object -First 1)).Trim()
            if ($remoteSha -ne $headSha) {
                $failures.Add("HEAD $headSha is not $Remote/$Branch $remoteSha. Push or pull until they match.")
            }
        }
    }

    # 4. CI green on that exact commit, waiting a bounded time for a run in progress.
    $ciState = 'NotChecked'
    if ($null -ne $headSha) {
        $ci = Get-CiRunState -Gh $Gh -Sha $headSha -Workflow $Workflow -EventName $EventName -Describe $describe
        $waited = 0
        while ($WaitForCi -and $ci.State -eq 'InProgress' -and $waited -lt $MaxWaitSeconds) {
            Write-Host "[preflight] $($ci.Message); waiting ($waited/$MaxWaitSeconds s)" -ForegroundColor DarkGray
            & $Wait $PollIntervalSeconds
            $waited += $PollIntervalSeconds
            $ci = Get-CiRunState -Gh $Gh -Sha $headSha -Workflow $Workflow -EventName $EventName -Describe $describe
        }
        $ciState = $ci.State
        if ($ci.State -eq 'InProgress' -and $WaitForCi) {
            $failures.Add("$($ci.Message) Still running after $MaxWaitSeconds s.")
        } elseif ($ci.State -ne 'Success') {
            $failures.Add($ci.Message)
        }
    }

    # What Get-ReleaseTreeDrift compares with just before the release commit. $null means
    # it could not be read, which is already one of the failures above.
    $recordedBranch = if ($branchResult.ExitCode -eq 0) { [string]$currentBranch } else { $null }
    $recordedStatus = if ($status.ExitCode -eq 0) { ,@($dirty) } else { $null }

    return [pscustomobject]@{
        Passed      = ($failures.Count -eq 0)
        HeadSha     = $headSha
        Branch      = $recordedBranch
        StatusLines = $recordedStatus
        CiState     = $ciState
        Failures    = $failures.ToArray()
    }
}

function Get-ReleaseTreeDrift {
    <#
    .SYNOPSIS
        What changed in HEAD, the branch or the working tree since the preflight read them.
    .DESCRIPTION
        The release build takes a long time, and dotnet publish reads the working tree as it
        stands. A commit, an edit, a staged file or a branch switch made meanwhile puts code
        CI never saw into the binaries, or an unrelated file into the release commit. The
        comparison is with the preflight's own reading, not with a clean master, so a state
        accepted by -AcceptCiFailure does not stop the publish at its end. The application
        project is left out: the version bump changes it.
    .OUTPUTS
        One message per difference; nothing when the tree is as it was.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)] $Preflight,
        [Parameter(Mandatory = $true)] [string]$ExcludePath,
        [scriptblock]$Git = { param([string[]]$GitArgs) Invoke-NativeCapture -FilePath 'git' -ArgumentList $GitArgs }
    )

    # A porcelain line is two state letters, a space, then the path.
    $pathOffset = 3
    $others = {
        param($Lines)
        @(@($Lines) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and $_.Substring($pathOffset) -cne $ExcludePath })
    }

    if ($null -ne $Preflight.HeadSha) {
        $head = & $Git @('rev-parse', 'HEAD')
        $headSha = ([string](@($head.Lines) | Select-Object -First 1)).Trim()
        if ($head.ExitCode -ne 0) {
            "Cannot read HEAD again (exit code $($head.ExitCode))."
        } elseif ($headSha -ne $Preflight.HeadSha) {
            "HEAD moved during the build, from $($Preflight.HeadSha) to $headSha."
        }
    }

    if ($null -ne $Preflight.Branch) {
        $branch = & $Git @('rev-parse', '--abbrev-ref', 'HEAD')
        $current = [string](@($branch.Lines) | Select-Object -First 1)
        if ($branch.ExitCode -ne 0) {
            "Cannot read the current branch again (exit code $($branch.ExitCode))."
        } elseif ($current -cne $Preflight.Branch) {
            "The branch changed during the build, from '$($Preflight.Branch)' to '$current'."
        }
    }

    if ($null -ne $Preflight.StatusLines) {
        $status = & $Git @('status', '--porcelain')
        if ($status.ExitCode -ne 0) {
            "Cannot read the working tree again (git status exit code $($status.ExitCode))."
        } else {
            $before = @(& $others $Preflight.StatusLines)
            $after = @(& $others $status.Lines)
            $appeared = @($after | Where-Object { $before -cnotcontains $_ })
            $gone = @($before | Where-Object { $after -cnotcontains $_ })
            if ($appeared.Count -gt 0) {
                "The working tree changed during the build; new entries: $($appeared -join '; ')."
            }
            if ($gone.Count -gt 0) {
                "The working tree changed during the build; entries gone: $($gone -join '; ')."
            }
        }
    }
}

function Resolve-ExistingRelease {
    <#
    .SYNOPSIS
        What a publish may do with the release and the tag its version already has.
    .DESCRIPTION
        Uploading over an existing release leaves its tag where it is, and `gh release create`
        ignores --target when the tag exists. Both would offer binaries that the tag and the
        source archive do not show, and users who already updated would never receive them,
        since their version is equal. So a tag, or a draft's target, that is not the commit
        this run built refuses the publish. A retry of the same commit passes.
    .OUTPUTS
        An object with Decision (Create, Update or Abort), EditArgs for `gh release edit`
        and Messages.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)] [string]$BuildNumber,
        [Parameter(Mandatory = $true)] [string]$ReleaseSha,
        [scriptblock]$Git = { param([string[]]$GitArgs) Invoke-NativeCapture -FilePath 'git' -ArgumentList $GitArgs },
        [scriptblock]$Gh = { param([string[]]$GhArgs) Invoke-NativeCapture -FilePath 'gh' -ArgumentList $GhArgs }
    )

    $outcome = {
        param($Decision, [string[]]$EditArgs, [string[]]$Messages)
        return [pscustomobject]@{ Decision = $Decision; EditArgs = @($EditArgs); Messages = @($Messages) }
    }
    $tag = "v$BuildNumber"
    $tagRef = "refs/tags/$tag"

    $view = & $Gh @('release', 'view', $tag, '--json', 'isDraft,targetCommitish')
    $release = $null
    if ($view.ExitCode -eq 0) {
        try { $release = ConvertFrom-Json -InputObject ((@($view.Lines)) -join "`n") } catch {
            return (& $outcome 'Abort' @() @("gh release view $tag returned output that is not JSON."))
        }
    }

    $remote = & $Git @('ls-remote', '--tags', $script:ReleaseRemote, $tagRef, "$tagRef^{}")
    if ($remote.ExitCode -ne 0) {
        return (& $outcome 'Abort' @() @("Cannot read the tag $tag on $($script:ReleaseRemote) (exit code $($remote.ExitCode))."))
    }
    # An annotated tag lists its own object and, peeled, the commit it names.
    $tagSha = $null
    foreach ($line in @($remote.Lines)) {
        $fields = ([string]$line) -split "`t"
        if ($fields.Count -ne 2) { continue }
        if ($fields[1] -ceq "$tagRef^{}") { $tagSha = $fields[0]; break }
        if ($fields[1] -ceq $tagRef) { $tagSha = $fields[0] }
    }

    $useNext = 'Use the next version number.'
    if ($null -ne $tagSha -and $tagSha -ne $ReleaseSha) {
        return (& $outcome 'Abort' @() @("The tag $tag names commit $tagSha, not $ReleaseSha that this run built. $useNext"))
    }
    if ($null -eq $release) {
        return (& $outcome 'Create' @() @())
    }
    # A draft has no tag yet: publishing it creates the tag on its target.
    if ($null -eq $tagSha -and [string]$release.targetCommitish -ne $ReleaseSha) {
        return (& $outcome 'Abort' @() @("The release $tag targets '$($release.targetCommitish)', not $ReleaseSha that this run built. $useNext"))
    }
    $editArgs = @()
    if ($release.isDraft) { $editArgs = @('--draft=false') }
    return (& $outcome 'Update' $editArgs @())
}

function Get-ReleaseGateReasonViolations {
    <#
    .SYNOPSIS
        The typography violations of an -AcceptCiFailure reason, found by the release-notes
        guard (scripts/NotesTypographyGuard.ps1) itself rather than a copy of its rule.
    .DESCRIPTION
        The guard reads a file, so the reason is written to a temporary one, as UTF-8
        without a byte-order mark, and removed afterwards.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)] [string]$Reason
    )

    $path = Join-Path ([System.IO.Path]::GetTempPath()) ("heimdall-gate-reason-" + [Guid]::NewGuid().ToString('N') + '.md')
    try {
        [System.IO.File]::WriteAllText($path, $Reason, [System.Text.UTF8Encoding]::new($false))
        return @(Get-NotesTypographyViolations -Path $path)
    } finally {
        Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
    }
}

function Resolve-ReleaseGateOutcome {
    <#
    .SYNOPSIS
        Decides what the release gates' findings do to the run.
    .OUTPUTS
        An object with Decision (Pass, Warn, Abort or Overridden) and Messages.
        Pass: no finding. Warn: findings on a run that does not publish. Abort: findings
        on a publish, or an override given without a reason. Overridden: findings on any
        run, accepted by -AcceptCiFailure with a reason that goes into the release notes.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)] [AllowEmptyCollection()] [string[]]$Failures,
        [Parameter(Mandatory = $true)] [bool]$Fatal,
        # $null when the override was not passed at all.
        [AllowNull()] [AllowEmptyString()] [string]$AcceptCiFailure
    )

    $outcome = {
        param($Decision, [string[]]$Messages)
        return [pscustomobject]@{ Decision = $Decision; Messages = @($Messages) }
    }

    $overrideGiven = $PSBoundParameters.ContainsKey('AcceptCiFailure') -and $null -ne $AcceptCiFailure
    if ($overrideGiven -and [string]::IsNullOrWhiteSpace($AcceptCiFailure)) {
        return (& $outcome 'Abort' @('-AcceptCiFailure needs the reason, in words: it is written into the release notes.'))
    }
    if ($overrideGiven) {
        # The reason is published in the release notes, so it passes the same guard as
        # the hand-written notes file, and is refused here, before any commit or tag.
        $violations = @(Get-ReleaseGateReasonViolations -Reason $AcceptCiFailure)
        if ($violations.Count -gt 0) {
            $listed = @($violations | ForEach-Object { "column $($_.Column) '$($_.Char)' $($_.CodePoint) ($($_.Name)) - $($_.Remedy)" })
            return (& $outcome 'Abort' (@('The -AcceptCiFailure reason contains characters the French AZERTY keyboard cannot type, and it is published in the release notes:') + $listed))
        }
    }
    if ($Failures.Count -eq 0) {
        return (& $outcome 'Pass' @())
    }
    if ($overrideGiven) {
        return (& $outcome 'Overridden' (@($Failures) + @("Overridden by -AcceptCiFailure: $AcceptCiFailure")))
    }
    if ($Fatal) {
        return (& $outcome 'Abort' (@($Failures) + @('Refusing to publish. Fix the findings, or pass -AcceptCiFailure "<reason>" to publish anyway with the reason in the release notes.')))
    }
    return (& $outcome 'Warn' (@($Failures) + @('A -Publish run would stop here.')))
}

function Get-ReleaseGateOverrideNotes {
    <#
    .SYNOPSIS
        The release-notes section that records an -AcceptCiFailure override.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)] [string]$Reason,
        [Parameter(Mandatory = $true)] [AllowEmptyCollection()] [string[]]$Failures
    )

    $section = "### Release gate override`n`n"
    $section += "This release was published although its release gates did not pass. Reason given: $($Reason.Trim())`n`n"
    foreach ($failure in $Failures) {
        $section += "- $failure`n"
    }
    return $section + "`n"
}

function Get-ReleaseCreateArgs {
    <#
    .SYNOPSIS
        The `gh release create` arguments, with the tag pinned to the release commit.
    .DESCRIPTION
        Without --target, GitHub creates a missing tag on the default branch as it stands
        when the call arrives, which is not necessarily the commit this run built.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)] [string]$BuildNumber,
        [Parameter(Mandatory = $true)] [AllowEmptyCollection()] [string[]]$Artifacts,
        [Parameter(Mandatory = $true)] [string]$NotesFile,
        [Parameter(Mandatory = $true)] [string]$TargetSha
    )

    if ([string]::IsNullOrWhiteSpace($TargetSha)) {
        throw 'A release needs the SHA of the commit it tags.'
    }

    return @('release', 'create', "v$BuildNumber") + $Artifacts + @('--title', "v$BuildNumber", '--notes-file', $NotesFile, '--target', $TargetSha)
}
