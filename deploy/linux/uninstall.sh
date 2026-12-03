#!/bin/sh
# Removes the OpenGoTo service. Settings and skylines in /var/lib/opengoto are kept;
# delete that folder too to remove everything.
set -e
[ "$(id -u)" -eq 0 ] || { echo "Run it with sudo: sudo ./uninstall.sh"; exit 1; }
systemctl disable --now opengoto 2>/dev/null || true
rm -f /etc/systemd/system/opengoto.service
systemctl daemon-reload
rm -rf /opt/opengoto
echo "Removed. Your telescopes' settings are still in /var/lib/opengoto."
