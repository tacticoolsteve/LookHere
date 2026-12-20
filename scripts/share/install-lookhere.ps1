$ErrorActionPreference = "Stop"

function Test-DiscordInstalled([string]$LocalAppData) {
    foreach ($name in @("Discord", "DiscordPTB", "DiscordCanary")) {
        $base = Join-Path $LocalAppData $name
        if (-not (Test-Path -LiteralPath $base)) { continue }
        $resources = Get-ChildItem -LiteralPath $base -Directory -Filter "app-*" -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName "resources" } |
            Where-Object { Test-Path -LiteralPath (Join-Path $_ "app.asar") } |
            Select-Object -First 1
        if ($resources) { return $true }
    }
    return $false
}

try {
    $here = Split-Path -Parent $MyInvocation.MyCommand.Path
    $payload = Join-Path $here "payload"
    $distSource = Join-Path $payload "dist"
    $installerSource = Join-Path $payload "installer\VencordInstallerCli.exe"

    if (-not (Test-Path -LiteralPath (Join-Path $distSource "patcher.js"))) {
        throw "payload\dist\patcher.js is missing. Unzip the whole archive to a folder, then run Install LookHere.cmd again."
    }
    if (-not (Select-String -LiteralPath (Join-Path $distSource "renderer.js") -Pattern "LookHere" -SimpleMatch -Quiet)) {
        throw "The plugin files in payload\dist look damaged. Unzip or download the package again."
    }
    if (-not (Test-Path -LiteralPath $installerSource)) {
        throw "payload\installer\VencordInstallerCli.exe is missing. Unzip the whole archive to a folder, then run Install LookHere.cmd again."
    }

    $localAppData = $env:LOCALAPPDATA
    if (-not $localAppData) {
        throw "LOCALAPPDATA is not set. Run this from a normal Windows user account."
    }

    if (-not (Test-DiscordInstalled $localAppData)) {
        throw "Discord desktop was not found in $localAppData. Install Discord desktop for Windows first, then run this again."
    }

    $dest = Join-Path $localAppData "LookHere\Vencord"
    $destDist = Join-Path $dest "dist"
    $destInstallerDir = Join-Path $dest "Installer"
    $destInstaller = Join-Path $destInstallerDir "VencordInstallerCli.exe"
    $destExisted = Test-Path -LiteralPath $dest

    Write-Host ""
    Write-Host "Installing LookHere into $dest ..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    if (Test-Path -LiteralPath $destDist) {
        Remove-Item -LiteralPath $destDist -Recurse -Force
    }
    Copy-Item -LiteralPath $distSource -Destination $dest -Recurse -Force
    New-Item -ItemType Directory -Force -Path $destInstallerDir | Out-Null
    Copy-Item -LiteralPath $installerSource -Destination $destInstaller -Force

    Write-Host ""
    Write-Host "Patching Discord ..." -ForegroundColor Cyan
    Write-Host "If Discord is open, the installer closes it and starts it again. Save your work first."
    $env:VENCORD_USER_DATA_DIR = $dest
    $env:VENCORD_DEV_INSTALL = "1"
    & $destInstaller --install --branch auto
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        if (-not $destExisted) {
            Remove-Item -LiteralPath $dest -Recurse -Force -ErrorAction SilentlyContinue
        }
        throw "The Vencord installer could not patch Discord (exit code $code). Close Discord fully and run Install LookHere.cmd again. If Discord desktop is not installed, install it first."
    }

    Write-Host ""
    Write-Host "LookHere is installed." -ForegroundColor Green
    Write-Host ""
    Write-Host "Next steps:"
    Write-Host "1. Wait for Discord to start, or open Discord."
    Write-Host "2. Go to Settings > Vencord > Plugins and turn on LookHere."
    Write-Host "3. Go to Settings > Vencord > LookHere and set Relay URL to the address from the person who sent this package."
    Write-Host "4. Close Discord fully (also from the tray icon) and start it again."
    Write-Host ""
    Write-Host "Discord loads LookHere from: $dest"
    Write-Host "Do not move or delete that folder while LookHere is installed."
    Write-Host "Keep this package folder. You need Uninstall LookHere.cmd from it later."
    exit 0
} catch {
    Write-Host ""
    Write-Host ("ERROR: " + $_.Exception.Message) -ForegroundColor Red
    Write-Host "Close this window when you are done."
    exit 1
}
