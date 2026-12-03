# Installs (or updates) the OpenGoTo server as a Windows service. Run in an elevated
# PowerShell from the folder made by tools/publish-server.ps1 for win-x64:
#   .\install-service.ps1
$ErrorActionPreference = "Stop"
$name = "OpenGoTo"
$target = Join-Path $env:ProgramFiles "OpenGoTo Server"
$data = Join-Path $env:ProgramData "OpenGoTo"

if (Get-Service $name -ErrorAction SilentlyContinue) { Stop-Service $name; sc.exe delete $name | Out-Null; Start-Sleep 2 }

# The project used to be called Celestron Manager: replace that service, keeping its telescopes and settings.
if (Get-Service "CelestronManager" -ErrorAction SilentlyContinue) {
    Write-Host "Replacing the old Celestron Manager service (your settings are kept)..."
    Stop-Service "CelestronManager"; sc.exe delete "CelestronManager" | Out-Null; Start-Sleep 2
    Remove-NetFirewallRule -DisplayName "Celestron Manager" -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $env:ProgramFiles "Celestron Manager Server") -Recurse -Force -ErrorAction SilentlyContinue
    $oldData = Join-Path $env:ProgramData "CelestronManager"
    if ((Test-Path $oldData) -and -not (Test-Path $data)) { Move-Item $oldData $data }
}
New-Item -ItemType Directory -Force $target, $data | Out-Null
# The data folder holds the admin key and the certificate authority's key: only the service (SYSTEM)
# and administrators may read it, not every user of this computer as ProgramData allows by default.
icacls $data /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" /T /Q | Out-Null
Copy-Item (Join-Path $PSScriptRoot "opengoto-server.exe") $target -Force
$exe = Join-Path $target "opengoto-server.exe"
New-Service -Name $name -DisplayName "OpenGoTo" -Description "Telescope control server (browser UI and phone remote)" `
    -BinaryPathName "`"$exe`" --data `"$data`"" -StartupType Automatic | Out-Null
Start-Service $name

for ($i = 0; $i -lt 30 -and -not (Test-Path "$data\server.json"); $i++) { Start-Sleep 1 }
$config = Get-Content "$data\server.json" | ConvertFrom-Json
New-NetFirewallRule -DisplayName "OpenGoTo" -Direction Inbound -Protocol TCP -LocalPort $config.HttpsPort -Action Allow -Profile Private -ErrorAction SilentlyContinue | Out-Null
Write-Host "OpenGoTo is running."
Write-Host "On this computer: http://localhost:$($config.HttpPort)/#admin=$($config.AdminKey)"
Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike "127.*" -and $_.IPAddress -notlike "169.254.*" } | ForEach-Object {
    Write-Host "On the network:   https://$($_.IPAddress):$($config.HttpsPort)/#admin=$($config.AdminKey)"
}
