param(
    [ValidateSet("win-x64")]
    [string]$Runtime = "win-x64",
    [switch]$FrameworkDependent
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "overlay\LookHereOverlay\LookHereOverlay.csproj"
$output = Join-Path $root "overlay\dist\$Runtime"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error "The .NET SDK is required to build the overlay. Install .NET 10 SDK from https://dot.net"
    exit 1
}

New-Item -ItemType Directory -Force -Path $output | Out-Null

if ($FrameworkDependent) {
    Write-Host "Publishing framework-dependent overlay (needs .NET 10 Desktop Runtime)..."
    dotnet publish $project -c Release -r $Runtime --self-contained false -p:DebugType=None -p:DebugSymbols=false -o $output
} else {
    Write-Host "Publishing self-contained single-file overlay for $Runtime (no .NET install needed on the target PC)..."
    dotnet publish $project -c Release -r $Runtime --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None -p:DebugSymbols=false -o $output
}

if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet publish failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

Get-ChildItem -Path $output -Filter "*.pdb" -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

$exe = Join-Path $output "LookHereOverlay.exe"
if (-not (Test-Path $exe)) {
    Write-Error "Build finished but $exe was not found."
    exit 1
}

$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Overlay built: $exe ($size MB)"
Write-Host "Install it with: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\install-overlay.ps1"
