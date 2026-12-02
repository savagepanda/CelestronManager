#!/bin/sh
# Removes the Celestron Manager service. Settings and skylines in /var/lib/celestron-manager are kept;
# delete that folder too to remove everything.
set -e
[ "$(id -u)" -eq 0 ] || { echo "Run it with sudo: sudo ./uninstall.sh"; exit 1; }
systemctl disable --now celestron-manager 2>/dev/null || true
rm -f /etc/systemd/system/celestron-manager.service
systemctl daemon-reload
rm -rf /opt/celestron-manager
echo "Removed. Your telescopes' settings are still in /var/lib/celestron-manager."
