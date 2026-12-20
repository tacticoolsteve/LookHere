$ErrorActionPreference = "Stop"

function Get-PatchedBranch([string]$LocalAppData) {
    foreach ($entry in @(@("Discord", "stable"), @("DiscordPTB", "ptb"), @("DiscordCanary", "canary"))) {
        $base = Join-Path $LocalAppData $entry[0]
        if (-not (Test-Path -LiteralPath $base)) { continue }
        $resources = Get-ChildItem -LiteralPath $base -Directory -Filter "app-*" -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName "resources" } |
            Where-Object { Test-Path -LiteralPath (Join-Path $_ "app.asar") } |
            Select-Object -First 1
        if (-not $resources) { continue }
        $asar = Join-Path $resources "app.asar"
        $text = [System.Text.Encoding]::UTF8.GetString([System.IO.File]::ReadAllBytes($asar))
        if ($text.Contains("LookHere\\Vencord\\dist\\patcher.js")) { return $entry[1] }
    }
    return $null
}

try {
    $here = Split-Path -Parent $MyInvocation.MyCommand.Path
    $localAppData = $env:LOCALAPPDATA
    if (-not $localAppData) {
        throw "LOCALAPPDATA is not set."
    }

    $dest = Join-Path $localAppData "LookHere\Vencord"
    $patchedBranch = Get-PatchedBranch $localAppData

    if ($patchedBranch) {
        $installer = Join-Path $dest "Installer\VencordInstallerCli.exe"
        if (-not (Test-Path -LiteralPath $installer)) {
            $installer = Join-Path $here "payload\installer\VencordInstallerCli.exe"
        }
        if (-not (Test-Path -LiteralPath $installer)) {
            throw "VencordInstallerCli.exe was not found. Unzip the whole package again and run Uninstall LookHere.cmd from it."
        }

        Write-Host ""
        Write-Host "Removing Vencord and LookHere from Discord ..." -ForegroundColor Cyan
        $env:VENCORD_USER_DATA_DIR = $dest
        $env:VENCORD_DEV_INSTALL = "1"
        & $installer --uninstall --branch $patchedBranch
        $code = $LASTEXITCODE
        if ($code -ne 0) {
            throw "The Vencord installer could not restore Discord (exit code $code). Close Discord fully, then run Uninstall LookHere.cmd again."
        }
    } else {
        Write-Host ""
        Write-Host "Discord does not load this LookHere build now (for example after a Discord update). Skipping the Discord patch step." -ForegroundColor Yellow
    }

    if (Test-Path -LiteralPath $dest) {
        Remove-Item -LiteralPath $dest -Recurse -Force -ErrorAction SilentlyContinue
    }
    $overlay = Join-Path $localAppData "LookHere\LookHereOverlay.exe"
    if (Test-Path -LiteralPath $overlay) {
        if (Get-Process -Name "LookHereOverlay" -ErrorAction SilentlyContinue) {
            Write-Host "LookHereOverlay.exe is still running. Close the overlay, then delete $overlay yourself."
        } else {
            Remove-Item -LiteralPath $overlay -Force
        }
    }
    $lookHereDir = Join-Path $localAppData "LookHere"
    if (Test-Path -LiteralPath $lookHereDir) {
        $leftovers = Get-ChildItem -LiteralPath $lookHereDir -Force | Select-Object -First 1
        if (-not $leftovers) {
            Remove-Item -LiteralPath $lookHereDir -Force
        }
    }

    Write-Host ""
    Write-Host "LookHere is removed. Discord is back to normal." -ForegroundColor Green
    Write-Host "Your Vencord settings stay in $env:APPDATA\Vencord. Delete that folder yourself if you do not want them."
    Write-Host "If you had Vencord before, install Vencord again from https://vencord.dev."
    exit 0
} catch {
    Write-Host ""
    Write-Host ("ERROR: " + $_.Exception.Message) -ForegroundColor Red
    Write-Host "Close this window when you are done."
    exit 1
}
