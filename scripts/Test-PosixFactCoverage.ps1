<#
.SYNOPSIS
    Tests the Posix fact coverage check (scripts/PosixFactCoverage.ps1).

.DESCRIPTION
    The Linux workflow is green only if this check is, so a version of it that
    accepts a skipped or absent fact would restore the blind spot the workflow
    exists to remove. Every case runs over a throwaway source tree and TRX file.

    Exits non-zero if any expectation fails.

.NOTES
    Copyright 2026 Julien Bombled
    Licensed under the Apache License, Version 2.0

    Run with:  pwsh -NoProfile -File scripts/Test-PosixFactCoverage.ps1
#>
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'PosixFactCoverage.ps1')

$failures = 0

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if ($Condition) {
        Write-Host "PASS: $Message" -ForegroundColor Green
    } else {
        Write-Host "FAIL: $Message" -ForegroundColor Red
        $script:failures++
    }
}

function Write-FixtureTrx {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [System.Collections.IDictionary] $Outcomes
    )

    $rows = foreach ($name in $Outcomes.Keys) {
        "    <UnitTestResult testName=`"$name`" outcome=`"$($Outcomes[$name])`" />"
    }
    $xml = @(
        '<?xml version="1.0" encoding="utf-8"?>'
        '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">'
        '  <Results>'
        $rows
        '  </Results>'
        '</TestRun>'
    ) -join "`n"
    Set-Content -LiteralPath $Path -Value $xml -Encoding utf8
}

$root = Join-Path ([System.IO.Path]::GetTempPath()) ('heimdall-posixfacts-' + [System.Guid]::NewGuid().ToString('N'))
$sources = Join-Path $root 'tests'
$null = New-Item -ItemType Directory -Path $sources -Force
$trx = Join-Path $root 'run.trx'

try {
    Set-Content -LiteralPath (Join-Path $sources 'Sample.cs') -Encoding utf8 -Value @'
namespace Sample.Tests;

public sealed class LinkRunTests
{
    [PosixLinkFact]
    public async Task Link_IsRefused() { }

    // A trait between the fact and the method must not hide it.
    [PosixModeFact]
    [Trait("Category", "Sample")]
    public void Mode_IsKept() { }

    [PosixShellFact]
    public void Shell_Answers() { }

    [DockerSudoFact]
    public void Container_Answers() { }
}

public sealed class PosixLinkFactAttribute()
    : PosixProbeFactAttribute("ln", "No links.");

public sealed class PosixModeFactAttribute() : PosixProbeFactAttribute("chmod", "No modes.");
'@

    $link = 'Sample.Tests.LinkRunTests.Link_IsRefused'
    $mode = 'Sample.Tests.LinkRunTests.Mode_IsKept'
    $docker = 'Sample.Tests.LinkRunTests.Container_Answers'

    $facts = @(Get-PosixFactName -SourceRoot $sources)
    Assert-True (($facts | Sort-Object) -join ',' -eq "$link,$mode") 'the facts behind a probe attribute are found, and no other'

    Write-FixtureTrx -Path $trx -Outcomes ([ordered]@{ $link = 'Passed'; $mode = 'Passed'; $docker = 'NotExecuted' })
    $problems = @(Test-PosixFactCoverage -TrxPath $trx -SourceRoot $sources -MinimumExecuted 2)
    Assert-True ($problems.Count -eq 0) 'every Posix fact ran and only a Docker fact was skipped'

    Write-FixtureTrx -Path $trx -Outcomes ([ordered]@{ $link = 'Passed'; $mode = 'NotExecuted' })
    $problems = @(Test-PosixFactCoverage -TrxPath $trx -SourceRoot $sources -MinimumExecuted 1)
    Assert-True (($problems -join "`n") -match 'Mode_IsKept') 'a skipped Posix fact is a problem'

    Write-FixtureTrx -Path $trx -Outcomes ([ordered]@{ $link = 'Passed' })
    $problems = @(Test-PosixFactCoverage -TrxPath $trx -SourceRoot $sources -MinimumExecuted 1)
    Assert-True (($problems -join "`n") -match 'Mode_IsKept') 'a Posix fact absent from the results is a problem'

    Write-FixtureTrx -Path $trx -Outcomes ([ordered]@{ $link = 'Passed'; $mode = 'Failed' })
    $problems = @(Test-PosixFactCoverage -TrxPath $trx -SourceRoot $sources -MinimumExecuted 3)
    Assert-True (($problems -join "`n") -match '2 Posix facts ran, fewer than 3') 'fewer executed facts than the floor is a problem'

    $problems = @(Test-PosixFactCoverage -TrxPath (Join-Path $root 'none.trx') -SourceRoot $sources -MinimumExecuted 1)
    Assert-True ($problems.Count -gt 0) 'a missing results file is a problem'

    $repositoryFacts = @(Get-PosixFactName -SourceRoot (Join-Path $PSScriptRoot '..' 'tests' 'Heimdall.Sftp.Tests'))
    Assert-True ($repositoryFacts.Count -ge $MinimumExecutedPosixFacts) `
        "the repository holds $($repositoryFacts.Count) Posix facts, at least the floor of $MinimumExecutedPosixFacts"
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) {
    Write-Host "FAILED: $failures expectation(s)" -ForegroundColor Red
    exit 1
}

Write-Host 'PASSED: the Posix fact coverage check refuses what did not run.' -ForegroundColor Green
exit 0
