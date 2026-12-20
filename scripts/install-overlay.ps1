param(
    [string]$Source = "",
    [string]$Destination = ""
)

$ErrorActionPreference = "Stop"

try {
    $here = $PSScriptRoot
    $root = Split-Path -Parent $here

    if (-not $Source) {
        # Share package: LookHereOverlay.exe sits next to this script.
        # Source checkout: the exe is in overlay\dist\win-x64.
        $localExe = Join-Path $here "LookHereOverlay.exe"
        if (Test-Path -LiteralPath $localExe) {
            $Source = $localExe
        } else {
            $Source = Join-Path $root "overlay\dist\win-x64\LookHereOverlay.exe"
        }
    }
    if (-not (Test-Path -LiteralPath $Source)) {
        throw "LookHereOverlay.exe was not found at '$Source'. Unzip the whole archive first. In the LookHere source folder, run scripts\build-overlay.ps1 first."
    }

    if (-not $Destination) {
        $localAppData = $env:LOCALAPPDATA
        if (-not $localAppData) {
            throw "LOCALAPPDATA is not set. Pass -Destination with an explicit exe path."
        }
        $Destination = Join-Path $localAppData "LookHere\LookHereOverlay.exe"
    }

    if (Get-Process -Name "LookHereOverlay" -ErrorAction SilentlyContinue) {
        throw "LookHereOverlay is running. Stop streaming or close the overlay, then run this again."
    }

    $destinationDir = Split-Path -Parent $Destination
    New-Item -ItemType Directory -Force -Path $destinationDir | Out-Null
    Copy-Item -LiteralPath $Source -Destination $Destination -Force

    Write-Host ""
    Write-Host "Installed the LookHere overlay to: $Destination" -ForegroundColor Green
    Write-Host "In Discord, open your stream menu and turn on Desktop overlay."
    Write-Host "You can also turn on Auto-launch desktop overlay in Settings > Vencord > LookHere."
    exit 0
} catch {
    Write-Host ""
    Write-Host ("ERROR: " + $_.Exception.Message) -ForegroundColor Red
    Write-Host "Close this window when you are done."
    exit 1
}
