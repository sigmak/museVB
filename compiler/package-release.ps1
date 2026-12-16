# MuseVB release package (roadmap phase 5), Windows version of
# package-release.sh: build the IDE + musevbc + runtime for BOTH
# win-x64 and win-x86 (framework-dependent, the default
# deployment form) and zip them with the 10 samples and the docs.
# Both IDE builds ship because most legacy OCX are 32-bit:
# designing with a real 32-bit OCX needs the win-x86 IDE,
# everything else uses win-x64. MuseVB.Launcher.exe sits at the
# package root: run it (no argument opens the 32-bit IDE first;
# a .vbp argument picks the matching IDE), instead of guessing
# which folder to open.
#
#   .\package-release.ps1 [-Version 0.2.0]
#
# Output: release\MuseVB-v<version>.zip containing MuseVB.Launcher.exe
# plus win-x86\ and win-x64\ IDE folders. Needs the matching .NET 10 Desktop
# Runtime on Windows (x86 runtime for the win-x86 IDE / made
# 32-bit OCX programs); see DEPLOYMENT.md.
param([string]$Version = "0.2.0")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$Name = "MuseVB-v$Version"
$Stage = Join-Path "release" $Name
$Zip = Join-Path "release" "$Name.zip"

if (Test-Path $Stage) { Remove-Item $Stage -Recurse -Force }
if (Test-Path $Zip) { Remove-Item $Zip -Force }
New-Item -ItemType Directory -Force $Stage | Out-Null

# IDE publish folders already contain musevbc.dll (+deps/
# runtimeconfig), MuseVB.TypeLibHelper.dll, and MuseVB.Runtime.dll /
# MuseVB.WinForms.dll next to the IDE exe.
dotnet publish src/MuseVB.IDE -c Release -r win-x64 `
    --self-contained false -o (Join-Path $Stage "win-x64")
if ($LASTEXITCODE -ne 0) { throw "dotnet publish win-x64 failed" }
dotnet publish src/MuseVB.IDE -c Release -r win-x86 `
    --self-contained false -o (Join-Path $Stage "win-x86")
if ($LASTEXITCODE -ne 0) { throw "dotnet publish win-x86 failed" }

# Launcher at the package root (the entry point users run).
dotnet publish src/MuseVB.Launcher -c Release -r win-x64 `
    --self-contained false -o $Stage
if ($LASTEXITCODE -ne 0) { throw "dotnet publish launcher failed" }

# Samples (the same 10 projects the conformance harness compiles).
$samplesDir = Join-Path $Stage "samples"
New-Item -ItemType Directory -Force $samplesDir | Out-Null
$examplesDir = "..\examples"   # fresh-clone layout (repo root)
if (-not (Test-Path (Join-Path $examplesDir "01-Calculator"))) {
    $examplesDir = "..\fork\examples"   # local workspace layout
}
Get-ChildItem $examplesDir -Directory | ForEach-Object {
    Copy-Item $_.FullName $samplesDir -Recurse
}

# Docs that ship with the tool.
Copy-Item DEPLOYMENT.md, WINDOWS-CHECKLIST.md $Stage
Copy-Item README.md (Join-Path $Stage "README-compiler.md")

Compress-Archive -Path $Stage -DestinationPath $Zip
$files = (Get-ChildItem $Stage -Recurse -File).Count
$zipBytes = (Get-Item $Zip).Length
Write-Host "package: $Zip"
Write-Host "files:   $files"
Write-Host "zip:     $zipBytes bytes"
