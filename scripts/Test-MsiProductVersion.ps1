<#
.SYNOPSIS
    Tests the two versions derived from the build number: the MSI ProductVersion
    (ConvertTo-MsiProductVersion) and the assembly/file version
    (ConvertTo-AssemblyVersion), both in scripts/BuildVersioning.ps1.

.DESCRIPTION
    Windows Installer compares the first three fields of ProductVersion and caps
    them (255, 255, 65535). The MSI used to receive 1.0.MMDD.xx: the year was not
    in it, so the first 2027 build would compare older than an October 2026 one,
    and the sequence sat in the ignored fourth field, so two releases of one day
    compared equal.

      1. A sequence of build numbers across a day, a month and a year  -> strictly
                                                                        increasing.
      2. Every value against the legacy 1.0.1231.99 form               -> above it, so
                                                                        an older MSI
                                                                        is upgraded.
      3. Every field                                                   -> within the
                                                                        MSI limits.
      4. A malformed build number                                      -> throws.
      5. Build.ps1 passes the derived value to WiX                     -> the function
                                                                        is wired in,
                                                                        not merely
                                                                        correct.
      6. The assembly version, over all four fields                    -> strictly
                                                                        increasing,
                                                                        within 0..65534,
                                                                        bad numbers
                                                                        refused, and
                                                                        wired into
                                                                        Build.ps1.

    Windows Installer also compares the file version of Heimdall.exe and Heimdall.dll
    and does not install a component over a strictly higher one, so that version must
    never go down from one release to the next, not even across a new year.

    Exits non-zero if any expectation fails.

.NOTES
    Copyright 2026 Julien Bombled
    Licensed under the Apache License, Version 2.0

    Run on Windows with:  pwsh -NoProfile -File scripts\Test-MsiProductVersion.ps1
#>
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildVersioning.ps1')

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

# Windows Installer compares the three fields numerically, left to right.
function Compare-MsiVersion {
    param([string]$Left, [string]$Right)
    $l = @($Left.Split('.') | Select-Object -First 3 | ForEach-Object { [int]$_ })
    $r = @($Right.Split('.') | Select-Object -First 3 | ForEach-Object { [int]$_ })
    for ($i = 0; $i -lt 3; $i++) {
        if ($l[$i] -ne $r[$i]) { return [Math]::Sign($l[$i] - $r[$i]) }
    }
    return 0
}

# 1. Same day, next day, end of year, next year.
$ordered = @('2026.102701', '2026.102702', '2026.102801', '2026.123101', '2027.010501')
$versions = @($ordered | ForEach-Object { ConvertTo-MsiProductVersion -BuildNumber $_ })
for ($i = 0; $i -lt $ordered.Count; $i++) {
    Write-Host ("      {0} -> {1}" -f $ordered[$i], $versions[$i]) -ForegroundColor DarkGray
}
Assert-True ($versions[1] -eq '26.10.2702') "v2026.102702 maps to 26.10.2702 (got $($versions[1]))"
for ($i = 1; $i -lt $versions.Count; $i++) {
    Assert-True ((Compare-MsiVersion $versions[$i] $versions[$i - 1]) -gt 0) `
        "$($ordered[$i]) ($($versions[$i])) is newer than $($ordered[$i - 1]) ($($versions[$i - 1]))"
}

# 2. Above the legacy form every shipped MSI carries.
$legacy = '1.0.1231.99'
foreach ($v in $versions) {
    Assert-True ((Compare-MsiVersion $v $legacy) -gt 0) "$v is newer than the legacy $legacy"
}

# 3. Each field within the MSI limits, at the extremes the build number allows.
$limits = @(255, 255, 65535)
foreach ($buildNumber in ($ordered + @('2026.010101', '2026.123199', '2255.123199'))) {
    $fields = @((ConvertTo-MsiProductVersion -BuildNumber $buildNumber).Split('.') | ForEach-Object { [int]$_ })
    $inRange = $fields.Count -eq 3
    for ($i = 0; $i -lt $fields.Count; $i++) {
        if ($fields[$i] -lt 0 -or $fields[$i] -gt $limits[$i]) { $inRange = $false }
    }
    Assert-True $inRange "$buildNumber gives three fields within 255.255.65535 ($($fields -join '.'))"
}

# 4. Refusals. The sequence must stay within 1..99, or it would spill into the day
# (DD*100+seq): day 27 seq 100 would read as day 28 seq 0.
Assert-True ($script:MsiDayFactor -eq 100) "the day factor leaves room for a two-digit sequence ($script:MsiDayFactor)"
$maxSeq = ConvertTo-MsiProductVersion -BuildNumber '2026.102799'
Assert-True ($maxSeq -eq '26.10.2799') "sequence 99 is the last one that fits ($maxSeq)"
foreach ($bad in @('2026.1027', '1.0.1027.2', '2026.132701', '2026.100001', '2256.010101', '2026.102700', '2026.1027100')) {
    $threw = $false
    try { $null = ConvertTo-MsiProductVersion -BuildNumber $bad } catch { $threw = $true }
    Assert-True $threw "'$bad' is refused"
}

# 5. Wired into Build.ps1: WiX receives the derived value, not the assembly version.
$buildScript = Join-Path (Split-Path -Parent $PSScriptRoot) 'Build.ps1'
$buildLines = @(Get-Content -LiteralPath $buildScript)
$wixVersionLines = @($buildLines | Where-Object { $_ -match '"AppVersion=\$' })
Assert-True ($wixVersionLines.Count -eq 1) "Build.ps1 passes AppVersion to WiX once ($($wixVersionLines.Count) site(s))"
Assert-True (@($wixVersionLines | Where-Object { $_ -match 'AppVersion=\$msiVersion' }).Count -eq 1) `
    'the WiX AppVersion is the derived MSI version'
Assert-True (@($buildLines | Where-Object { $_ -match '\$msiVersion\s*=\s*ConvertTo-MsiProductVersion' }).Count -eq 1) `
    'Build.ps1 derives the MSI version through ConvertTo-MsiProductVersion'

# 6. Assembly/file version. Windows Installer compares the file versions of Heimdall.exe
# and Heimdall.dll over all four fields, so Compare-MsiVersion (three) is not used here.
$assemblyOrdered = @('2026.102701', '2026.102702', '2026.102801', '2026.123102', '2026.123199',
    '2027.010101', '2027.010102', '2027.123199', '2028.010101')
$assemblyVersions = @($assemblyOrdered | ForEach-Object { ConvertTo-AssemblyVersion -BuildNumber $_ })
for ($i = 0; $i -lt $assemblyOrdered.Count; $i++) {
    Write-Host ("      {0} -> {1}" -f $assemblyOrdered[$i], $assemblyVersions[$i]) -ForegroundColor DarkGray
}
for ($i = 1; $i -lt $assemblyVersions.Count; $i++) {
    Assert-True ([version]$assemblyVersions[$i] -gt [version]$assemblyVersions[$i - 1]) `
        "file version of $($assemblyOrdered[$i]) ($($assemblyVersions[$i])) is above $($assemblyOrdered[$i - 1]) ($($assemblyVersions[$i - 1]))"
}
$examples = [ordered]@{
    '2026.123102' = '1.0.1231.2'
    '2027.010101' = '1.1.0101.1'
    '2028.010101' = '1.2.0101.1'
}
foreach ($buildNumber in $examples.Keys) {
    $actual = ConvertTo-AssemblyVersion -BuildNumber $buildNumber
    Assert-True ($actual -eq $examples[$buildNumber]) "v$buildNumber gives file version $($examples[$buildNumber]) (got $actual)"
}
foreach ($buildNumber in ($assemblyOrdered + @('2026.010101', '9999.123199'))) {
    $fields = @((ConvertTo-AssemblyVersion -BuildNumber $buildNumber).Split('.') | ForEach-Object { [int]$_ })
    $inRange = $fields.Count -eq 4
    foreach ($field in $fields) {
        if ($field -lt 0 -or $field -gt 65534) { $inRange = $false }
    }
    Assert-True $inRange "$buildNumber gives four fields within 0..65534 ($($fields -join '.'))"
}
# The message must name the build number: a missing function would throw too.
foreach ($bad in @('2026.1027', '1.0.1027.2', '2025.123101', '2026.132701', '2026.100001', '2026.102700', '2026.1027100')) {
    $message = ''
    try { $null = ConvertTo-AssemblyVersion -BuildNumber $bad } catch { $message = $_.Exception.Message }
    Assert-True ($message.Contains("'$bad'")) "file version: '$bad' is refused ($message)"
}

Assert-True (@($buildLines | Where-Object { $_ -match '\$assemblyVer\s*=\s*ConvertTo-AssemblyVersion -BuildNumber \$buildNumber' }).Count -eq 1) `
    'Build.ps1 derives the assembly version through ConvertTo-AssemblyVersion'
Assert-True (@($buildLines | Where-Object { $_ -match '\$assemblyVer\s*=' }).Count -eq 1) `
    'Build.ps1 assigns the assembly version once'
Assert-True (@($buildLines | Where-Object { $_ -match '=\s*"1\.0\.\$' }).Count -eq 0) `
    'Build.ps1 has no literal "1.0.$..." version assignment left'

if ($failures -gt 0) {
    Write-Host "FAILED: $failures expectation(s)" -ForegroundColor Red
    exit 1
}

Write-Host 'PASSED: the MSI ProductVersion and the assembly version carry the year and the sequence, in order and within limits.' -ForegroundColor Green
exit 0
