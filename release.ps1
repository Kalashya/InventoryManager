# InventoryManager Release Script
# Queries ModDB API for latest versions, builds dual ZIPs, outputs to D:\Downloads
# Usage: .\release.ps1

param(
    [string]$OutputDir = "D:\Downloads",
    [string]$GamePath122 = $env:VINTAGE_STORY_122
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$ProjectDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Definition }
$ModInfoPath = Join-Path $ProjectDir "modinfo.json"
$BinDir = Join-Path $ProjectDir "bin"

# --- Step 1: Query ModDB API -------------------------------------------------
Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " InventoryManager RELEASE Build" -ForegroundColor Cyan
Write-Host "========================================`n" -ForegroundColor Cyan

Write-Host "Querying ModDB API for latest versions..." -ForegroundColor Yellow
try {
    $response = Invoke-RestMethod -Uri "https://mods.vintagestory.at/api/mod/inventorymanager"
} catch {
    Write-Host "ERROR: Failed to reach ModDB API: $_" -ForegroundColor Red
    exit 1
}

if ($response.statuscode -ne "200") {
    Write-Host "ERROR: ModDB API returned status $($response.statuscode)" -ForegroundColor Red
    exit 1
}

# Parse releases to find highest version per game branch
$releases = $response.mod.releases
$latest21 = $null  # odd patch = 1.21.x
$latest22 = $null  # even patch = 1.22.x

foreach ($rel in $releases) {
    $ver = [version]$rel.modversion
    $patch = $ver.Build  # e.g. 1.2.4 -> Build=4

    # 1.21.x versions have even patch numbers (0,2,4,...), 1.22.x have odd (1,3,5,...)
    $isGame21 = ($patch % 2 -eq 0)

    if ($isGame21) {
        if ($null -eq $latest21 -or $ver -gt $latest21) { $latest21 = $ver }
    } else {
        if ($null -eq $latest22 -or $ver -gt $latest22) { $latest22 = $ver }
    }
}

if ($null -eq $latest21 -or $null -eq $latest22) {
    Write-Host "ERROR: Could not determine both branch versions from API" -ForegroundColor Red
    Write-Host "  1.21.x latest: $latest21" -ForegroundColor Red
    Write-Host "  1.22.x latest: $latest22" -ForegroundColor Red
    exit 1
}

$next21 = "$($latest21.Major).$($latest21.Minor).$($latest21.Build + 2)"
$next22 = "$($latest22.Major).$($latest22.Minor).$($latest22.Build + 2)"

Write-Host "  Published 1.21.x: $latest21 -> Next: $next21" -ForegroundColor Green
Write-Host "  Published 1.22.x: $latest22 -> Next: $next22" -ForegroundColor Green

# --- Helper: Update modinfo.json ---------------------------------------------
function Set-ModInfo([string]$Version, [string]$GameDep) {
    $json = Get-Content $ModInfoPath -Raw | ConvertFrom-Json
    $json.version = $Version
    $json.dependencies.game = $GameDep
    $json | ConvertTo-Json -Depth 10 | Set-Content $ModInfoPath -Encoding UTF8
}

# --- Helper: Build & Package -------------------------------------------------
function Invoke-BuildAndPackage([string]$Version, [string]$GameDep, [string]$Tfm, [string]$GameLabel, [string]$GamePath = "") {
    Write-Host "`n--- Building v$Version ($Tfm / game $GameLabel) ---" -ForegroundColor Yellow

    # Swap VINTAGE_STORY to the correct game installation for this build
    $savedVS = $env:VINTAGE_STORY
    if ($GamePath -and (Test-Path $GamePath)) {
        $env:VINTAGE_STORY = $GamePath
        Write-Host "  Using game path: $GamePath"
    }

    # Update modinfo
    Set-ModInfo -Version $Version -GameDep $GameDep
    Write-Host "  modinfo.json -> version=$Version, game=$GameDep"

    # Build
    $env:VINTAGE_STORY_TFM = $Tfm
    Push-Location $ProjectDir
    $buildOutput = & dotnet build -c Release 2>&1
    $buildExitCode = $LASTEXITCODE
    Pop-Location
    if ($buildExitCode -ne 0) {
        Write-Host "ERROR: Build failed!" -ForegroundColor Red
        $buildOutput | ForEach-Object { Write-Host "  $_" }
        exit 1
    }
    Write-Host "  Build succeeded ($Tfm)" -ForegroundColor Green

    # Package
    $tempDir = Join-Path $env:TEMP "IM_release_$Tfm"
    if (Test-Path $tempDir) { Remove-Item $tempDir -Recurse -Force }
    New-Item $tempDir -ItemType Directory | Out-Null

    Copy-Item (Join-Path $BinDir "InventoryManager.dll") $tempDir
    Copy-Item (Join-Path $BinDir "modinfo.json") $tempDir
    $assetsSource = Join-Path $BinDir "assets"
    if (Test-Path $assetsSource) {
        Copy-Item $assetsSource $tempDir -Recurse
    }

    $zipName = "InventoryManager_v${Version}_game${GameLabel}.zip"
    $zipPath = Join-Path $OutputDir $zipName
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path "$tempDir\*" -DestinationPath $zipPath
    Remove-Item $tempDir -Recurse -Force

    $size = [math]::Round((Get-Item $zipPath).Length / 1KB, 1)
    Write-Host "  Created: $zipPath ($size KB)" -ForegroundColor Green

    # Restore original game path
    $env:VINTAGE_STORY = $savedVS
}

# --- Validate environment ----------------------------------------------------
if (-not $env:VINTAGE_STORY) {
    if (Test-Path "D:\Vintagestory\VintagestoryAPI.dll") {
        $env:VINTAGE_STORY = "D:\Vintagestory"
        Write-Host "  Auto-set VINTAGE_STORY = D:\Vintagestory" -ForegroundColor Yellow
    } else {
        Write-Host "ERROR: VINTAGE_STORY environment variable not set and D:\Vintagestory not found" -ForegroundColor Red
        exit 1
    }
}
if (-not $GamePath122) {
    if (Test-Path "D:\Vintagestory1.22\VintagestoryAPI.dll") {
        $GamePath122 = "D:\Vintagestory1.22"
        Write-Host "  Auto-set GamePath122 = D:\Vintagestory1.22" -ForegroundColor Yellow
    } else {
        Write-Host "WARNING: VINTAGE_STORY_122 not set and D:\Vintagestory1.22 not found." -ForegroundColor Yellow
        Write-Host "  1.22.x build will use 1.21 API DLLs (may cause binary compat issues)." -ForegroundColor Yellow
    }
}
if (-not (Test-Path $OutputDir)) {
    New-Item $OutputDir -ItemType Directory | Out-Null
}

# --- Step 2: Build 1.21.x (net8.0) -------------------------------------------
Invoke-BuildAndPackage -Version $next21 -GameDep "1.21.0" -Tfm "net8.0" -GameLabel "1.21"

# --- Step 3: Build 1.22.x (net10.0) ------------------------------------------
Invoke-BuildAndPackage -Version $next22 -GameDep "1.22.0-pre.1" -Tfm "net10.0" -GameLabel "1.22" -GamePath $GamePath122

# --- Step 4: Restore modinfo for development ----------------------------------
Set-ModInfo -Version $next21 -GameDep "1.21.0"
$env:VINTAGE_STORY_TFM = "net8.0"
Write-Host "`n  modinfo.json restored to v$next21 / game 1.21.0 for development" -ForegroundColor Yellow

# --- Done ---------------------------------------------------------------------
Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " RELEASE COMPLETE" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  v$next21 -> D:\Downloads\InventoryManager_v${next21}_game1.21.zip"
Write-Host "  v$next22 -> D:\Downloads\InventoryManager_v${next22}_game1.22.zip"
Write-Host ""