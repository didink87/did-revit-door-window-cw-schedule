# Builds the release zip in dist\. Usage: tools\package.ps1 -Version 1.0.0
param([Parameter(Mandatory = $true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'
$output = Join-Path $root 'src\DwcSchedule.Revit\bin\Release'
$zip = Join-Path $dist "DID-DoorWindowCW-Schedule-v$Version-Revit2026.zip"

# From empty folders, so nothing left over from an earlier build is shipped.
foreach ($folder in $stage, $output) {
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
}
& dotnet build (Join-Path $root 'src\DwcSchedule.Revit') -c Release --no-incremental "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$files = New-Item -ItemType Directory -Force (Join-Path $stage 'files')
foreach ($file in 'DwcSchedule.Revit.dll', 'DwcSchedule.Core.dll', 'DwcSchedule.Revit.deps.json', 'DID_Seed_R2026.rvt') {
    Copy-Item -LiteralPath (Join-Path $output $file) -Destination $files.FullName
}
Copy-Item -LiteralPath (Join-Path $root 'src\DwcSchedule.Revit\DwcSchedule.addin') -Destination $files.FullName
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install.ps1'), (Join-Path $PSScriptRoot 'uninstall.ps1'), (Join-Path $root 'LICENSE') -Destination $stage
# cmd.exe and Notepad want CRLF, whatever the checkout used.
foreach ($name in 'Install.cmd', 'Uninstall.cmd', 'README-FIRST.txt') {
    $lines = Get-Content -LiteralPath (Join-Path $PSScriptRoot "installer\$name")
    Set-Content -LiteralPath (Join-Path $stage $name) -Value $lines -Encoding Ascii
}

if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Remove-Item -LiteralPath $stage -Recurse -Force
Write-Host "Package: $zip"
