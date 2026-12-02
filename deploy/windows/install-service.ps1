# Installs (or updates) the Celestron Manager server as a Windows service. Run in an elevated
# PowerShell from the folder made by tools/publish-server.ps1 for win-x64:
#   .\install-service.ps1
$ErrorActionPreference = "Stop"
$name = "CelestronManager"
$target = Join-Path $env:ProgramFiles "Celestron Manager Server"
$data = Join-Path $env:ProgramData "CelestronManager"

if (Get-Service $name -ErrorAction SilentlyContinue) { Stop-Service $name; sc.exe delete $name | Out-Null; Start-Sleep 2 }
New-Item -ItemType Directory -Force $target, $data | Out-Null
Copy-Item (Join-Path $PSScriptRoot "celestron-manager-server.exe") $target -Force
$exe = Join-Path $target "celestron-manager-server.exe"
New-Service -Name $name -DisplayName "Celestron Manager" -Description "Telescope control server (browser UI and phone remote)" `
    -BinaryPathName "`"$exe`" --data `"$data`"" -StartupType Automatic | Out-Null
Start-Service $name

for ($i = 0; $i -lt 30 -and -not (Test-Path "$data\server.json"); $i++) { Start-Sleep 1 }
$config = Get-Content "$data\server.json" | ConvertFrom-Json
New-NetFirewallRule -DisplayName "Celestron Manager" -Direction Inbound -Protocol TCP -LocalPort $config.HttpsPort -Action Allow -Profile Private -ErrorAction SilentlyContinue | Out-Null
Write-Host "Celestron Manager is running."
Write-Host "On this computer: http://localhost:$($config.HttpPort)/#admin=$($config.AdminKey)"
Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike "127.*" -and $_.IPAddress -notlike "169.254.*" } | ForEach-Object {
    Write-Host "On the network:   https://$($_.IPAddress):$($config.HttpsPort)/#admin=$($config.AdminKey)"
}
