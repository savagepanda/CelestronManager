#!/bin/sh
# Installs (or updates) the Celestron Manager server as a systemd service.
# Run from the folder made by tools/publish-server.ps1 for linux-x64 or linux-arm64:
#   sudo ./install.sh
set -e
[ "$(id -u)" -eq 0 ] || { echo "Run it with sudo: sudo ./install.sh"; exit 1; }
HERE=$(cd "$(dirname "$0")" && pwd)
DATA=/var/lib/celestron-manager

if ! id celestron >/dev/null 2>&1; then
  useradd --system --home-dir "$DATA" --shell /usr/sbin/nologin celestron
fi
if getent group dialout >/dev/null; then usermod -aG dialout celestron; fi
install -d -o celestron -g celestron -m 750 "$DATA"
install -d /opt/celestron-manager
systemctl stop celestron-manager 2>/dev/null || true
install -m 755 "$HERE/celestron-manager-server" /opt/celestron-manager/
install -m 644 "$HERE/celestron-manager.service" /etc/systemd/system/
systemctl daemon-reload
systemctl enable --now celestron-manager

# The server writes its settings (with the admin key) the first time it starts.
for i in $(seq 1 30); do [ -f "$DATA/server.json" ] && break; sleep 1; done
KEY=$(sed -n 's/.*"AdminKey": *"\([^"]*\)".*/\1/p' "$DATA/server.json")
PORT=$(sed -n 's/.*"HttpsPort": *\([0-9]*\).*/\1/p' "$DATA/server.json")
echo
echo "Celestron Manager is running. Open the server page from a computer or phone on the same network:"
for ip in $(hostname -I 2>/dev/null); do
  case "$ip" in *:*) ;; *) echo "  https://$ip:${PORT:-8743}/#admin=$KEY" ;; esac
done
echo
echo "The browser warns about the certificate the first time (the server makes its own): continue to the page."
echo "If a firewall is on, open the port:  sudo ufw allow ${PORT:-8743}/tcp"
echo "Logs:  journalctl -u celestron-manager -f"
