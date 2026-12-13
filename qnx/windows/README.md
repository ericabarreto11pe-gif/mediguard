# MediGuard - Windows PC hosting the QNX 8.0 VM

Setup used for the hackathon demo:

```
Mac (Unity 6 digital twin) --Wi-Fi--> Windows PC :9090 --portproxy--> QNX 8.0 VM 192.168.56.101 :9090
                                      Windows PC (browser) ---------> QNX VM :8080 (/console.html)
```

## 1. Build the QNX binaries on Windows

```powershell
powershell -ExecutionPolicy Bypass -File windows\build_qnx.ps1
```

Uses `qcc` from `%USERPROFILE%\qnx800`. HAM headers are missing from this SDP, so the
controller runs with its internal supervision (`run_qnx.sh --no-ham`).

## 2. Deploy to the VM

The VirtualBox VM `mediguard` uses a **host-only** adapter (`192.168.56.101`).
Windows OpenSSH needs explicit cipher/MAC options with this VM:

```powershell
$o = @('-c','aes128-ctr','-o','MACs=hmac-sha2-256')
ssh @o root@192.168.56.101 "mkdir -p /data/home/root/mediguard/web"
scp @o build/qnx-x86_64/mg_* scripts/run_qnx.sh root@192.168.56.101:/data/home/root/mediguard/
scp @o web/* root@192.168.56.101:/data/home/root/mediguard/web/
```

## 3. Start automatically at boot

```powershell
scp @o qnx/install_autostart.sh root@192.168.56.101:/tmp/
ssh @o root@192.168.56.101 "sh /tmp/install_autostart.sh"
```

This appends a `run_qnx.sh --no-ham` launch to `/system/etc/startup/post_startup.sh`
(original kept as `post_startup.sh.orig`). The same lines are in
`qnx/post_start.custom` for the IDE image snippet. Log: `/tmp/mediguard.log`.

## 4. Let the Mac reach the VM (administrator PowerShell)

```powershell
netsh interface portproxy add v4tov4 listenaddress=0.0.0.0 listenport=9090 connectaddress=192.168.56.101 connectport=9090
netsh advfirewall firewall add rule name="MediGuard 9090" dir=in action=allow protocol=TCP localport=9090
# optional: web UI and robot console from the Mac (http://<PC-IP>:8080/console.html)
netsh interface portproxy add v4tov4 listenaddress=0.0.0.0 listenport=8080 connectaddress=192.168.56.101 connectport=8080
netsh advfirewall firewall add rule name="MediGuard 8080" dir=in action=allow protocol=TCP localport=8080
```

In Unity on the Mac: host = Windows PC Wi-Fi IP (`ipconfig`), port `9090`, mode `RealOnly`.
macOS: allow Unity in *Privacy & Security > Local Network*.

Keep the VM on host-only: bridged mode over school Wi-Fi is unreliable and changes the VM IP.

## 5. Control the robot from the PC

Open `http://192.168.56.101:8080/console.html` (served by the QNX gateway from `web/console.html`).
From the Mac, use `http://<PC-IP>:8080/console.html` once port 8080 is forwarded (see step 4).
The file also works opened from disk: add `?gw=http://<ip>:8080`.
Emergency stop (Space), mission (M), resume (R), abort & return (A), re-secure (G), fault injection,
live status, mission progress, trajectory and QNX event log.

## Known limitation: Wi-Fi jitter

Measured PC <-> Mac ping: 22-318 ms. The Unity local watchdog (400 ms) and QNX rule C1 (500 ms)
then freeze the robot regularly. Use Ethernet or a dedicated phone hotspot for the demo, or tick
*Auto-resume* in the console (resumes only while QNX is ACTIVE).
