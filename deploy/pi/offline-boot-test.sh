#!/usr/bin/env bash
# Offline boot test (plan/phases/phase-2-weather-touch-admin.md § 2.10).
#
# Reboots the Pi with Wi-Fi held down for MINUTES (default 35, longer than the 30 min it takes the weather
# tile to go stale), then reconnects by itself. Expected on the panel:
#   - from the first frame: weather from weather-cache.json, the clock showing NOT SYNCED;
#   - after ~30 min without a fetch: the weather stale badge;
#   - after MINUTES: Wi-Fi back, NOT SYNCED and the stale badge clear within a minute or two.
#
# Safe by construction: the one-shot unit disables itself before it does anything, and it only uses runtime
# nmcli settings, so a power cycle at any point boots normally with Wi-Fi.
#
# Usage (on the Pi):  sudo bash offline-boot-test.sh [MINUTES]
set -euo pipefail
MINUTES="${1:-35}"
DEV="${DEV:-wlan0}"
UNIT=/etc/systemd/system/deskdash-offline-test.service

cat > "$UNIT" <<EOF
[Unit]
Description=DeskDashboard offline boot test (${MINUTES} min without Wi-Fi)
After=NetworkManager.service
Before=deskdashboard.service

[Service]
Type=simple
ExecStartPre=/bin/systemctl disable deskdash-offline-test.service
ExecStartPre=/usr/bin/nmcli device set ${DEV} autoconnect no
ExecStartPre=-/usr/bin/nmcli device disconnect ${DEV}
ExecStart=/bin/sleep $((MINUTES * 60))
ExecStopPost=/usr/bin/nmcli device set ${DEV} autoconnect yes
ExecStopPost=-/usr/bin/nmcli device connect ${DEV}
ExecStopPost=/bin/rm -f ${UNIT}

[Install]
WantedBy=multi-user.target
EOF

systemctl daemon-reload
systemctl enable deskdash-offline-test.service
echo "Rebooting offline for ${MINUTES} min. Wi-Fi (and SSH) come back on their own."
sync
systemctl reboot
