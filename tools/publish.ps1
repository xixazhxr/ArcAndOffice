<#
.SYNOPSIS
  Builds a release of ArcAndOffice that can be copied to another Windows PC.

.DESCRIPTION
  1. Runs the tests (skip with -SkipTests).
  2. Publishes a single ArcAndOffice.exe for 64-bit Windows into artifacts\ArcAndOffice-<version>-win-x64\.
  3. Zips it next to a SHA-256 checksum file.

  By default the exe is self-contained: it carries .NET with it, so the other PC needs nothing installed (about 150 MB).
  With -FrameworkDependent the exe is small (about 20 MB) but the other PC needs the ".NET Desktop Runtime 10" installed.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\publish.ps1
  powershell -ExecutionPolicy Bypass -File tools\publish.ps1 -FrameworkDependent -SkipTests
#>
param(
    [switch]$SkipTests,
    [switch]$FrameworkDependent
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$project = 'src\ArcAndOffice\ArcAndOffice.csproj'
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> found in $project" }
$mode = if ($FrameworkDependent) { 'framework-dependent' } else { 'self-contained' }
$name = "ArcAndOffice-$version-win-x64" + $(if ($FrameworkDependent) { '-needs-dotnet' } else { '' })
$out = Join-Path $root "artifacts\$name"
$zip = Join-Path $root "artifacts\$name.zip"

Write-Host "ArcAndOffice $version, $mode" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host "Running the tests..." -ForegroundColor Cyan
    dotnet test ArcAndOffice.sln -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed. Nothing was published.' }
}

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }

Write-Host "Publishing..." -ForegroundColor Cyan
$arguments = @(
    'publish', $project, '-c', 'Release', '-r', 'win-x64', '-o', $out, '--nologo', '-v', 'q',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',   # SQLite, PDF and WPF native parts travel inside the exe
    '-p:DebugType=none', '-p:DebugSymbols=false'
)
if ($FrameworkDependent) { $arguments += '--self-contained', 'false' }
else { $arguments += '--self-contained', 'true', '-p:PublishReadyToRun=true' }   # pre-compiled: opens faster
dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

Copy-Item (Join-Path $root 'docs\DEPLOYMENT.md') $out
Copy-Item (Join-Path $root 'README.md') $out

Compress-Archive -Path "$out\*" -DestinationPath $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $name.zip" | Set-Content -Encoding ascii "$zip.sha256"

$exe = Get-Item (Join-Path $out 'ArcAndOffice.exe')
Write-Host ""
Write-Host "Done." -ForegroundColor Green
Write-Host ("  Program : {0}  ({1:N1} MB)" -f $exe.FullName, ($exe.Length / 1MB))
Write-Host ("  Zip     : {0}  ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
Write-Host "  SHA-256 : $hash"
