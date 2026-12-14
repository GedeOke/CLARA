param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("add", "update", "hotfix", "major")]
    [string]$Type,

    [Parameter(Mandatory = $true)]
    [string]$Summary
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$versionFile = Join-Path $repoRoot "VERSION"
$changelogFile = Join-Path $repoRoot "CHANGELOG.md"

if (-not (Test-Path $versionFile)) {
    throw "VERSION file not found at $versionFile"
}

$raw = (Get-Content $versionFile -Raw).Trim()
if ($raw -notmatch '^(\d+)\.(\d+)\.(\d+)$') {
    throw "Invalid SemVer '$raw' in VERSION. Expected MAJOR.MINOR.PATCH."
}

$major = [int]$Matches[1]
$minor = [int]$Matches[2]
$patch = [int]$Matches[3]

switch ($Type.ToLowerInvariant()) {
    "major"  { $major++; $minor = 0; $patch = 0; $section = "Changed"; $prefix = "[Update]" }
    "add"    { $minor++; $patch = 0;             $section = "Added";   $prefix = "[Add]" }
    "update" { $patch++;                         $section = "Changed"; $prefix = "[Update]" }
    "hotfix" { $patch++;                         $section = "Fixed";   $prefix = "[Hotfix]" }
}

$newVersion = "$major.$minor.$patch"
Set-Content -Path $versionFile -Value $newVersion -Encoding UTF8

$today = Get-Date -Format "yyyy-MM-dd"
$entryBlock = @"
## [$newVersion] - $today

### $section
- $prefix $Summary

"@

if (Test-Path $changelogFile) {
    $existing = Get-Content $changelogFile -Raw
    $markerIndex = $existing.IndexOf("## [")
    if ($markerIndex -ge 0) {
        $updated = $existing.Substring(0, $markerIndex) + $entryBlock + $existing.Substring($markerIndex)
    } else {
        $updated = $existing.TrimEnd() + "`r`n`r`n" + $entryBlock
    }
    Set-Content -Path $changelogFile -Value $updated -Encoding UTF8
}

Write-Host "Bumped CLARA version: $raw -> $newVersion ($Type)"
