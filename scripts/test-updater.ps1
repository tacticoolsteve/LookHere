# -From: an already published LookHere.exe. Its updater then installs this build first, as it will for users.
param([string]$From)
$ErrorActionPreference="Stop"
Set-Location (Split-Path -Parent $PSScriptRoot)
if (Get-Process -Name LookHere -ErrorAction SilentlyContinue) { throw "Exit the launcher before the self-update test" }
$path=Join-Path $PWD ("release/swap-"+[guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $path | Out-Null
$exe=Join-Path $path "LookHere.exe"
$helper=Join-Path $path "LookHereUpdater.exe"
$stage=Join-Path $path "LookHere.next"
$new="release/bundle/LookHere.exe"
$hash=(Get-FileHash $new).Hash
# Windows can hold a program's file for a moment after the program has ended.
function Wait-Unused([string]$File) {
    for ($i=0; Test-Path $File; $i++) {
        try { [IO.File]::Open($File,"Open","ReadWrite","None").Dispose(); return }
        catch { if ($i -ge 50) { throw }; Start-Sleep -Milliseconds 200 }
    }
}
$oldLocal=$env:LOCALAPPDATA
$oldRoaming=$env:APPDATA
try {
    $env:LOCALAPPDATA=$path
    $env:APPDATA=$path
    $tests=@("success","interrupted","failed-launch")
    if ($From) { $tests=@("from-published")+$tests }
    foreach ($test in $tests) {
        foreach ($file in $exe,$helper,$stage) { Wait-Unused $file }
        Copy-Item $(if ($test -eq "from-published") {$From} else {$new}) $helper -Force
        Copy-Item $new $stage -Force
        $digest=$hash
        if ($test -eq "from-published") {
            Copy-Item $From $exe
        } elseif ($test -eq 'success') {
            if (!(Get-Item $stage).VersionInfo.ProductVersion.StartsWith((Get-Content package.json -Raw|ConvertFrom-Json).version)) {throw "Invalid staged version"}
            Set-Content -LiteralPath $exe -Value "old"
        } else {
            Set-Content -LiteralPath $stage -Value "truncated"
            if ($test -eq "failed-launch") {
                # A valid Windows executable that never acknowledges launcher readiness.
                Copy-Item release/assets/LookHereOverlay.exe $stage -Force
                $digest=(Get-FileHash $stage).Hash
            }
        }
        $job=Start-Process -FilePath $helper -WindowStyle Hidden -ArgumentList "--swap 2147483647 $digest" -PassThru
        if (!$job.WaitForExit(45000)) {throw "Updater did not exit"}
        if ((Get-FileHash $exe).Hash -ne $hash) {throw "Incorrect launcher after $test"}
        Start-Sleep -Milliseconds 1100
        $process=Get-Process -Name LookHere -ErrorAction SilentlyContinue | Where-Object Path -eq $exe | Select-Object -First 1
        if (!$process) {throw "No launcher running after $test"}
        if (!$process.CloseMainWindow() -or !$process.WaitForExit(10000)) {throw "Failed to close fixture"}
        Write-Host "PASS launcher swap $test"
    }
} catch {
    Get-ChildItem $path -Recurse -Filter *.log | Get-Content | Write-Host
    throw
} finally {
    $env:LOCALAPPDATA=$oldLocal
    $env:APPDATA=$oldRoaming
}
