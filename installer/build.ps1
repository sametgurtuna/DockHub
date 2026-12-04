# Publishes DockHub (self-contained, win-x64 or win-arm64) and compiles the Inno Setup installer.
# Usage: pwsh installer/build.ps1 [-Runtime win-arm64]
# The release workflow runs it in two stages (-Stage Publish, then -Stage Installer) to sign DockHub.exe in between.
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [ValidateSet('All', 'Publish', 'Installer')]
    [string]$Stage = 'All'
)

$ErrorActionPreference = 'Stop'
$arch = switch ($Runtime) {
    'win-x64' { 'x64' }
    'win-arm64' { 'arm64' }
    default { throw "Unsupported runtime $Runtime (use win-x64 or win-arm64)" }
}
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\CustomDock\CustomDock.csproj'

[xml]$proj = Get-Content $project
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'Version not found in CustomDock.csproj' }

$publish = Join-Path $root "artifacts\publish\$Runtime"
if ($Stage -ne 'Installer') {
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    dotnet publish $project -c $Configuration -r $Runtime --self-contained true `
        -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false -o $publish
    if ($LASTEXITCODE) { throw 'dotnet publish failed' }
    Write-Host "Published: $publish"
    if ($Stage -eq 'Publish') { return }
}
elseif (-not (Test-Path (Join-Path $publish 'DockHub.exe'))) {
    throw "Nothing published in $publish yet; run with -Stage Publish first."
}

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it with: winget install JRSoftware.InnoSetup' }

# Windows file versions are numbers only: a prerelease (1.1.0-beta.1) is 1.1.0 there.
$fileVersion = ($version -split '-')[0]
& $iscc "/DMyAppVersion=$version" "/DMyAppFileVersion=$fileVersion" "/DMyArch=$arch" "/DSourceDir=$publish" (Join-Path $PSScriptRoot 'DockHub.iss')
if ($LASTEXITCODE) { throw 'ISCC failed' }

Write-Host "Installer: $(Join-Path $PSScriptRoot "Output\DockHub-Setup-$version-$arch.exe")"
