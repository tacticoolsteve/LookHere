$ErrorActionPreference="Stop"
Set-Location (Split-Path -Parent $PSScriptRoot)
if (Get-Process -Name LookHere -ErrorAction SilentlyContinue) { throw "Exit the launcher before the self-update test" }
$path=Join-Path $PWD ("release/swap-"+[guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $path | Out-Null
$exe=Join-Path $path "LookHere.exe"
$helper=Join-Path $path "LookHereUpdater.exe"
$stage=Join-Path $path "LookHere.next"
Copy-Item release/bundle/LookHere.exe $helper
Copy-Item $helper $exe
$hash=(Get-FileHash $helper).Hash
$oldLocal=$env:LOCALAPPDATA
$oldRoaming=$env:APPDATA
try {
    $env:LOCALAPPDATA=$path
    $env:APPDATA=$path
    foreach ($test in @("success","interrupted","failed-launch")) {
        if (!(Test-Path $helper)) { Copy-Item release/bundle/LookHere.exe $helper }
        Copy-Item $helper $stage
        $digest=$hash
        if ($test -eq 'success') {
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
} finally {
    $env:LOCALAPPDATA=$oldLocal
    $env:APPDATA=$oldRoaming
}
