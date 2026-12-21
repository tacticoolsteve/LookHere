param([switch]$SkipBuild,[switch]$TestSetup)
$ErrorActionPreference = "Stop"
Set-Location (Split-Path -Parent $PSScriptRoot)
$version = (Get-Content package.json -Raw | ConvertFrom-Json).version
if (!$SkipBuild) {
    # Standalone overlay asset for legacy updater compatibility only.
    npm run build:overlay
    if ($LASTEXITCODE) {throw "Overlay build failed"}
    dotnet publish desktop -c Release -r win-x64 --self-contained -o release/launcher
    if ($LASTEXITCODE) {throw "Launcher build failed"}
}
# Windows PowerShell can inherit only the PowerShell 7 module paths via npm.
if ($PSVersionTable.PSEdition -eq "Desktop" -and !(Get-Command Get-FileHash -ErrorAction SilentlyContinue)) {
    Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Utility"
}
function Get-Digest($path) { (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant() }
function Write-Utf8($path,$value) { [IO.File]::WriteAllText((Join-Path $PWD $path), $value, [Text.UTF8Encoding]::new($false)) }
$plugin="release/transition"
$bundle="release/bundle"
$out="release/assets"
foreach($folder in @($plugin,$bundle,$out)) {
    $dir=[IO.Path]::GetFullPath((Join-Path $PWD $folder))
    if (!(Split-Path -Parent $dir).Equals((Join-Path $PWD "release"))) {throw "Unsafe staging directory"}
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    New-Item -ItemType Directory -Path $dir | Out-Null
}
New-Item -ItemType Directory -Path "$bundle/licenses" | Out-Null
Copy-Item LICENSE "$bundle/licenses/LookHere.txt"
Copy-Item scripts/share/licenses/*.txt "$bundle/licenses"
Copy-Item release/launcher/LookHere.exe $bundle
Copy-Item "$bundle/LookHere.exe",overlay/dist/win-x64/LookHereOverlay.exe $out
# Pre-0.4 launchers validate all three asset names before offering the app update.
Write-Utf8 "$plugin/README.txt" "LookHere is now standalone. Update Launcher only. No plugin is included."
& ./scripts/zip-folder.ps1 -Source $plugin -Destination "$out/Plugin.zip"
$components=[ordered]@{}
$files=[ordered]@{launcher="LookHere.exe";plugin="Plugin.zip";overlay="LookHereOverlay.exe"}
foreach($key in $files.Keys) {
    $file=$files[$key]
    $componentVersion = if ($key -eq "plugin") { "0.0.0" } else { $version }
    $components[$key]=[ordered]@{version=$componentVersion;protocol=1;minLauncher="0.2.0";sha256=(Get-Digest "$out/$file");url="https://github.com/tacticoolsteve/LookHere/releases/download/v$version/$file"}
}
Write-Utf8 "$out/manifest.json" ([ordered]@{version=$version;notes=[IO.File]::ReadAllText((Join-Path $PWD "RELEASE.md"), [Text.Encoding]::UTF8);components=$components}|ConvertTo-Json -Depth 6)
& ./scripts/zip-folder.ps1 -Source $bundle -Destination "$out/LookHere-Portable.zip"
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe","${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (!$iscc) { $iscc=(Get-Command ISCC.exe).Source }
& $iscc /Qp "/DVersion=$version" scripts/setup.iss
if ($LASTEXITCODE) {throw "Setup build failed"}
if ($TestSetup) {
    & $iscc /Qp /DFixture "/DVersion=$version" "/O$PWD\release" /FFixture scripts/setup.iss
    if ($LASTEXITCODE) {throw "Fixture build failed"}
    $dir=Join-Path $PWD ("release/setup-" + [guid]::NewGuid().ToString("N"))
    $process=Start-Process -FilePath "release/Fixture.exe" -WindowStyle Hidden -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$dir`"" -PassThru -Wait
    if ($process.ExitCode) {throw "Silent installation failed"}
    foreach ($file in @("LookHere.exe")) {
        if ((Get-Digest "$dir/$file") -ne (Get-Digest "$bundle/$file")) {throw "Install mismatch"}
    }
    Write-Host "PASS isolated setup and installed file digests"
}
$lines=Get-ChildItem $out -File | Sort-Object Name | ForEach-Object { "$(Get-Digest $_.FullName)  $($_.Name)" }
$lines | Set-Content "$out/SHA256SUMS.txt" -Encoding ascii
Get-ChildItem $out
