# Builds the OpenGoTo server as one self-contained file per platform (no .NET install
# needed where it runs), with the install scripts next to it:
#   artifacts/server/<runtime>/
# Runtimes: linux-arm64 (Raspberry Pi 4/5 with a 64-bit OS), linux-x64, osx-arm64, osx-x64, win-x64.
#   ./tools/publish-server.ps1                      # all of them
#   ./tools/publish-server.ps1 -Runtime linux-arm64 # just the Pi
#   ./tools/publish-server.ps1 -Version 0.2.0       # a release (release.yml passes the tag); without it, 0.0.0-dev
param([string[]] $Runtime = @("linux-arm64", "linux-x64", "osx-arm64", "win-x64"), [string] $Version)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
foreach ($rid in $Runtime) {
    $out = Join-Path $root "artifacts/server/$rid"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    $versionArgs = @(if ($Version) { "-p:Version=$($Version.TrimStart('v'))" })
    dotnet publish (Join-Path $root "src/OpenGoTo.Server") -c Release -r $rid --self-contained @versionArgs `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $out
    if ($LASTEXITCODE -ne 0) { throw "Publishing for $rid failed." }
    if ($rid -like "linux-*") { Copy-Item (Join-Path $root "deploy/linux/*") $out }
    if ($rid -like "win-*") { Copy-Item (Join-Path $root "deploy/windows/*") $out }
    Remove-Item (Join-Path $out "web.config") -ErrorAction SilentlyContinue # for IIS, which this does not use
    Write-Host "Built $out"
}
