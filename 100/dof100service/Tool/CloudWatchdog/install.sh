#!/usr/bin/env bash
# Install a host-side watchdog for the external dnf100 service.
# Run as root on the Linux game server after the host is reachable:
#   sudo bash install.sh
set -euo pipefail

install -d -m 0755 /usr/local/sbin /etc/systemd/system/dnf100.service.d

cat > /usr/local/sbin/dnf100-watchdog.sh <<'WATCHDOG'
#!/usr/bin/env bash
# Restart dnf100 when the process is alive but its login HTTP or game port is dead.
# This cannot recover a frozen/offline VM; that needs a cloud-level watchdog.
set -u
service=dnf100
fail_file=/run/dnf100-watchdog.fail
log_file=/var/log/dnf100-watchdog.log
now=$(date '+%Y-%m-%d %H:%M:%S %z')

active=$(systemctl is-active "$service" 2>/dev/null || true)
pid=$(systemctl show -p MainPID --value "$service" 2>/dev/null || echo 0)
started_us=$(systemctl show -p ExecMainStartTimestampMonotonic --value "$service" 2>/dev/null || echo 0)
uptime_us=$(awk '{printf "%.0f", $1 * 1000000}' /proc/uptime)
age_s=999999
if [[ "$started_us" =~ ^[0-9]+$ ]] && (( started_us > 0 )); then
  age_s=$(( (uptime_us - started_us) / 1000000 ))
fi

healthy=0
if [[ "$active" == active && "$pid" != 0 ]]; then
  if curl -fsS --max-time 5 http://127.0.0.1:7000/api/health >/dev/null 2>&1 \
     && ss -ltnH '( sport = :7001 )' 2>/dev/null | grep -q .; then
    healthy=1
  fi
fi

if (( healthy )); then
  echo 0 > "$fail_file"
  exit 0
fi

# A normal cold start takes about 45-75 seconds. Do not kill it while it is
# still loading resources / opening 7001.
if [[ "$active" == active ]] && (( age_s < 180 )); then
  echo 0 > "$fail_file"
  exit 0
fi

fails=$(( $(cat "$fail_file" 2>/dev/null || echo 0) + 1 ))
echo "$fails" > "$fail_file"
echo "$now unhealthy active=$active pid=$pid age=${age_s}s fails=$fails" >> "$log_file"

# Three timer ticks (about 90 seconds) of real unresponsiveness; then restart.
if (( fails >= 3 )); then
  echo "$now restarting $service after $fails failed checks" >> "$log_file"
  systemctl reset-failed "$service" >/dev/null 2>&1 || true
  systemctl restart "$service"
  echo 0 > "$fail_file"
fi
WATCHDOG
chmod 0755 /usr/local/sbin/dnf100-watchdog.sh

cat > /etc/systemd/system/dnf100-watchdog.service <<'UNIT'
[Unit]
Description=Watchdog for dnf100 game/login service
After=network.target

[Service]
Type=oneshot
ExecStart=/usr/local/sbin/dnf100-watchdog.sh
TimeoutStartSec=30
UNIT

cat > /etc/systemd/system/dnf100-watchdog.timer <<'UNIT'
[Unit]
Description=Run dnf100 service watchdog every 30 seconds

[Timer]
OnBootSec=3min
OnUnitActiveSec=30s
AccuracySec=5s
Persistent=true
Unit=dnf100-watchdog.service

[Install]
WantedBy=timers.target
UNIT

# systemd already handles clean process exits/crashes. Keep that behavior and
# make sure a repeated OOM kill is not stopped by the default start-rate limit.
cat > /etc/systemd/system/dnf100.service.d/10-auto-restart.conf <<'UNIT'
[Unit]
StartLimitIntervalSec=0

[Service]
Restart=always
RestartSec=5
UNIT

systemctl daemon-reload
systemctl enable --now dnf100-watchdog.timer
systemctl start dnf100.service

echo "Installed. Timer state:"
systemctl is-enabled dnf100-watchdog.timer
systemctl is-active dnf100-watchdog.timer
