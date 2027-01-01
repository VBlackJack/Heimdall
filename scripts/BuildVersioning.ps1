<#
.SYNOPSIS
    Version stamping for Build.ps1: applies the computed build number to the
    application project, and decides whether that tracked file may be written.

.DESCRIPTION
    Dot-source this file to get Get-StampedAppProjectText, Update-AppProjectVersion,
    Get-VersionOverrideArgs, Test-LeavesProjectFileUntouched,
    ConvertTo-MsiProductVersion and ConvertTo-AssemblyVersion.

    Build.ps1 stamps two values into src/Heimdall.App/Heimdall.App.csproj:
    <Version>, the assembly version (see ConvertTo-AssemblyVersion), and
    <InformationalVersion>, the YYYY.MMDDxx build number the UI displays.

    On the real publish path that write is the point: it is what the release
    commit carries. On the dry-run path it was a side effect, and a compounding
    one. A mode documented as making no git changes left a tracked file modified,
    and the auto-increment in Build.ps1 reads <InformationalVersion> back out of
    that same file, so each dry run incremented the number the next one started
    from: two consecutive dry runs yielded two different build numbers.

    A dry run therefore skips the write and receives the same two values as
    MSBuild global properties instead (-p:Version, -p:InformationalVersion).
    Global properties outrank the project file, so the versions still reach the
    compiled assembly attributes and the dry run validates what the real run
    would ship, with no window during which this file is modified.

    That is a statement about this file, not about the working tree. A full
    Build.ps1 -Mode Release -DryRun on 2026-07-26 confirmed the project file is
    never written, and also showed the run rewriting nine tracked
    packages.lock.json files: dotnet publish restores for the win-x64 RID and
    RestorePackagesWithLockFile in Directory.Build.props makes that restore
    write the lock files back. That mutation is older than this module, occurs
    on the real publish path too, and is tracked separately.

    Measured 2026-07-26, with the project declaring 1.0.0725.1 / 2026.072501:
    building with -p:Version=1.0.9999.42 -p:InformationalVersion=9999.999942
    produced AssemblyFileVersion 1.0.9999.42 and AssemblyInformationalVersion
    9999.999942, neither of them the project file's value. That measurement is
    what chose this approach over writing the file and restoring it afterwards.

    Known and accepted consequence, also measured: an MSBuild global property
    flows into ProjectReference builds, so a dry run stamps the satellite
    assemblies (Heimdall.Core, TwinShell.Core, ...) with the app version, where
    a real run leaves them at their own default. The installers take their
    version from Build.ps1 variables and the app reads its own
    AssemblyInformationalVersion, but Windows Installer does compare file
    versions: a dry-run MSI stamps the satellite assemblies with a higher
    version than a real release does, so a dry-run MSI must be uninstalled
    before a real one is installed. The overrides are deliberately passed on
    the dry-run path only, leaving the real publish output unchanged.

.NOTES
    Copyright 2026 Julien Bombled
    Licensed under the Apache License, Version 2.0

    Kept compatible with Windows PowerShell 5.1: Build.ps1 is invoked through
    powershell.exe, so no PowerShell 7 only syntax here.
#>

function Get-StampedAppProjectText {
    <#
    .SYNOPSIS
        Returns the project file text with <Version> and <InformationalVersion>
        replaced. Pure transform: it reads nothing and writes nothing.
    .DESCRIPTION
        Kept separate from the write so the substitution can be tested without
        touching a file, and so there is exactly one place where the shape of
        the two elements is encoded.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [string]$Text,

        [Parameter(Mandatory = $true)]
        [string]$AssemblyVersion,

        [Parameter(Mandatory = $true)]
        [string]$InformationalVersion
    )

    $stamped = $Text -replace '<Version>[^<]+</Version>', "<Version>${AssemblyVersion}</Version>"
    if ($stamped -match '<InformationalVersion>') {
        $stamped = $stamped -replace '<InformationalVersion>[^<]+</InformationalVersion>', "<InformationalVersion>${InformationalVersion}</InformationalVersion>"
    } else {
        $stamped = $stamped -replace '</Version>', "</Version>`n    <InformationalVersion>${InformationalVersion}</InformationalVersion>"
    }
    return $stamped
}

function Update-AppProjectVersion {
    <#
    .SYNOPSIS
        Stamps the version into the application project file, unless -DryRun.
    .OUTPUTS
        $true when the file was written, $false when the write was skipped
        because -DryRun was passed. The caller uses that to phrase its progress
        line, and the test suite uses it to prove the skip is real.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [Parameter(Mandatory = $true)]
        [string]$AssemblyVersion,

        [Parameter(Mandatory = $true)]
        [string]$InformationalVersion,

        [switch]$DryRun
    )

    # The single guard this whole module exists to enforce. A dry run leaves the
    # tracked project file exactly as it found it; Get-VersionOverrideArgs below
    # supplies the same versions to MSBuild instead.
    if ($DryRun) {
        return $false
    }

    $text = Get-Content -LiteralPath $Path -Raw
    $stamped = Get-StampedAppProjectText -Text $text `
        -AssemblyVersion $AssemblyVersion `
        -InformationalVersion $InformationalVersion
    [System.IO.File]::WriteAllText($Path, $stamped, [System.Text.UTF8Encoding]::new($false))
    return $true
}

function Get-VersionOverrideArgs {
    <#
    .SYNOPSIS
        Returns the MSBuild arguments that carry the version when the project
        file was not written, and an empty array when it was.
    .DESCRIPTION
        The pairing with Update-AppProjectVersion is the invariant: exactly one
        of the two mechanisms supplies the version on any given run. Splat the
        result into dotnet build and dotnet publish.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$AssemblyVersion,

        [Parameter(Mandatory = $true)]
        [string]$InformationalVersion,

        [switch]$DryRun
    )

    if (-not $DryRun) {
        return @()
    }
    return @("-p:Version=$AssemblyVersion", "-p:InformationalVersion=$InformationalVersion")
}

function Test-LeavesProjectFileUntouched {
    <#
    .SYNOPSIS
        Decides whether a run must leave the tracked project file alone and carry
        the version through MSBuild global properties instead.
    .DESCRIPTION
        Only a real Release run writes the project file, because only a Release
        run can turn that write into the release commit. A Debug build used to
        write it too, which left a tracked file modified after every local build:
        the release preflight requires a clean working tree, so one Debug build
        before a release would have blocked it. Debug therefore behaves like a
        dry run here. Pass the result as -DryRun to Update-AppProjectVersion and
        Get-VersionOverrideArgs.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('Debug', 'Release')]
        [string]$Mode,

        [switch]$DryRun
    )

    return ($DryRun.IsPresent -or $Mode -ne 'Release')
}

# Windows Installer limits on ProductVersion: major and minor are bytes, build is a
# 16-bit word, and only these three fields are compared on upgrade.
$script:MsiMaxMajor = 255
$script:MsiMaxBuild = 65535
# The MSI major is the year minus this base, so it fits a byte until 2255.
$script:MsiYearBase = 2000
# The release sequence is two digits in the build number.
$script:BuildMaxSequence = 99
# The build field is DD * this factor + the release sequence, so the sequence
# never overflows into the day.
$script:MsiDayFactor = $script:BuildMaxSequence + 1

# The assembly version is <major>.<year - base>.<MMDD>.<sequence>. The field limit
# is the one the C# compiler accepts.
$script:AssemblyMajor = 1
$script:AssemblyBaseYear = 2026
$script:AssemblyMaxField = 65534

# Internal helper, not meant for callers: the one place that parses and validates a build number.
function ConvertFrom-BuildNumber {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$BuildNumber
    )

    if ($BuildNumber -notmatch '^(\d{4})\.(\d{2})(\d{2})(\d{2})$') {
        throw "Build number '$BuildNumber' is not in the YYYY.MMDDxx form."
    }

    $parts = [pscustomobject]@{
        Year     = [int]$Matches[1]
        Month    = [int]$Matches[2]
        Day      = [int]$Matches[3]
        Sequence = [int]$Matches[4]
    }

    if ($parts.Month -lt 1 -or $parts.Month -gt 12) {
        throw "Build number '$BuildNumber' has month $($parts.Month), outside 1..12."
    }
    if ($parts.Day -lt 1 -or $parts.Day -gt 31) {
        throw "Build number '$BuildNumber' has day $($parts.Day), outside 1..31."
    }
    if ($parts.Sequence -lt 1 -or $parts.Sequence -gt $script:BuildMaxSequence) {
        throw "Build number '$BuildNumber' has release sequence $($parts.Sequence), outside 1..$($script:BuildMaxSequence)."
    }

    return $parts
}

function ConvertTo-MsiProductVersion {
    <#
    .SYNOPSIS
        Derives the MSI ProductVersion from a YYYY.MMDDxx build number.
    .DESCRIPTION
        The MSI used to receive the assembly version 1.0.MMDD.xx. Windows Installer
        compares only the first three fields, so the year was invisible and the
        sequence ignored: the first build of 2027 (1.0.105.x) would compare older
        than any build from October 2026 and MajorUpgrade would refuse it, and two
        releases of the same day compared equal and installed side by side.

        The result is <yy>.<M>.<DD*100+xx>: 2026.102702 -> 26.10.2702. Every field
        is within the Windows Installer limits, the order of the triples is the
        order of the build numbers, and any value is above the legacy 1.0.x.y form
        so an upgrade from an older MSI still applies. The file versions inside the
        MSI are compared too: see ConvertTo-AssemblyVersion.
    .OUTPUTS
        The ProductVersion string. Throws on a build number it cannot map.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$BuildNumber
    )

    $parts = ConvertFrom-BuildNumber -BuildNumber $BuildNumber

    $major = $parts.Year - $script:MsiYearBase
    $build = $parts.Day * $script:MsiDayFactor + $parts.Sequence

    if ($major -lt 1 -or $major -gt $script:MsiMaxMajor) {
        throw "Build number '$BuildNumber' gives an MSI major version $major outside 1..$($script:MsiMaxMajor)."
    }
    if ($build -gt $script:MsiMaxBuild) {
        throw "Build number '$BuildNumber' gives an MSI build field $build above $($script:MsiMaxBuild)."
    }

    return "{0}.{1}.{2}" -f $major, $parts.Month, $build
}

function ConvertTo-AssemblyVersion {
    <#
    .SYNOPSIS
        Derives the assembly and file version from a YYYY.MMDDxx build number.
    .DESCRIPTION
        Windows Installer compares the file version of Heimdall.exe and
        Heimdall.dll: a component whose key file on disk has a strictly higher
        version is not installed. That is decided before MajorUpgrade removes the
        old product, so a file version that goes down leaves an upgraded machine
        without those two files. The former 1.0.<MMDD>.<xx> had no year and went
        down at every new year (1.0.1231.2 then 1.0.0101.1).

        The result is 1.<year - 2026>.<MMDD>.<xx>: 2026.123102 -> 1.0.1231.2,
        2027.010101 -> 1.1.0101.1. The order of the four fields is the order of
        the build numbers.
    .OUTPUTS
        The version string. Throws on a build number it cannot map.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$BuildNumber
    )

    $parts = ConvertFrom-BuildNumber -BuildNumber $BuildNumber
    $minor = $parts.Year - $script:AssemblyBaseYear

    if ($minor -lt 0 -or $minor -gt $script:AssemblyMaxField) {
        throw "Build number '$BuildNumber' has year $($parts.Year), but the assembly version counts years from $($script:AssemblyBaseYear) and cannot go below it."
    }

    return "{0}.{1}.{2:D2}{3:D2}.{4}" -f $script:AssemblyMajor, $minor, $parts.Month, $parts.Day, $parts.Sequence
}
