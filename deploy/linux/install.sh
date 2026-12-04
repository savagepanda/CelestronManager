#!/bin/sh
# Installs (or updates) the OpenGoTo server as a systemd service.
# Run from the folder made by tools/publish-server.ps1 for linux-x64 or linux-arm64:
#   sudo ./install.sh
set -e
[ "$(id -u)" -eq 0 ] || { echo "Run it with sudo: sudo ./install.sh"; exit 1; }
HERE=$(cd "$(dirname "$0")" && pwd)
DATA=/var/lib/opengoto

# The project used to be called Celestron Manager: replace that service, keeping its telescopes and settings.
if [ -f /etc/systemd/system/celestron-manager.service ]; then
  echo "Replacing the old celestron-manager service (your settings are kept)..."
  systemctl disable --now celestron-manager 2>/dev/null || true
  rm -f /etc/systemd/system/celestron-manager.service
  rm -rf /opt/celestron-manager
  if [ -d /var/lib/celestron-manager ] && [ ! -e "$DATA" ]; then mv /var/lib/celestron-manager "$DATA"; fi
fi

if ! id opengoto >/dev/null 2>&1; then
  useradd --system --home-dir "$DATA" --shell /usr/sbin/nologin opengoto
fi
if getent group dialout >/dev/null; then usermod -aG dialout opengoto; fi
install -d -o opengoto -g opengoto -m 750 "$DATA"
chown -R opengoto:opengoto "$DATA"
# The service owns its program folder, so "Update now" on the server page can swap in a new version
# (checked against OpenGoTo's release signing key first).
install -d -o opengoto -g opengoto /opt/opengoto
chown opengoto:opengoto /opt/opengoto # also when an older install.sh made it root's
systemctl stop opengoto 2>/dev/null || true
install -o opengoto -g opengoto -m 755 "$HERE/opengoto-server" /opt/opengoto/
install -m 644 "$HERE/opengoto.service" /etc/systemd/system/
systemctl daemon-reload
systemctl enable --now opengoto

# The server writes its settings (with the admin key) the first time it starts.
for i in $(seq 1 30); do [ -f "$DATA/server.json" ] && break; sleep 1; done
KEY=$(sed -n 's/.*"AdminKey": *"\([^"]*\)".*/\1/p' "$DATA/server.json")
PORT=$(sed -n 's/.*"HttpsPort": *\([0-9]*\).*/\1/p' "$DATA/server.json")
echo
echo "OpenGoTo is running. Open the server page from a computer or phone on the same network:"
for ip in $(hostname -I 2>/dev/null); do
  case "$ip" in *:*) ;; *) echo "  https://$ip:${PORT:-8743}/#admin=$KEY" ;; esac
done
echo
echo "The browser warns about the certificate the first time (the server makes its own): continue to the page."
echo "If a firewall is on, open the port:  sudo ufw allow ${PORT:-8743}/tcp"
echo "Logs:  journalctl -u opengoto -f"
