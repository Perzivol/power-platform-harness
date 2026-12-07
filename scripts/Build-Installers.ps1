<#
.SYNOPSIS
  Builds the setup programs for ProCntrl SL and Code Apps.

.DESCRIPTION
  For each app: publishes it self-contained for win-x64 (no .NET install needed on the target
  PC), then compiles its Inno Setup script. Output goes to out\installers:
    ProCntrlSL-Setup-<version>.exe
    CodeApps-Setup-<version>.exe

  Needs Inno Setup 6 (free): winget install --id JRSoftware.InnoSetup --exact

.PARAMETER App
  All (default), ProCntrlSL or CodeApps.

.PARAMETER Version
  Version stamped on the apps and installers. Defaults to <Version> in Directory.Build.props.

.PARAMETER SignCommand
  Optional code-signing command run on each exe and setup file, with $f as the file path, e.g.
  'signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /sha1 <thumbprint> $f'.
  Unsigned setups work but show a SmartScreen warning when downloaded.

.EXAMPLE
  ./scripts/Build-Installers.ps1
.EXAMPLE
  ./scripts/Build-Installers.ps1 -App ProCntrlSL -Version 1.2.0
#>
[CmdletBinding()]
param(
    [ValidateSet("All", "ProCntrlSL", "CodeApps")] [string] $App = "All",
    [string] $Version,
    [string] $SignCommand
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent

$apps = @(
    @{ Key = "ProCntrlSL"; Project = "src\Harness.ModelDriven\Harness.ModelDriven.csproj"; Script = "installer\ProCntrlSL.iss"; Exe = "ProCntrl SL.exe" },
    @{ Key = "CodeApps";   Project = "src\Harness.CodeApps\Harness.CodeApps.csproj";       Script = "installer\CodeApps.iss";   Exe = "Harness.CodeApps.exe" }
) | Where-Object { $App -eq "All" -or $_.Key -eq $App }

if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root "Directory.Build.props"))).Project.PropertyGroup.Version | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw "Version '$Version' must look like 1.2.3." }

$iscc = @(
    (Get-Command iscc -ErrorAction SilentlyContinue).Source,
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found. Install it with: winget install --id JRSoftware.InnoSetup --exact" }

function Invoke-Sign([string] $file) {
    if (-not $SignCommand) { return }
    $f = "`"$file`""
    Invoke-Expression ($SignCommand.Replace('$f', $f))
    if ($LASTEXITCODE) { throw "Signing failed for $file" }
}

$outDir = Join-Path $root "out\installers"
New-Item -ItemType Directory -Force $outDir | Out-Null

foreach ($a in $apps) {
    $publish = Join-Path $root "out\publish\$($a.Key)"
    Write-Host "`n== $($a.Key) ${Version}: publishing" -ForegroundColor Cyan
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    dotnet publish (Join-Path $root $a.Project) -c Release -r win-x64 --self-contained true `
        -p:Version=$Version -p:DebugType=none -o $publish --nologo
    if ($LASTEXITCODE) { throw "dotnet publish failed for $($a.Key)" }
    Invoke-Sign (Join-Path $publish $a.Exe)

    Write-Host "== $($a.Key) ${Version}: compiling installer" -ForegroundColor Cyan
    & $iscc /Q "/DAppVersion=$Version" "/DSourceDir=$publish" "/DOutputDir=$outDir" (Join-Path $root $a.Script)
    if ($LASTEXITCODE) { throw "Inno Setup failed for $($a.Key)" }
    $setup = Get-ChildItem $outDir -Filter "$($a.Key)-Setup-$Version.exe" | Select-Object -First 1
    Invoke-Sign $setup.FullName
    Write-Host ("   {0} ({1:N1} MB)" -f $setup.FullName, ($setup.Length / 1MB)) -ForegroundColor Green
}
