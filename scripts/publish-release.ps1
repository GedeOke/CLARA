param(
    [switch]$PublishGitHub,
    [switch]$IncludeLocalCombatModel,
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

try {
    $version = (Get-Content (Join-Path $repoRoot "VERSION") -Raw).Trim()
    if ($version -notmatch '^\d+\.\d+\.\d+$') {
        throw "Invalid SemVer '$version' in VERSION."
    }

    $tag = "v$version"
    $releaseDir = Join-Path $repoRoot "releases\$tag"
    $zipPath = Join-Path $repoRoot "releases\CLARA-$tag-win-x64.zip"

    if (Test-Path (Join-Path $repoRoot "assets/village.onnx")) {
        throw "Keep optional combat weights under models/, outside the shared assets directory."
    }
    if ($PublishGitHub -and $IncludeLocalCombatModel) {
        throw "Local combat weights cannot be included in a public release."
    }

    $homeHash = (Get-FileHash (Join-Path $repoRoot "assets/home.onnx") -Algorithm SHA256).Hash
    if ($homeHash -ne "D3F71A666FF41E8BF4ED0E459B32F25896EBE04A927B2662674285E420D8D4CE") {
        throw "Home model changed. Validate and approve its SHA256 before packaging."
    }
    & (Join-Path $PSScriptRoot "audit-training.ps1")
    dotnet restore Clara.sln --locked-mode --force
    if ($LASTEXITCODE -ne 0) { throw "Locked dependency audit failed." }

    if (-not $SkipTests) {
        Write-Host "Running test suite before packaging CLARA $tag..."
        dotnet test Clara.sln -c Release --nologo --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "Tests failed; aborting release packaging."
        }
    }

    if (Test-Path $releaseDir) {
        Remove-Item $releaseDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force $releaseDir | Out-Null

    Write-Host "Publishing self-contained single-file win-x64 binary..."
    dotnet publish src/Clara.Cli/Clara.Cli.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:RestoreLockedMode=true `
        -p:RuntimeFrameworkVersion=10.0.16 `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=none `
        -o $releaseDir `
        --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed."
    }

    New-Item -ItemType Directory -Force (Join-Path $releaseDir "config") | Out-Null
    Copy-Item (Join-Path $repoRoot "config\appsettings.json") (Join-Path $releaseDir "config\appsettings.json") -Force
    Copy-Item (Join-Path $repoRoot "assets") (Join-Path $releaseDir "assets") -Recurse -Force
    $combatModel = Join-Path $repoRoot "models\village.onnx"
    if ($IncludeLocalCombatModel -and (Test-Path $combatModel)) {
        Copy-Item $combatModel (Join-Path $releaseDir "assets\village.onnx") -Force
    }
    New-Item -ItemType Directory -Force (Join-Path $releaseDir "docs") | Out-Null
    New-Item -ItemType Directory -Force (Join-Path $releaseDir "scripts") | Out-Null
    Copy-Item (Join-Path $repoRoot "scripts/export-village.py") (Join-Path $releaseDir "scripts/export-village.py")
    Copy-Item (Join-Path $repoRoot "scripts/train-home.py") (Join-Path $releaseDir "scripts/train-home.py")
    Copy-Item (Join-Path $repoRoot "scripts/home_data.py") (Join-Path $releaseDir "scripts/home_data.py")
    Copy-Item (Join-Path $repoRoot "scripts/pack_home.py") (Join-Path $releaseDir "scripts/pack_home.py")
    Copy-Item (Join-Path $repoRoot "scripts/test_home_data.py") (Join-Path $releaseDir "scripts/test_home_data.py")
    Copy-Item (Join-Path $repoRoot "scripts/raid_report.py") (Join-Path $releaseDir "scripts/raid_report.py")
    New-Item -ItemType Directory -Force (Join-Path $releaseDir "datasets/home") | Out-Null
    foreach ($name in "README.md", "annotations.jsonl", "requirements.txt") {
        Copy-Item (Join-Path $repoRoot "datasets/home/$name") (Join-Path $releaseDir "datasets/home/$name")
    }
    Copy-Item (Join-Path $repoRoot "docs/tactical-ai.md") (Join-Path $releaseDir "docs/tactical-ai.md")
    Copy-Item (Join-Path $repoRoot "docs/examples") (Join-Path $releaseDir "docs/examples") -Recurse -Force
    Copy-Item (Join-Path $repoRoot "README.md") (Join-Path $releaseDir "README.md") -Force
    Copy-Item (Join-Path $repoRoot "CHANGELOG.md") (Join-Path $releaseDir "CHANGELOG.md") -Force
    Copy-Item (Join-Path $repoRoot "VERSION") (Join-Path $releaseDir "VERSION") -Force

    if (Test-Path $zipPath) {
        Remove-Item $zipPath -Force
    }
    Compress-Archive -Path (Join-Path $releaseDir "*") -DestinationPath $zipPath -CompressionLevel Optimal

    (Get-FileHash $zipPath -Algorithm SHA256).Hash | Set-Content "$zipPath.sha256" -Encoding ascii
    Write-Host "Local release directory : $releaseDir"
    Write-Host "Local release archive   : $zipPath"

    if ($PublishGitHub) {
        $existingTag = git tag -l $tag
        if (-not $existingTag) {
            git tag -a $tag -m "CLARA $tag"
        }
        git push origin main
        git push origin $tag

        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        $null = & gh release view $tag 2>&1
        $releaseExists = ($LASTEXITCODE -eq 0)
        $ErrorActionPreference = $prevEap

        if ($releaseExists) {
            gh release upload $tag $zipPath --clobber
        } else {
            gh release create $tag $zipPath `
                --title "CLARA $tag (Clash Loot & Automated Resource Assistant)" `
                --notes "CLARA $tag Windows x64 standalone release for Google Play Games PC. Extract the archive and run clara.exe."
        }
        if ($LASTEXITCODE -ne 0) {
            throw "GitHub release publish failed."
        }

        Write-Host "Published GitHub Release $tag."
    }
}
finally {
    Pop-Location
}
