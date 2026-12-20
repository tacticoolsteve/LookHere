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

# Vencord reads its settings from a data folder that depends on how Discord was started:
# the Vencord installer sets VENCORD_USER_DATA_DIR for the Discord it starts, while a normal
# Discord start uses %APPDATA%\Vencord. Write the LookHere settings to both folders so the
# friend does not lose them after the restart.
function Set-LookHereSettings([string]$VencordDataDir, [string]$RelayUrl) {
    if (-not $VencordDataDir) { return }
    $settingsDir = Join-Path $VencordDataDir "settings"
    New-Item -ItemType Directory -Force -Path $settingsDir | Out-Null
    $file = Join-Path $settingsDir "settings.json"
    $config = $null
    if (Test-Path -LiteralPath $file) {
        $backup = Join-Path $settingsDir "settings.json.lookhere-backup"
        if (-not (Test-Path -LiteralPath $backup)) {
            Copy-Item -LiteralPath $file -Destination $backup -Force
        }
        try {
            $raw = Get-Content -LiteralPath $file -Raw -Encoding UTF8
            if ($raw -and $raw.Trim()) { $config = $raw | ConvertFrom-Json }
        } catch {
            $config = $null
        }
    }
    if ($null -eq $config -or -not ($config -is [System.Management.Automation.PSCustomObject])) {
        $config = New-Object PSObject
    }
    $pluginsProperty = $config.PSObject.Properties["plugins"]
    if ($null -eq $pluginsProperty -or -not ($config.plugins -is [System.Management.Automation.PSCustomObject])) {
        $config | Add-Member -NotePropertyName plugins -NotePropertyValue (New-Object PSObject) -Force
    }
    $plugins = $config.plugins
    $lookHereProperty = $plugins.PSObject.Properties["LookHere"]
    if ($null -eq $lookHereProperty -or -not ($plugins.LookHere -is [System.Management.Automation.PSCustomObject])) {
        $plugins | Add-Member -NotePropertyName LookHere -NotePropertyValue (New-Object PSObject) -Force
    }
    $lookHere = $plugins.LookHere
    $lookHere | Add-Member -NotePropertyName enabled -NotePropertyValue $true -Force
    if ($RelayUrl) {
        $lookHere | Add-Member -NotePropertyName relayUrl -NotePropertyValue $RelayUrl -Force
    }
    $json = $config | ConvertTo-Json -Depth 32
    [System.IO.File]::WriteAllText($file, $json, (New-Object System.Text.UTF8Encoding($false)))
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

    # Optional: build-share.mjs --relay-url writes the relay address into the package.
    $relayUrl = ""
    $relayFile = Join-Path $here "relay-url.txt"
    if (Test-Path -LiteralPath $relayFile) {
        $candidate = (Get-Content -LiteralPath $relayFile -Raw -ErrorAction Stop).Trim()
        if ($candidate -match '^https?://[^\s]+$') {
            $relayUrl = $candidate.TrimEnd('/')
        }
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

    if ($relayUrl) {
        $appData = $env:APPDATA
        if ($appData) {
            Set-LookHereSettings (Join-Path $appData "Vencord") $relayUrl
        }
        Set-LookHereSettings $dest $relayUrl
    }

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

    if ($relayUrl) {
        # Write the settings again after the installer closed any running Discord, which could
        # otherwise save its old settings over the file during shutdown.
        $appData = $env:APPDATA
        if ($appData) {
            Set-LookHereSettings (Join-Path $appData "Vencord") $relayUrl
        }
        Set-LookHereSettings $dest $relayUrl
    }

    Write-Host ""
    Write-Host "LookHere is installed." -ForegroundColor Green
    Write-Host ""
    if ($relayUrl) {
        Write-Host "LookHere is turned on and uses this relay: $relayUrl" -ForegroundColor Green
        Write-Host ""
        Write-Host "Next steps:"
        Write-Host "1. Wait for Discord to start, or open Discord."
        Write-Host "2. Close Discord fully (also from the tray icon) and start it again."
        Write-Host ""
    } else {
        Write-Host "Next steps:"
        Write-Host "1. Wait for Discord to start, or open Discord."
        Write-Host "2. Go to Settings > Vencord > Plugins and turn on LookHere."
        Write-Host "3. Go to Settings > Vencord > LookHere and set Relay URL to the address from the person who sent this package."
        Write-Host "4. Close Discord fully (also from the tray icon) and start it again."
        Write-Host ""
    }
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
