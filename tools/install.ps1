# Installs the add-in for the current user. No administrator rights needed.
# In the release zip, Install.cmd runs this and the files are in .\files.
# From the source tree, build first: dotnet build src/DwcSchedule.Revit -c Release
# For a dry run, point -AddinsDir and -AppDir at a temporary folder. -SkipRevitCheck is for testing only.
param(
    [string]$Source,
    [string]$AddinsDir = (Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2026'),
    [string]$AppDir = (Join-Path $env:LOCALAPPDATA 'DID\DwcSchedule\app'),
    [switch]$SkipRevitCheck
)
$ErrorActionPreference = 'Stop'

function Stop-Politely([string]$Message) {
    Write-Host ''
    Write-Host $Message -ForegroundColor Yellow
    Write-Host 'Nothing was installed.'
    exit 1
}

function Test-Revit2026 {
    if (Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'Autodesk\Revit 2026\Revit.exe')) { return $true }
    # Revit installed in another folder.
    $keys = Get-ChildItem -Path 'HKLM:\SOFTWARE\Autodesk\Revit\2026' -ErrorAction SilentlyContinue
    foreach ($key in $keys) {
        $folder = $key.GetValue('InstallationLocation')
        if ($folder -and (Test-Path -LiteralPath (Join-Path $folder 'Revit.exe'))) { return $true }
    }
    return $false
}

try {
    $template = $null
    if (-not $Source) {
        $Source = Join-Path $PSScriptRoot 'files'
        if (-not (Test-Path -LiteralPath $Source)) {
            $Source = Join-Path $PSScriptRoot '..\src\DwcSchedule.Revit\bin\Release'
            $template = Join-Path $PSScriptRoot '..\src\DwcSchedule.Revit\DwcSchedule.addin'
        }
    }
    if (-not $template) { $template = Join-Path $Source 'DwcSchedule.addin' }

    if (-not $SkipRevitCheck) {
        if (-not (Test-Revit2026)) {
            Stop-Politely 'Revit 2026 was not found on this computer. This add-in works with Revit 2026 only.'
        }
        if (Get-Process -Name Revit -ErrorAction SilentlyContinue) {
            Stop-Politely 'Revit is running. Save your work, close every Revit window, then run Install again.'
        }
    }

    $files = 'DwcSchedule.Revit.dll', 'DwcSchedule.Core.dll', 'DwcSchedule.Revit.deps.json', 'DID_Seed_R2026.rvt'
    $missing = @($files | ForEach-Object { Join-Path $Source $_ }) + $template | Where-Object { -not (Test-Path -LiteralPath $_) }
    if ($missing) {
        Stop-Politely "Some files are missing. Extract the whole zip file first, then try again.`nMissing: $($missing -join ', ')"
    }

    New-Item -ItemType Directory -Force $AppDir, $AddinsDir | Out-Null
    $AppDir = (Resolve-Path -LiteralPath $AppDir).ProviderPath
    foreach ($file in $files) {
        $target = Join-Path $AppDir $file
        Copy-Item -LiteralPath (Join-Path $Source $file) -Destination $target -Force
        # Windows marks downloaded files, and Revit refuses to load a marked DLL.
        Unblock-File -LiteralPath $target
    }

    $text = Get-Content -LiteralPath $template -Raw -Encoding UTF8
    $assembly = [System.Security.SecurityElement]::Escape((Join-Path $AppDir 'DwcSchedule.Revit.dll'))
    $manifest = Join-Path (Resolve-Path -LiteralPath $AddinsDir).ProviderPath 'DwcSchedule.addin'
    [System.IO.File]::WriteAllText($manifest, $text.Replace('__ASSEMBLY__', $assembly))

    Write-Host ''
    Write-Host 'Done. DID Door Window CW Schedule is installed.' -ForegroundColor Green
    Write-Host "Program files: $AppDir"
    Write-Host "Revit manifest: $manifest"
    Write-Host 'Start Revit 2026. If it asks about an unsigned add-in, choose "Always Load".'
}
catch {
    Write-Host ''
    Write-Host "Installation failed: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
