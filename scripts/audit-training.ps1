param([string]$Requirements = (Join-Path $PSScriptRoot "../datasets/home/requirements.txt"))

$ErrorActionPreference = "Stop"
$packages = @{}
foreach ($line in Get-Content -LiteralPath $Requirements) {
    if ($line -notmatch '^([A-Za-z0-9_.-]+)==([0-9.]+) --hash=sha256:([a-f0-9]{64})$') {
        throw "Expected a version and SHA256 pin on each requirements line."
    }
    $name, $version, $hash = $Matches[1], $Matches[2], $Matches[3]
    $key = $name -replace '[-_.]+', '-'
    if ($packages.ContainsKey($key)) { throw "Duplicate pin for $name" }
    $packages[$key] = $version
    $release = Invoke-RestMethod "https://pypi.org/pypi/$name/$version/json" -TimeoutSec 30
    if ($null -eq $release.vulnerabilities -or $release.info.version -ne $version) {
        throw "Incomplete PyPI audit response for $name $version"
    }
    $active = @($release.vulnerabilities | Where-Object { $_ -and -not $_.withdrawn })
    if ($active.Count) { throw "$name $version has active advisories $($active.id -join ', ')" }
    $wheel = $release.urls | Where-Object {
        $_.packagetype -eq 'bdist_wheel' -and -not $_.yanked -and $_.digests.sha256 -eq $hash
    }
    if (-not $wheel) { throw "Unverified or withdrawn wheel for $name $version" }
}
if (-not $packages.Count) { throw "Empty training dependency lock." }
Write-Host "Verified $($packages.Count) Python wheel hashes and checked PyPI advisories."
