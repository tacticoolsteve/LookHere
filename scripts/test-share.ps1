$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
$version = (Get-Content -Raw (Join-Path $root "package.json") | ConvertFrom-Json).version
$pluginZip = Join-Path $root "release\LookHere-$version-Plugin-win64.zip"
$overlayZip = Join-Path $root "release\LookHere-$version-Overlay-win64.zip"
$overlayExe = Join-Path $root "overlay\dist\win-x64\LookHereOverlay.exe"

function Assert-True($Condition, $Message) {
    if (-not $Condition) { throw "Assertion failed: $Message" }
}

function Expand-Zip($Zip, $Destination) {
    if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
    [System.IO.Compression.ZipFile]::ExtractToDirectory($Zip, $Destination)
}

function Invoke-CmdWrapper([string]$CmdPath) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "cmd.exe"
    $psi.Arguments = '/d /c ""' + $CmdPath + '""'
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.WorkingDirectory = Split-Path -Parent $CmdPath
    $process = [System.Diagnostics.Process]::Start($psi)
    $process.StandardInput.WriteLine()
    $process.StandardInput.Close()
    $stdout = $process.StandardOutput.ReadToEnd()
    $stderr = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) {
        Write-Host $stdout
        Write-Host $stderr
    }
    return $process.ExitCode
}

foreach ($zip in @($pluginZip, $overlayZip)) {
    Assert-True (Test-Path -LiteralPath $zip) "zip not found: $zip. Run npm run build:share first."
}

# A fake LOCALAPPDATA keeps the real Discord install out of this test.
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("lookhere-share-test-" + [Guid]::NewGuid().ToString("N"))
$fakeLocal = Join-Path $tempRoot "LocalAppData"
$fakeAppData = Join-Path $tempRoot "AppData"
$resources = Join-Path $fakeLocal "Discord\app-1.0.9999\resources"
$originalAsarText = "fake original app.asar"
$appAsar = Join-Path $resources "app.asar"
$savedAsar = Join-Path $resources "_app.asar"
$marker = "LookHere\\Vencord\\dist\\patcher.js"

New-Item -ItemType Directory -Force -Path $resources, $fakeAppData | Out-Null
[System.IO.File]::WriteAllText($appAsar, $originalAsarText, [System.Text.Encoding]::ASCII)

# Existing Vencord settings must be kept when the installer turns LookHere on.
$existingSettingsDir = Join-Path $fakeAppData "Vencord\settings"
New-Item -ItemType Directory -Force -Path $existingSettingsDir | Out-Null
$existingSettingsFile = Join-Path $existingSettingsDir "settings.json"
[System.IO.File]::WriteAllText($existingSettingsFile, '{"plugins":{"OtherPlugin":{"enabled":true,"note":"keep"},"LookHere":{"holdHotkey":"KeyP"}}}', [System.Text.Encoding]::ASCII)

$pluginDir = Join-Path $tempRoot "plugin folder"
$overlayDir = Join-Path $tempRoot "overlay folder"
Expand-Zip $pluginZip $pluginDir
Expand-Zip $overlayZip $overlayDir

$relayUrl = ""
$relayFile = Join-Path $pluginDir "relay-url.txt"
if (Test-Path -LiteralPath $relayFile) {
    $relayUrl = [System.IO.File]::ReadAllText($relayFile).Trim()
    Assert-True ($relayUrl -match '^https?://[^\s]+$') "relay-url.txt is not a valid http(s) URL: $relayUrl"
    Assert-True ((Get-Content -Raw (Join-Path $pluginDir "README.txt")) -match "relay-url\.txt") "README.txt does not explain relay-url.txt"
}

$pluginFiles = @(
    "Install LookHere.cmd",
    "Uninstall LookHere.cmd",
    "install-lookhere.ps1",
    "uninstall-lookhere.ps1",
    "README.txt",
    "payload\dist\patcher.js",
    "payload\dist\renderer.js",
    "payload\dist\renderer.css",
    "payload\dist\preload.js",
    "payload\dist\package.json",
    "payload\installer\VencordInstallerCli.exe",
    "payload\licenses\LookHere-LICENSE.txt",
    "payload\licenses\Vencord-LICENSE.txt",
    "payload\licenses\Vencord-Installer-LICENSE.txt"
)
foreach ($file in $pluginFiles) {
    Assert-True (Test-Path -LiteralPath (Join-Path $pluginDir $file)) "missing in plugin zip: $file"
}
foreach ($file in @("Install Overlay.cmd", "install-overlay.ps1", "README.txt", "LookHereOverlay.exe")) {
    Assert-True (Test-Path -LiteralPath (Join-Path $overlayDir $file)) "missing in overlay zip: $file"
}
Assert-True ((Get-Content -Raw (Join-Path $pluginDir "payload\dist\package.json")) -eq "{}") "dist\package.json must be {}"
Assert-True (-not (Test-Path -LiteralPath (Join-Path $pluginDir "payload\dist\renderer.js.map"))) "source map should not be in the package"
Assert-True (-not (Test-Path -LiteralPath (Join-Path $pluginDir "payload\LookHereOverlay.exe"))) "overlay exe should not be in the plugin zip"
foreach ($cmdFile in @("Install LookHere.cmd", "Uninstall LookHere.cmd")) {
    $cmdText = [System.IO.File]::ReadAllText((Join-Path $pluginDir $cmdFile))
    Assert-True ($cmdText.Contains("`r`n")) "$cmdFile must use CRLF line endings"
}
$overlayCmdText = [System.IO.File]::ReadAllText((Join-Path $overlayDir "Install Overlay.cmd"))
Assert-True ($overlayCmdText.Contains("`r`n")) "Install Overlay.cmd must use CRLF line endings"

$oldLocal = $env:LOCALAPPDATA
$oldAppData = $env:APPDATA
try {
    $env:LOCALAPPDATA = $fakeLocal
    $env:APPDATA = $fakeAppData

    $installScript = Join-Path $pluginDir "install-lookhere.ps1"
    $uninstallScript = Join-Path $pluginDir "uninstall-lookhere.ps1"
    $overlayScript = Join-Path $overlayDir "install-overlay.ps1"
    $installCmd = Join-Path $pluginDir "Install LookHere.cmd"
    $uninstallCmd = Join-Path $pluginDir "Uninstall LookHere.cmd"
    $dest = Join-Path $fakeLocal "LookHere\Vencord"
    $installedOverlay = Join-Path $fakeLocal "LookHere\LookHereOverlay.exe"

    # 1. Install with the PowerShell script.
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript
    Assert-True ($LASTEXITCODE -eq 0) "install exit code $LASTEXITCODE"
    foreach ($file in @("dist\patcher.js", "dist\renderer.js", "dist\renderer.css", "dist\preload.js", "dist\package.json", "Installer\VencordInstallerCli.exe")) {
        Assert-True (Test-Path -LiteralPath (Join-Path $dest $file)) "installed file missing: $file"
    }
    $patched = [System.IO.File]::ReadAllText($appAsar)
    Assert-True ($patched.Contains($marker)) "app.asar does not load the installed patcher: $patched"
    Assert-True ($patched.Contains($dest.Replace("\", "\\"))) "app.asar does not point at the install folder"
    Assert-True (Test-Path -LiteralPath $savedAsar) "backup _app.asar missing after install"
    Assert-True ([System.IO.File]::ReadAllText($savedAsar) -eq $originalAsarText) "backup _app.asar changed after install"
    if ($relayUrl) {
        $destSettings = [System.IO.File]::ReadAllText((Join-Path $dest "settings\settings.json")) | ConvertFrom-Json
        Assert-True ($destSettings.plugins.LookHere.enabled -eq $true) "installer did not enable LookHere in the install folder settings"
        Assert-True ($destSettings.plugins.LookHere.relayUrl -eq $relayUrl) "installer did not set the relay URL in the install folder settings"
        $appDataSettings = [System.IO.File]::ReadAllText($existingSettingsFile) | ConvertFrom-Json
        Assert-True ($appDataSettings.plugins.LookHere.enabled -eq $true) "installer did not enable LookHere in APPDATA settings"
        Assert-True ($appDataSettings.plugins.LookHere.relayUrl -eq $relayUrl) "installer did not set the relay URL in APPDATA settings"
        Assert-True ($appDataSettings.plugins.LookHere.holdHotkey -eq "KeyP") "installer overwrote an existing LookHere setting"
        Assert-True ($appDataSettings.plugins.OtherPlugin.note -eq "keep") "installer removed another plugin's settings"
        Assert-True (Test-Path -LiteralPath (Join-Path $existingSettingsDir "settings.json.lookhere-backup")) "installer did not back up existing settings"
    }

    # 2. A second install must work when Discord is already patched.
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript
    Assert-True ($LASTEXITCODE -eq 0) "second install exit code $LASTEXITCODE"
    Assert-True ([System.IO.File]::ReadAllText($appAsar).Contains($marker)) "app.asar is wrong after second install"
    Assert-True ([System.IO.File]::ReadAllText($savedAsar) -eq $originalAsarText) "backup _app.asar changed after second install"

    # 3. Overlay install copies the same exe.
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $overlayScript
    Assert-True ($LASTEXITCODE -eq 0) "overlay install exit code $LASTEXITCODE"
    Assert-True (Test-Path -LiteralPath $installedOverlay) "overlay exe was not copied"
    Assert-True ((Get-FileHash -LiteralPath $installedOverlay).Hash -eq (Get-FileHash -LiteralPath $overlayExe).Hash) "installed overlay exe differs"

    # 4. Uninstall restores Discord and removes the files.
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $uninstallScript
    Assert-True ($LASTEXITCODE -eq 0) "uninstall exit code $LASTEXITCODE"
    Assert-True ([System.IO.File]::ReadAllText($appAsar) -eq $originalAsarText) "app.asar was not restored"
    Assert-True (-not (Test-Path -LiteralPath $savedAsar)) "_app.asar still exists after uninstall"
    Assert-True (-not (Test-Path -LiteralPath $dest)) "installed Vencord folder still exists"
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $fakeLocal "LookHere"))) "LookHere folder still exists"

    # 5. The double-click wrappers must work from a folder whose path has spaces.
    Assert-True ((Invoke-CmdWrapper $installCmd) -eq 0) "Install LookHere.cmd failed"
    Assert-True (Test-Path -LiteralPath (Join-Path $dest "dist\patcher.js")) "cmd install did not copy files"
    Assert-True ([System.IO.File]::ReadAllText($appAsar).Contains($marker)) "cmd install did not patch app.asar"
    Assert-True ((Invoke-CmdWrapper $installCmd) -eq 0) "second Install LookHere.cmd failed"
    Assert-True ((Invoke-CmdWrapper $uninstallCmd) -eq 0) "Uninstall LookHere.cmd failed"
    Assert-True ([System.IO.File]::ReadAllText($appAsar) -eq $originalAsarText) "cmd uninstall did not restore app.asar"
    Assert-True (-not (Test-Path -LiteralPath $dest)) "cmd uninstall left the Vencord folder"

    # 6. After a simulated Discord update, uninstall skips the unpatch and cleans up.
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript
    Assert-True ($LASTEXITCODE -eq 0) "reinstall before update test failed"
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $overlayScript
    Assert-True ($LASTEXITCODE -eq 0) "overlay install before update test failed"
    $updatedAsarText = "new vanilla app.asar after update"
    [System.IO.File]::WriteAllText($appAsar, $updatedAsarText, [System.Text.Encoding]::ASCII)
    Remove-Item -LiteralPath $savedAsar -Force
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $uninstallScript
    Assert-True ($LASTEXITCODE -eq 0) "uninstall after update exit code $LASTEXITCODE"
    Assert-True ([System.IO.File]::ReadAllText($appAsar) -eq $updatedAsarText) "uninstall after update changed app.asar"
    Assert-True (-not (Test-Path -LiteralPath $dest)) "uninstall after update left the Vencord folder"
    Assert-True (-not (Test-Path -LiteralPath $installedOverlay)) "uninstall after update left the overlay exe"

    # 7. Uninstall with nothing installed is a clean no-op.
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $uninstallScript
    Assert-True ($LASTEXITCODE -eq 0) "uninstall without install exit code $LASTEXITCODE"
    Assert-True ([System.IO.File]::ReadAllText($appAsar) -eq $updatedAsarText) "uninstall without install changed app.asar"

    # 8. Install must stop before copying when Discord has no app.asar.
    $emptyLocal = Join-Path $tempRoot "EmptyLocal"
    New-Item -ItemType Directory -Force -Path (Join-Path $emptyLocal "Discord") | Out-Null
    $env:LOCALAPPDATA = $emptyLocal
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript | Out-Null
    Assert-True ($LASTEXITCODE -ne 0) "install should fail when Discord has no app.asar"
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $emptyLocal "LookHere\Vencord"))) "failed pre-check copied files"

    # 9. Canary-only install and uninstall use the Canary branch.
    $canaryLocal = Join-Path $tempRoot "CanaryLocal"
    $canaryResources = Join-Path $canaryLocal "DiscordCanary\app-1.0.9999\resources"
    New-Item -ItemType Directory -Force -Path $canaryResources | Out-Null
    $canaryAsar = Join-Path $canaryResources "app.asar"
    [System.IO.File]::WriteAllText($canaryAsar, $originalAsarText, [System.Text.Encoding]::ASCII)
    $env:LOCALAPPDATA = $canaryLocal
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript
    Assert-True ($LASTEXITCODE -eq 0) "canary install exit code $LASTEXITCODE"
    Assert-True ([System.IO.File]::ReadAllText($canaryAsar).Contains($marker)) "canary app.asar was not patched"
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $uninstallScript
    Assert-True ($LASTEXITCODE -eq 0) "canary uninstall exit code $LASTEXITCODE"
    Assert-True ([System.IO.File]::ReadAllText($canaryAsar) -eq $originalAsarText) "canary app.asar was not restored"
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $canaryLocal "LookHere"))) "canary uninstall left LookHere files"
    $env:LOCALAPPDATA = $fakeLocal
} finally {
    $env:LOCALAPPDATA = $oldLocal
    $env:APPDATA = $oldAppData
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "Share package tests passed." -ForegroundColor Green
