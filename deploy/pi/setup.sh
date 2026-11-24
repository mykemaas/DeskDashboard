#!/usr/bin/env bash
# DeskDashboard Pi bootstrap (plan/02-raspberry-pi-setup.md steps 2-9). Idempotent: safe to re-run.
#
# Usage, from the dev PC (deploy.ps1 -FirstTime does this for you):
#   scp -r deploy/pi pi@deskdash.local:~/deskdash-setup
#   ssh -t pi@deskdash.local 'sudo bash ~/deskdash-setup/setup.sh'
#
# Options (environment variables):
#   DEPLOY_USER=pi             user that deploys (owns /opt/deskdashboard, may restart the service). Default: $SUDO_USER
#   ROTATE=90                  console rotation in cmdline.txt (90 or 270, depending on how the panel is mounted)
#   SKIP_DISPLAY_CONFIG=1      don't touch config.txt / cmdline.txt (e.g. if you've tuned them by hand)
#   TOUCH_MATRIX="0 -1 1 1 0 0"  install the libinput calibration udev rule (rotation strategy B only)
#   DISABLE_BLUETOOTH=1        turn Bluetooth off
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_USER="${DEPLOY_USER:-${SUDO_USER:-pi}}"
ROTATE="${ROTATE:-90}"
SERVICE_USER=deskdashboard
REBOOT_NEEDED=0

say()  { printf '\n\033[1;36m== %s\033[0m\n' "$*"; }
note() { printf '   %s\n' "$*"; }

if [[ $EUID -ne 0 ]]; then
    echo "Run with sudo: sudo bash $0" >&2
    exit 1
fi
if ! id "$DEPLOY_USER" >/dev/null 2>&1; then
    echo "Deploy user '$DEPLOY_USER' doesn't exist. Set DEPLOY_USER=..." >&2
    exit 1
fi

# ---------------------------------------------------------------- packages
say "Packages"
export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
# libicu: .NET globalization (time zones by IANA id, culture data). Pick whatever version this release ships.
ICU_PKG="$(apt-cache search --names-only '^libicu[0-9]+$' | awk '{print $1}' | sort -V | tail -1)"
apt-get install -y -qq \
    libgbm1 libegl1 libgles2 libdrm2 libinput10 libudev1 \
    libfontconfig1 fonts-dejavu-core \
    ${ICU_PKG:+"$ICU_PKG"} \
    libinput-tools evtest gpiod rsync
note "installed (ICU package: ${ICU_PKG:-none found})"

# ---------------------------------------------------------------- display config
BOOT=/boot/firmware
[[ -d $BOOT ]] || BOOT=/boot
if [[ "${SKIP_DISPLAY_CONFIG:-0}" != 1 ]]; then
    say "Display config ($BOOT)"
    CONFIG="$BOOT/config.txt"
    if grep -q '^hdmi_timings=320 ' "$CONFIG" && ! grep -q '# >>> deskdashboard >>>' "$CONFIG"; then
        note "config.txt already has a hand-added panel block; leaving it alone"
    elif ! grep -q '# >>> deskdashboard >>>' "$CONFIG"; then
        cp -n "$CONFIG" "$CONFIG.deskdash-orig"
        cat >>"$CONFIG" <<'EOF'

# >>> deskdashboard >>>
# Waveshare 11.9" HDMI LCD (320x1480). Timings from Waveshare's wiki. Managed by deploy/pi/setup.sh.
hdmi_force_hotplug=1
max_framebuffer_height=1480
hdmi_group=2
hdmi_mode=87
hdmi_timings=320 0 80 16 32 1480 0 16 4 12 0 0 0 60 0 42000000 3
disable_splash=1
# <<< deskdashboard <<<
EOF
        note "appended the panel block to config.txt (original saved as config.txt.deskdash-orig)"
        REBOOT_NEEDED=1
    else
        note "config.txt already has the panel block"
    fi

    CMDLINE="$BOOT/cmdline.txt"
    line="$(head -n1 "$CMDLINE")"
    new="$line"
    # No refresh rate and no M: match the panel's own EDID mode (320x1480@57.68).
    # M@60 made the kernel build a CVT mode with the wrong vertical blanking,
    # which smeared and cut off the start of every frame.
    new="${new//video=HDMI-A-1:320x1480M@60,/video=HDMI-A-1:320x1480,}"
    if [[ $new != *"video=HDMI-A-1:"* ]]; then
        new="video=HDMI-A-1:320x1480,rotate=${ROTATE} $new"
    fi
    # Kernel and boot messages go to tty3, not the panel's tty1 (Phase 1: text showed during boot).
    new="$(sed -E 's/(^| )console=tty1( |$)/\1console=tty3\2/' <<<"$new")"
    for flag in quiet loglevel=3 logo.nologo vt.global_cursor_default=0 consoleblank=0; do
        [[ " $new " == *" $flag "* ]] || new="$new $flag"
    done
    if [[ $new != "$line" ]]; then
        cp -n "$CMDLINE" "$CMDLINE.deskdash-orig"
        printf '%s\n' "$new" >"$CMDLINE"
        note "updated cmdline.txt (original saved as cmdline.txt.deskdash-orig)"
        REBOOT_NEEDED=1
    else
        note "cmdline.txt already set"
    fi
fi

# ---------------------------------------------------------------- cloud-init
# Raspberry Pi Imager applies its settings with cloud-init on the first boot. After that it only
# prints banners and network tables to the console on every boot, so switch it off.
if [[ -d /etc/cloud && ! -e /etc/cloud/cloud-init.disabled ]]; then
    touch /etc/cloud/cloud-init.disabled
    note "cloud-init disabled (it already ran on the first boot)"
fi

# ---------------------------------------------------------------- user and directories
say "Service user and directories"
if ! id "$SERVICE_USER" >/dev/null 2>&1; then
    useradd --system --create-home --home-dir /var/lib/deskdashboard \
            --shell /usr/sbin/nologin --groups video,render,input,gpio "$SERVICE_USER"
    note "created user $SERVICE_USER"
else
    usermod -aG video,render,input,gpio "$SERVICE_USER"
fi
install -d -o "$DEPLOY_USER" -g "$DEPLOY_USER" -m 755 /opt/deskdashboard
install -d -o root -g "$SERVICE_USER" -m 750 /etc/deskdashboard
install -d -o "$SERVICE_USER" -g "$SERVICE_USER" -m 750 /var/lib/deskdashboard
if [[ ! -f /etc/deskdashboard/appsettings.Production.json ]]; then
    install -o root -g "$SERVICE_USER" -m 640 "$HERE/appsettings.Production.json" /etc/deskdashboard/
    note "installed /etc/deskdashboard/appsettings.Production.json"
else
    note "kept existing /etc/deskdashboard/appsettings.Production.json"
fi
# The deploy user may read the journal without sudo.
usermod -aG systemd-journal "$DEPLOY_USER"

# ---------------------------------------------------------------- systemd, polkit, sudoers
say "Service"
install -m 644 "$HERE/deskdashboard.service" /etc/systemd/system/deskdashboard.service
install -m 644 "$HERE/50-deskdashboard.rules" /etc/polkit-1/rules.d/50-deskdashboard.rules
cat >/etc/sudoers.d/deskdashboard <<EOF
# deploy.ps1 restarts the service without a password. Managed by deploy/pi/setup.sh.
$DEPLOY_USER ALL=(root) NOPASSWD: /usr/bin/systemctl restart deskdashboard, /usr/bin/systemctl stop deskdashboard, /usr/bin/systemctl start deskdashboard, /usr/bin/systemctl status deskdashboard
EOF
chmod 440 /etc/sudoers.d/deskdashboard
visudo -cf /etc/sudoers.d/deskdashboard >/dev/null
systemctl daemon-reload
systemctl disable getty@tty1.service >/dev/null 2>&1 || true
systemctl enable deskdashboard.service >/dev/null
note "deskdashboard.service enabled; getty@tty1 disabled"

# ---------------------------------------------------------------- touch (strategy B only)
if [[ -n "${TOUCH_MATRIX:-}" ]]; then
    say "Touch calibration (rotation strategy B)"
    echo "ENV{ID_INPUT_TOUCHSCREEN}==\"1\", ENV{LIBINPUT_CALIBRATION_MATRIX}=\"$TOUCH_MATRIX\"" \
        >/etc/udev/rules.d/99-waveshare-touch.rules
    udevadm control --reload && udevadm trigger
    note "installed 99-waveshare-touch.rules: $TOUCH_MATRIX"
fi

# ---------------------------------------------------------------- Wi-Fi, journald, bluetooth
say "Wi-Fi power save, journald"
if [[ -d /etc/NetworkManager/conf.d ]]; then
    cat >/etc/NetworkManager/conf.d/deskdashboard-wifi-powersave.conf <<'EOF'
# Agent reports stall when Wi-Fi power save is on (plan/02 § 2). 2 = disabled.
[connection]
wifi.powersave = 2
EOF
    systemctl reload NetworkManager 2>/dev/null || true
    note "Wi-Fi power save off (takes effect when the connection next comes up)"
fi
install -d /etc/systemd/journald.conf.d
cat >/etc/systemd/journald.conf.d/deskdashboard.conf <<'EOF'
[Journal]
SystemMaxUse=50M
EOF
systemctl restart systemd-journald
note "journal capped at 50 MB"
if [[ "${DISABLE_BLUETOOTH:-0}" == 1 ]]; then
    systemctl disable --now bluetooth hciuart 2>/dev/null || true
    note "Bluetooth disabled"
fi

# ---------------------------------------------------------------- done
say "Done"
if [[ -x /opt/deskdashboard/DeskDashboard.App ]]; then
    note "App found in /opt/deskdashboard. Start it with: sudo systemctl restart deskdashboard"
else
    note "No app in /opt/deskdashboard yet. Deploy it from the dev PC: ./deploy/scripts/deploy.ps1"
fi
# The boot partition is FAT and Linux caches its writes: flush them, or pulling the power can lose the edits.
sync
if [[ $REBOOT_NEEDED == 1 ]]; then
    note "Display config changed: reboot to apply (sudo reboot)."
fi
