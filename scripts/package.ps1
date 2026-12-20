param([switch]$SkipBuild,[switch]$TestSetup)
$ErrorActionPreference = "Stop"
Set-Location (Split-Path -Parent $PSScriptRoot)
$version = (Get-Content package.json -Raw | ConvertFrom-Json).version
$vc = "69557744dcd57933f60172bb725d8967eb2b1b9f"
if (!(Test-Path .vencord-ref)) {
    git clone https://github.com/Vendicated/Vencord.git .vencord-ref
    git -C .vencord-ref checkout $vc
}
if ((git -C .vencord-ref rev-parse HEAD) -ne $vc) { throw "Unexpected Vencord revision" }
if (!$SkipBuild) {
    npm run build:plugin -- --package
    if ($LASTEXITCODE) {throw "Plugin build failed"}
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
$cli="release/VencordInstallerCli.exe"
if (!(Test-Path $cli)) {
    Invoke-WebRequest https://github.com/Vencord/Installer/releases/download/v1.5.3/VencordInstallerCli.exe -OutFile $cli -UseBasicParsing
}
if ((Get-Digest $cli) -ne "5f980c10aaee7983843dbdc540c2d2a45bb6a266f9683635ce538bc9a9190643") { throw "Wrong Vencord installer digest" }
$plugin="release/plugin"
$bundle="release/bundle"
$out="release/assets"
foreach($folder in @($plugin,$bundle,$out)) {
    $dir=[IO.Path]::GetFullPath((Join-Path $PWD $folder))
    if (!(Split-Path -Parent $dir).Equals((Join-Path $PWD "release"))) {throw "Unsafe staging directory"}
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    New-Item -ItemType Directory -Path $dir | Out-Null
}
New-Item -ItemType Directory -Path "$plugin/dist","$plugin/Installer","$bundle/licenses" | Out-Null
foreach($name in @('patcher.js','preload.js','renderer.js','renderer.css','patcher.js.LEGAL.txt','renderer.js.LEGAL.txt')) {
    Copy-Item ".vencord-ref/dist/$name" "$plugin/dist"
}
$origin=(Get-Content plugin/production.json -Raw|ConvertFrom-Json).origin
foreach($name in @('patcher.js','renderer.js')) {
    $text=Get-Content "$plugin/dist/$name" -Raw
    if (!$text.Contains($origin) -or !$text.Contains('Updater Disabled: true')) {throw "Incompatible package build"}
}
Write-Utf8 "$plugin/dist/package.json" '{}'
Write-Utf8 "$plugin/lookhere.json" (@{version=$version;vencord=(Get-Content .vencord-ref/package.json -Raw | ConvertFrom-Json).version;commit=$vc}|ConvertTo-Json)
Copy-Item $cli "$plugin/Installer"
Copy-Item LICENSE "$bundle/licenses/LookHere.txt"
Copy-Item .vencord-ref/LICENSE "$bundle/licenses/Vencord.txt"
Copy-Item scripts/share/licenses/*.txt "$bundle/licenses"
Copy-Item "$bundle/licenses" "$plugin" -Recurse
Copy-Item release/launcher/LookHere.exe,overlay/dist/win-x64/LookHereOverlay.exe $bundle
& ./scripts/zip-folder.ps1 -Source $plugin -Destination "$bundle/Plugin.zip"
$components=[ordered]@{}
$files=[ordered]@{launcher="LookHere.exe";plugin="Plugin.zip";overlay="LookHereOverlay.exe"}
foreach($key in $files.Keys) {
    $file=$files[$key]
    $components[$key]=[ordered]@{version=$version;protocol=1;minLauncher="0.2.0";sha256=(Get-Digest "$bundle/$file");url="https://github.com/tacticoolsteve/LookHere/releases/download/v$version/$file"}
    Copy-Item "$bundle/$file" $out
}
Write-Utf8 "$bundle/manifest.json" ([ordered]@{version=$version;notes=[IO.File]::ReadAllText((Join-Path $PWD "RELEASE.md"), [Text.Encoding]::UTF8);components=$components}|ConvertTo-Json -Depth 6)
Copy-Item "$bundle/manifest.json" $out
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
    foreach ($file in $files.Values) {
        if ((Get-Digest "$dir/$file") -ne (Get-Digest "$bundle/$file")) {throw "Install mismatch"}
    }
    Write-Host "PASS isolated setup and installed file digests"
}
$lines=Get-ChildItem $out -File | Sort-Object Name | ForEach-Object { "$(Get-Digest $_.FullName)  $($_.Name)" }
$lines | Set-Content "$out/SHA256SUMS.txt" -Encoding ascii
Get-ChildItem $out
