<#
.SYNOPSIS
    Fails when a fact that needs a real POSIX host did not run.

.DESCRIPTION
    The facts behind a PosixProbeFactAttribute prove what the root scripts do with
    links, modes and ACLs. Where the probe fails they are skipped, which leaves a
    run green. This reads the TRX of a run made on a host that has all of it and
    reports every such fact that was skipped or is absent, and a count of executed
    facts below the floor. Skips of any other kind (Docker) are not its concern.

    Dot-source it for the functions, or run it:
        pwsh -File scripts/PosixFactCoverage.ps1 -TrxPath run.trx -SourceRoot tests/Heimdall.Sftp.Tests

.NOTES
    Copyright 2026 Julien Bombled
    Licensed under the Apache License, Version 2.0
#>
param(
    [string] $TrxPath,
    [string] $SourceRoot
)

# The facts the Linux run must execute. Raise it with new facts; lowering it is a decision.
$MinimumExecutedPosixFacts = 53

function Get-PosixFactName {
    <#
    .SYNOPSIS
        The full names of the test methods that carry a Posix probe attribute.
    #>
    param([Parameter(Mandatory)] [string] $SourceRoot)

    $files = @(Get-ChildItem -LiteralPath $SourceRoot -Filter '*.cs' -Recurse -File |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
    $attributes = @(foreach ($file in $files) {
        $text = Get-Content -LiteralPath $file.FullName -Raw
        [regex]::Matches($text, 'class\s+(\w+)Attribute\s*\(\s*\)\s*:\s*PosixProbeFactAttribute') |
            ForEach-Object { $_.Groups[1].Value }
    })
    if ($attributes.Count -eq 0) {
        return
    }

    $marker = '^\s*\[(?:' + ($attributes -join '|') + ')\]\s*$'
    foreach ($file in $files) {
        $namespace = ''
        $class = ''
        $pending = $false
        foreach ($line in Get-Content -LiteralPath $file.FullName) {
            if ($line -match '^namespace\s+([\w.]+)') {
                $namespace = $Matches[1]
            } elseif ($line -match '^(?:public|internal)[\w\s]*\bclass\s+(\w+)') {
                $class = $Matches[1]
            } elseif ($line -match $marker) {
                $pending = $true
            } elseif ($pending -and $line -match '^\s*public\s.*?\b(\w+)\s*\(') {
                "$namespace.$class.$($Matches[1])"
                $pending = $false
            }
        }
    }
}

function Test-PosixFactCoverage {
    <#
    .SYNOPSIS
        One sentence per problem; nothing when every Posix fact ran.
    #>
    param(
        [Parameter(Mandatory)] [string] $TrxPath,
        [Parameter(Mandatory)] [string] $SourceRoot,
        [int] $MinimumExecuted = $MinimumExecutedPosixFacts
    )

    $facts = @(Get-PosixFactName -SourceRoot $SourceRoot)
    if ($facts.Count -eq 0) {
        "No Posix fact was found under $SourceRoot."
        return
    }
    if (-not (Test-Path -LiteralPath $TrxPath)) {
        "No results file at $TrxPath."
        return
    }

    [xml] $trx = Get-Content -LiteralPath $TrxPath -Raw
    $outcomes = @{}
    foreach ($result in $trx.SelectNodes("//*[local-name()='UnitTestResult']")) {
        $outcomes[$result.GetAttribute('testName')] = $result.GetAttribute('outcome')
    }

    $executed = 0
    foreach ($fact in $facts) {
        if (-not $outcomes.ContainsKey($fact)) {
            "Absent from the results: $fact"
        } elseif ($outcomes[$fact] -eq 'NotExecuted') {
            "Skipped: $fact"
        } else {
            $executed++
        }
    }
    if ($executed -lt $MinimumExecuted) {
        "$executed Posix facts ran, fewer than $MinimumExecuted."
    }
}

if ($TrxPath -and $SourceRoot) {
    $problems = @(Test-PosixFactCoverage -TrxPath $TrxPath -SourceRoot $SourceRoot)
    if ($problems.Count -gt 0) {
        $problems | ForEach-Object { Write-Host $_ -ForegroundColor Red }
        exit 1
    }
    Write-Host 'Every Posix fact ran.' -ForegroundColor Green
    exit 0
}
