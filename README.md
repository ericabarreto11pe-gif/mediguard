# MediGuard — QNX-supervised nurse robot (Unity 6 digital twin)

[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

MediGuard is a nurse robot that fetches medication in the ward pharmacy, double-checks it,
and hands it to the right patient. A **QNX 8.0 safety controller** takes every safety decision;
**Unity 6** is the digital twin: it simulates the robot and the ward, streams raw sensor facts
to QNX and executes the QNX commands step by step. **QNX decides, Unity executes and displays.**

```
 macOS - Unity 6 (URP)                               Windows PC
 +----------------------------------+   TCP 9090    +-------------------------------------+
 | Digital twin: ward, robot, HUD   |    NDJSON     |  QNX 8.0 VM - safety controller     |
 | QnxLink (client)                 | ------------> |  rules M (missions), P (payload),   |
 |  - robot/payload/obstacle 20 Hz  |               |  C (link), O (obstacle), S (recovery)|
 |  - mission / recovery requests   | <------------ |  - heartbeat 20 Hz, controller_state |
 |  - local watchdog 250 ms         |               |  - robot_command LOAD, MOVE_PATH ... |
 +----------------------------------+               +-------------------------------------+
```

Protocol: **MediGuard Shared Protocol v1** — Unity side documented in
[`PROTOCOL_UNITY.md`](PROTOCOL_UNITY.md).

**Validated against the real QNX controller (2026-12-06, Wi-Fi):** mission `MSN-202`
(PARACETAMOL 1g → room 201) validated by QNX in 21 ms, then
`LOAD → MOVE_PATH DELIVERY → RELEASE → MOVE_PATH RETURN → COMPLETED`.
A 257 ms downlink gap froze the robot on its local watchdog; QNX authorised the resume
(rule S0) in 157 ms.

---

## 1. Requirements

| Side | Requirement |
|------|-------------|
| Mac (or Windows) | Unity **6000.6** (Unity 6) with URP — packages already in the project (AI Navigation, Input System, uGUI) |
| QNX PC | Windows PC running the **QNX 8.0** VM with the MediGuard safety controller listening on TCP `9090` |
| Network | both machines on the **same LAN** (same Wi-Fi, hotspot or switch) |

## 2. Run the demo

1. Open the project in Unity 6, open **`Assets/MediGuard/Scenes/HospitalRoom.unity`**.
2. Select `_Systems ▸ QnxLink`, set `host` to the IP of the QNX PC and `port` to `9090`
   (or type them in the **ROBOT / QNX** panel at runtime and click **CONNECT**).
3. Press **Play**. The QNX chip turns **CONNECTED**, the heartbeat chart moves.
4. QNX usually starts in `SAFE_HOLD [C1]`: click **RESUME** once in the NURSE STATION panel.
   QNX goes `RECOVERY` then `ACTIVE`.
5. NURSE STATION: choose a patient and a medication, click **LAUNCH MISSION**
   (or **CALL THE ROBOT** on the bedside tablet, or the `M` key).

`QnxLink.mode`:

| Mode | Behaviour |
|------|-----------|
| `Auto` | real QNX; the **built-in v1 QNX simulator** takes over if the PC does not answer at start-up (HUD shows `SIMULATION`) |
| `RealOnly` | never simulate — recommended for the jury demo, so a dead link is visible |
| `SimulationOnly` | built-in simulator only (no network needed) |

If the scene is missing or broken: menu **MediGuard ▸ Rebuild All** regenerates everything
(ward, robot, NavMesh, HUD, QNX link, fault injector, alarm sound).

### Screen layout

| Area | Content |
|------|---------|
| Left — **Nurse station** | patients with live vitals, LAUNCH MISSION, EMERGENCY STOP / RESUME / ABORT / RESECURE, manual driving, vital-signs alert, mission history |
| Centre — **3D view** | cameras WARD / ROOM / ROBOT / GRIPPER / BEDSIDE, **AUTO** cinematic mode, QNX decision banner |
| Centre bottom | **QNX heartbeat interval** chart vs the 250 ms watchdog, **double verification** checklist, **FAULT INJECTION** bar |
| Right top — **Robot / QNX** | state machine, battery, speed, gripper load, QNX controller state and hold rule, IP / port / CONNECT / SIM, last QNX decision, event log |
| Right bottom — **Bedside tablet** | patient identity, vitals, next medication, CALL THE ROBOT |

Keyboard (click in the Game view first): `M` mission, `S` emergency stop, `R` resume,
`X` abort, `1/2/3` animation speed x1/x2/x4.

### Fault injection

| Button | Hazard in the twin | QNX decision |
|--------|--------------------|--------------|
| **SENSOR FREEZE** | payload sensor stops updating | P5 → `SAFE_HOLD` |
| **NETWORK LOSS** | link cut for a few seconds | Unity local watchdog freeze (250 ms), QNX C1 `SAFE_HOLD` (500 ms) |
| **OBSTACLE** | a person walks into the robot path | O1 → `WARNING` + `PAUSE` until clear |
| **PACKAGE DROP** | the box falls on the floor | P3 `DROPPED` → `SAFE_HOLD`, staff **RESECURE** then RESUME / ABORT |
| **UNSTABLE** | the box tilts in the gripper | P1 `UNSTABLE` → speed 40 % |
| **WRONG BOX** | robot grabs a look-alike box | double verification fails → robot `SAFE_STOP` |
| **WRONG PATIENT** | wristband does not match | handover refused → `SAFE_STOP` |
| **PATIENT ALARM** | vital signs degrade | red alert + alarm sound at the nurse station |
| **RESET** | `fault_clear ALL` | — |

### Suggested 5-minute jury script

1. **AUTO** camera, **WARD** view: three rooms, pharmacy, dock — "QNX supervises everything".
2. RESUME, then LAUNCH MISSION for DUPONT Martin (Paracetamol 1g): the QNX verdict with its
   timing, LOAD, label scan, gripper, **double verification**, MOVE_PATH, **wristband scan**,
   RELEASE, RETURN, COMPLETED.
3. **OBSTACLE** during the next delivery: QNX pauses the robot, then resumes it.
4. **PACKAGE DROP**: QNX holds (P3), staff RESECURE, recovery checklist, RESUME.
5. **NETWORK LOSS**: the heartbeat curve crosses the red 250 ms line, the robot freezes itself,
   QNX applies C1, recovery after 3 s of healthy link (S3).
6. **PATIENT ALARM** / **WRONG PATIENT**: the robot refuses to hand over the medication.

---

## 3. Connect the Windows PC running QNX

```
Mac (Unity)  ──LAN──►  Windows PC <IP> :9090  ──port forwarding──►  QNX 8.0 VM :9090
```

1. **Find the PC IP**: `ipconfig` on Windows (it changes with each network).
2. **VM in NAT mode**: forward *host TCP 9090 → guest TCP 9090*
   (VMware: *Virtual Network Editor ▸ VMnet8 ▸ NAT Settings ▸ Add*;
   VirtualBox: *Network ▸ Adapter 1 ▸ Advanced ▸ Port Forwarding*).
   In **Bridged** mode, use the QNX VM's own IP instead.
3. **Windows firewall** (PowerShell as administrator):
   ```powershell
   netsh advfirewall firewall add rule name="MediGuard QNX" dir=in action=allow protocol=TCP localport=9090
   ```
4. **Check from the Mac**: `nc -vz <PC-IP> 9090` → *succeeded* (ping may be blocked by the
   Windows firewall; the TCP test is what matters).
5. In Unity, type the IP in the **ROBOT / QNX** panel and click **CONNECT**.

### Troubleshooting

| Symptom | Fix |
|---------|-----|
| `QNX unreachable` | wrong IP (network changed?), port forwarding or firewall rule missing |
| `Connection refused` | QNX controller not running, or wrong port |
| Repeated `local watchdog` freezes / `C1` holds | Wi-Fi jitter > 250 ms: use a phone hotspot or Ethernet dedicated to the demo; watch the heartbeat chart. Press RESUME (QNX rule S0) |
| Mission refused `M2` | QNX is not `ACTIVE`: press RESUME first |
| Recovery refused `S3` | wait 3 s of healthy link, then RESUME again |
| Keys do nothing | click inside the Game view first, or use the on-screen buttons |

---

## 4. Project structure

```
Assets/MediGuard/
  Editor/            scene generators (menu MediGuard): ward, robot + NavMesh, HUD
  Scripts/Core/      event log, alarm sound, 3D text helper
  Scripts/Data/      patients and prescriptions
  Scripts/Room/      patients, rooms, medicine boxes, vital signs simulator
  Scripts/Robot/     state machine (MediGuardRobot), arm + IK + gripper, payload sensor, lidar, beacon
  Scripts/Network/   QnxLink (protocol v1 TCP client), QnxSimulator (v1 emulator), JSON reader/writer
  Scripts/Faults/    fault injector, person walking into the path
  Scripts/UI/        HUD panels, heartbeat chart, double verification, decision banner
  Scripts/Cameras/   camera director (5 views + AUTO cinematic mode)
PROTOCOL_UNITY.md    Unity side of the MediGuard Shared Protocol v1
```

### Robot state machine

`IDLE → GO_TO_CABINET → PICK → VERIFY → DELIVER → HANDOVER → RETURN → IDLE`,
and `SAFE_STOP` from any state (frozen in place, red beacon). In QNX mode each step only starts
on the matching QNX command (`LOAD`, `MOVE_PATH`, `RELEASE`) and the robot only leaves
`SAFE_STOP` on a QNX `RESUME`.
Beacon: green = idle, orange = mission, red = safety stop.

---

*Software demonstration for the QNX hackathon, not a certified medical device.
All patients are fictional.*
