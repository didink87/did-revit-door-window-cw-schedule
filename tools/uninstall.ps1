# Removes what install.ps1 put in place. Settings (%APPDATA%\DID\DwcSchedule) and legends in projects are kept.
# For a dry run, point -AddinsDir and -AppDir at a temporary folder. -SkipRevitCheck is for testing only.
param(
    [string]$AddinsDir = (Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2026'),
    [string]$AppDir = (Join-Path $env:LOCALAPPDATA 'DID\DwcSchedule\app'),
    [switch]$SkipRevitCheck
)
$ErrorActionPreference = 'Stop'

try {
    if (-not $SkipRevitCheck -and (Get-Process -Name Revit -ErrorAction SilentlyContinue)) {
        Write-Host ''
        Write-Host 'Revit is running. Save your work, close every Revit window, then run Uninstall again.' -ForegroundColor Yellow
        Write-Host 'Nothing was removed.'
        exit 1
    }

    # The DLL goes first: if something holds it, this stops before anything else is removed.
    $paths = @('DwcSchedule.Revit.dll', 'DwcSchedule.Core.dll', 'DwcSchedule.Revit.deps.json', 'DID_Seed_R2026.rvt' |
        ForEach-Object { Join-Path $AppDir $_ }) + (Join-Path $AddinsDir 'DwcSchedule.addin')
    $found = @($paths | Where-Object { Test-Path -LiteralPath $_ })
    foreach ($path in $found) { Remove-Item -LiteralPath $path -Force }
    if ((Test-Path -LiteralPath $AppDir) -and -not (Get-ChildItem -LiteralPath $AppDir -Force)) {
        Remove-Item -LiteralPath $AppDir
    }

    Write-Host ''
    if ($found) { Write-Host 'Done. DID Door Window CW Schedule is uninstalled.' -ForegroundColor Green }
    else { Write-Host 'DID Door Window CW Schedule was not installed. Nothing to remove.' }
}
catch {
    Write-Host ''
    Write-Host "Uninstall failed: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
