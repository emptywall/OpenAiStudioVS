param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

Write-Host "=== Building OpenAiStudioVS ($Configuration) ===" -ForegroundColor Cyan

# Locate MSBuild via vswhere (supports Visual Studio 2026 v18 and Visual Studio 2022 v17)
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = $null

if (Test-Path $vswhere) {
    $msbuild = & $vswhere -latest -prerelease -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
}

if (-not $msbuild) {
    $cmd = Get-Command msbuild -ErrorAction SilentlyContinue
    if ($cmd) {
        $msbuild = $cmd.Source
    }
}

if (-not $msbuild) {
    throw "MSBuild not found. Please install Visual Studio 2026 (or 2022) with the 'Visual Studio extension development' workload."
}

Write-Host "Using MSBuild: $msbuild" -ForegroundColor Gray

$slnPath = Join-Path $PSScriptRoot "OpenAiStudioVS.sln"

Write-Host "Restoring NuGet packages..." -ForegroundColor Cyan
& $msbuild $slnPath /t:Restore /p:Configuration=$Configuration /v:minimal
if ($LASTEXITCODE -ne 0) {
    throw "NuGet restore failed with exit code $LASTEXITCODE."
}

Write-Host "Building VSIX..." -ForegroundColor Cyan
& $msbuild $slnPath /t:Build /p:Configuration=$Configuration /p:DeployExtension=false /v:minimal
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE."
}

$vsix = Get-ChildItem -Path (Join-Path $PSScriptRoot "bin\$Configuration") -Filter "*.vsix" -Recurse | Select-Object -First 1
if (-not $vsix) {
    throw "Build completed, but no .vsix file was found under bin\$Configuration."
}

Write-Host ""
Write-Host "SUCCESS: $($vsix.FullName)" -ForegroundColor Green
Write-Host "Double-click the .vsix file to install into Visual Studio 2026 / 2022." -ForegroundColor Yellow
