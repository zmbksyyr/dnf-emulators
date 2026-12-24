# dnf100 host-side watchdog

This is the automatic restart layer for the external Linux server. It is
prepared locally and is meant to be installed after the host is reachable.

Run as root on the server:

```bash
sudo bash install.sh
```

What it does:

- adds a drop-in so `dnf100.service` uses `Restart=always`, `RestartSec=5`, and
  is not blocked by systemd's default start-rate limit after repeated OOM kills;
- runs a 30-second timer that checks both `http://127.0.0.1:7000/api/health` and
  listening port `7001`;
- after 3 consecutive unhealthy checks (~90 seconds) and a 180-second startup
  grace, restarts `dnf100` and logs to `/var/log/dnf100-watchdog.log`.

Important limit: a frozen or offline VM cannot run this timer. That case needs
a cloud-provider health probe/auto-reboot, an external watchdog on another
machine, or a manual force reboot from the provider console. A service-level
restart script alone cannot recover the scenario where SSH and every game port
time out.
