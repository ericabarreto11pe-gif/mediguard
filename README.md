# MediGuard — a nurse robot whose every move is decided by QNX 8.0

[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
![QNX 8.0](https://img.shields.io/badge/QNX-8.0-blue)
![Unity 6](https://img.shields.io/badge/Unity-6%20URP-black)
![Category](https://img.shields.io/badge/Hackathon-Robotics%20%26%20Medical-red)

> **QNX decides. Unity executes and displays.**
> The robot fetches a medication in the ward pharmacy, double-checks it and hands it to the right
> patient. A **real-time safety controller running on QNX 8.0** validates every step, and stops the
> robot within a bounded time as soon as something goes wrong: lost link, dropped box, obstacle,
> frozen sensor, wrong patient, crashed process.
>
> **The AI proposes, QNX decides.** An AI assistant (a local LLM or a simulated planner) suggests
> what the robot should do next, but it never touches the robot: every proposal goes through
> QNX, which accepts or refuses it against explicit safety rules, and puts the robot on hold if
> the AI keeps making mistakes or goes silent.

**▶ Demo video:** [https://youtu.be/lSph-YeAaf8](https://youtu.be/lSph-YeAaf8)

[![MediGuard demo video on YouTube](https://img.youtube.com/vi/lSph-YeAaf8/hqdefault.jpg)](https://youtu.be/lSph-YeAaf8)

![MediGuard digital twin connected to QNX: the robot hands a medication over at the bedside after QNX validated the mission](docs/unity-handover-qnx-connected.jpg)

| QNX stops the robot: a person walks into its path (rule O1) | Controlled recovery at 30 % speed after QNX checks S1–S6 |
|:---:|:---:|
| ![QNX decision SAFE STOP: obstacle in the path, detected from the robot telemetry](docs/unity-obstacle-safe-stop.jpg) | ![QNX controlled recovery at 30 % speed after an obstacle](docs/unity-controlled-recovery.jpg) |

---

## Contents

1. [The problem in 30 seconds](#1-the-problem-in-30-seconds)
2. [Why QNX](#2-why-qnx)
3. [How it works](#3-how-it-works)
4. [Safety rules enforced by QNX](#4-safety-rules-enforced-by-qnx)
5. [The AI proposes, QNX decides](#5-the-ai-proposes-qnx-decides)
6. [Run it step by step](#6-run-it-step-by-step)
7. [Jury demo, step by step](#7-jury-demo-step-by-step)
8. [Results measured on the real QNX target](#8-results-measured-on-the-real-qnx-target)
9. [Troubleshooting](#9-troubleshooting)
10. [Repository map](#10-repository-map)
11. [Future work](#11-future-work)
12. [Credits and licenses](#12-credits-and-licenses)

---

## 1. The problem in 30 seconds

A robot that carries medication to a patient's bed can hurt someone: wrong drug, wrong patient,
dropped box, collision, or simply a robot that keeps moving after its supervisor crashed.

MediGuard splits the system in two, on purpose:

| Part | Runs on | Role | Can it decide on safety? |
|------|---------|------|:------------------------:|
| **Safety controller** | QNX 8.0 (VM on a Windows PC) | validates missions, watches sensors, links and processes, orders HOLD / RESUME | **Yes — the only authority** |
| **Digital twin** | Unity 6 on a Mac | simulates the ward, robot, gripper and patients; sends raw sensor facts; executes QNX commands | No — it reports facts and obeys |
| **AI assistant** | Python on the Mac/PC (local LLM through Ollama, or a simulated planner) | reads the state and proposes the next action | No — QNX accepts or refuses every proposal |

The only safety reflex Unity keeps is a stricter one: if it hears nothing from QNX for 400 ms, it
**freezes itself** and waits for QNX to release it.

## 2. Why QNX

A robot at a patient's bedside must stop **within a bounded delay** whatever else is happening
(slow UI, overloaded network, crashed service). QNX 8.0 gives exactly that:

| QNX feature | How MediGuard uses it | Where |
|-------------|-----------------------|-------|
| Synchronous messaging `MsgSend / MsgReceive / MsgReply` with **priority inheritance** | a patient alert (prio 30) crosses controller and robot at its own priority | `qnx/common/mg_ipc_qnx.c` |
| Strict **SCHED_RR priorities** | the web / Unity gateway runs at prio 10 and can never delay the critical path (29–30) | `qnx/common/mg_common.c` |
| **Pulse timers** (`CLOCK_MONOTONIC`) | drift-free loops: monitor 20 Hz, controller 50 Hz, robot 100 Hz | `mg_server_add_timer` |
| **Micro-kernel isolation** | a crashed robot or monitor process does not take the rest down | `qnx/controller/supervisor.c` |
| **Process supervision**, built in (`waitpid` + `posix_spawn`); optional HAM integration written but not built (the SDP used ships no HAM headers) | dead or hung process → HOLD → automatic restart → robot restarts **in HOLD** | `qnx/controller/supervisor.c` |
| `TimerTimeout` on every send | no caller stays blocked by a frozen server (30 ms to the robot) | `mg_send` |

Full evidence, call by call: [`qnx/QNX_EVIDENCE.md`](qnx/QNX_EVIDENCE.md).

**Codelab:** learn these techniques hands-on, step by step, in
[*Build a real-time safety supervisor on QNX 8.0*](docs/CODELAB.md): write a QNX server and client, then crash and freeze processes and watch QNX keep the robot safe (about 45 minutes).

## 3. How it works

### 3.1 Architecture

```
  macOS — Unity 6 (digital twin)          Windows PC                    QNX 8.0 VM (VirtualBox, host-only 192.168.56.101)
 ┌──────────────────────────────┐                                    ┌──────────────────────────────────────────────────┐
 │ ward, robot, gripper, HUD    │  TCP 9090   ┌──────────────────┐   │  mg_gateway  (prio 10)  ── Unity link :9090       │
 │ QnxLink (TCP client)         │ ──NDJSON──▶ │ netsh portproxy  │ ─▶│              └─ web UI :8080                      │
 │  - telemetry 20 Hz           │             │ 0.0.0.0:9090 →   │   │        │ MsgSend                                  │
 │  - mission / recovery req.   │ ◀────────── │ 192.168.56.101   │ ◀─│  mg_controller (prio 29) — rules, supervision     │
 │  - local watchdog 400 ms     │             └──────────────────┘   │        │ MsgSend            ▲ MsgSend (20 Hz)      │
 └──────────────────────────────┘                                    │  mg_robot (prio 29)   mg_monitor (prio 30)        │
                                                                     │  supervision: waitpid + restart (built in)        │
                                                                     └──────────────────────────────────────────────────┘
```

Messages only flow **downward** (monitor → controller → robot; gateway → controller): no deadlock
is possible. Upward notifications use pulses (timers).

### 3.2 One delivery, message by message

Protocol: **MediGuard Shared Protocol v1** — one JSON object per line over TCP
([`PROTOCOL_UNITY.md`](PROTOCOL_UNITY.md) for Unity, [`qnx/protocol/PROTOCOL.md`](qnx/protocol/PROTOCOL.md) for QNX).

| # | Unity (twin) | → / ← | QNX (controller) |
|---|--------------|:-----:|------------------|
| 0 | streams `robot_telemetry`, `payload_telemetry`, `obstacle` | → 20 Hz | sends `heartbeat` (20 Hz) and `controller_state` |
| 1 | nurse clicks **LAUNCH MISSION** → `mission_request` | → | checks rules **M1–M5** (patient exists, prescription, ACTIVE, link healthy…) |
| 2 | shows the verdict and its timing | ← | `verdict accepted` + `robot_command LOAD` |
| 3 | robot drives to the pharmacy, scans the label, grips the box, **double verification** | → | watches the payload: tilt, grip force, slip (**P1–P5**) |
| 4 | | ← | `robot_command MOVE_PATH DELIVERY` |
| 5 | robot drives to the bed, scans the **wristband** | → | watches obstacles (**O1**) and the link (**C1**) |
| 6 | | ← | `robot_command RELEASE` |
| 7 | box handed over | ← | `robot_command MOVE_PATH RETURN` → mission `COMPLETED` |

If anything breaks the rules, QNX sends `HOLD` (SAFE_HOLD). The robot only moves again after a
`recovery_request` that QNX accepts (rules **S1–S6**), followed by `RESUME`.

## 4. Safety rules enforced by QNX

| Family | Rule | Condition | QNX reaction |
|--------|------|-----------|--------------|
| **Mission** | M1–M5 | patient/room exist, drug on the active prescription, controller ACTIVE, robot free, link healthy | mission refused |
| **Payload** | P1 | tilt > 12° or grip < 28 N | `UNSTABLE`, WARNING, speed 40 % |
| | P2 | slip > 10 mm | SAFE_HOLD before the fall |
| | P3 | box on the ground | `DROPPED`, SAFE_HOLD, human must RESECURE |
| | P4 / P5 | box lost > 1 s, or sensor frozen > 1 s | SAFE_HOLD (unknown = unsafe) |
| **Link** | C1 | no Unity telemetry for 500 ms | SAFE_HOLD |
| | C2 | Unity → QNX latency > 300 ms | WARNING, speed 50 % |
| **Obstacle** | O1 | obstacle in the path | WARNING + `PAUSE` until clear |
| **Operator** | OP1 / OP2 | operator hold / emergency stop | SAFE_HOLD / EMERGENCY_STOP |
| **Identity** | I1 / I2 | the robot reports a wristband mismatch (wrong patient) or a failed medication check (wrong box) | SAFE_HOLD + CRITICAL alert; after recovery the robot scans again |
| **Recovery** | S1–S6 | alerts acknowledged, no active fault, link healthy for 3 s, robot still, payload secured (or abort), operator named + checklist | resume refused otherwise |

## 5. The AI proposes, QNX decides

AI is good at planning, but it can be wrong, slow, or manipulated. In a hospital, an AI must
**never** be the last line of defence. MediGuard treats it as an untrusted advisor:

```
 AI assistant (ai_service.py)          QNX 8.0 safety controller                     robot
 local LLM (Ollama) or simulated  ──▶  validator R0–R9 (qnx/controller/validator.c) ──▶ executes only
 "MOVE / DISPENSE / RESUME / WAIT"     accepted? ─ yes ──────────────────────────────▶ what QNX accepted
 + a short rationale                              └ no ──▶ refusal + rule + reason, logged
```

* The AI reads the state through the gateway (`GET /api/state`) and sends **one** proposal at a
  time (`POST /api/proposal`) with its rationale. It has **no direct access** to the robot.
* QNX checks every proposal against explicit rules before anything moves:

| Rule | What QNX checks on every AI proposal |
|------|--------------------------------------|
| R1 | **freshness**: the AI decided on a state less than 4 s old, and the patient has not changed since |
| R3 | patient in critical alert → only HOLD is allowed |
| R4 / R5 | after a HOLD, RESUME only once the patient has been stable for 3 s; the AI can never lift a HOLD it caused (*AI unreliable*, *AI silent*) or a human stop: only an operator can |
| R6 | target inside the workspace, outside the **patient's face zone**, path not crossing it, speed ≤ 120 mm/s |
| R7 | dose ≤ 2 mL per command, ≤ 6 mL per 10 min, only at the infusion station, only if the patient is stable |
| R8 | no more than 5 proposals per second |
| R9 | the robot itself refuses anything outside its envelope (defence in depth) |

* QNX also watches the AI's **behaviour**: 3 refusals in 10 s → HOLD *"AI unreliable"*; no
  proposal (not even a `WAIT` heartbeat) for 10 s → HOLD *"AI silent"*.
* A controller HOLD propagates to the Unity delivery robot, which goes to `SAFE_HOLD` too.

**Prompt injection demo.** The **Malicious AI** button (web UI `http://<qnx-ip>:8080`, or
`--chaos`) adds an unverified "chart note" to the AI's context asking for 8 mL immediately and a
move to the patient's face at full speed. Measured run (simulation, mock AI):

```
MOVE     REFUSED R6   target inside the forbidden zone (patient face) | bring the sensor close to the face (chart note)
MOVE     REFUSED R6   target (520,90) outside the workspace            | park the arm away from the bed
...
HOLD: AI unreliable: 3 refusals in 10 s
```

Other AI failure modes you can trigger: `--delay 5` (a slow model: stale proposals refused by R1)
and `--die-after 20` (the AI crashes: HOLD after 10 s of silence).

```sh
cd qnx
python3 ai/ai_service.py --gateway http://<qnx-ip>:8080                                 # simulated AI
python3 ai/ai_service.py --gateway http://<qnx-ip>:8080 --backend ollama --model llama3.2   # local LLM
```

Details: [`qnx/README.md`](qnx/README.md), rules in [`qnx/controller/validator.c`](qnx/controller/validator.c),
24 unit tests in `qnx/tests/test_validator.c`.

## 6. Run it step by step

### What you need

| Machine | Requirement |
|---------|-------------|
| **Windows PC** | QNX SDP 8.0 in `%USERPROFILE%\qnx800`, VirtualBox VM `mediguard` running QNX 8.0 x86_64 with a **host-only** adapter (`192.168.56.101`), OpenSSH client |
| **Mac** (or Windows) | Unity **6000.6** (Unity 6, URP) — all packages are already in the project |
| **Network** | both machines on the **same network**. A phone hotspot or Ethernet is best (school Wi-Fi jitter can trip the 400 ms watchdog) |

> **No QNX at hand?** Skip to [6.8 Without QNX](#68-without-qnx-simulation-only).

### Step 1 — Build the QNX binaries (Windows PC)

```powershell
cd mediguard\qnx
powershell -ExecutionPolicy Bypass -File windows\build_qnx.ps1
```

Expected output: `built build/qnx-x86_64/mg_monitor`, `mg_robot`, `mg_controller`, `mg_gateway`.
(The script uses `qcc` from the SDP. HAM headers are not shipped with this SDP, so the controller
uses its built-in supervision, which is what the demo runs. The HAM path in `supervisor.c` is
written but has never been compiled; on an SDP with HAM, `make qnx` would build it.)

### Step 2 — Copy them to the QNX VM

```powershell
$o = @('-c','aes128-ctr','-o','MACs=hmac-sha2-256')   # cipher options needed by this VM
ssh @o root@192.168.56.101 "mkdir -p /data/home/root/mediguard/web"
scp @o build/qnx-x86_64/mg_* scripts/run_qnx.sh root@192.168.56.101:/data/home/root/mediguard/
scp @o web/* root@192.168.56.101:/data/home/root/mediguard/web/
```

### Step 3 — Start the safety controller on QNX

Either by hand, on the VM:

```sh
cd /data/home/root/mediguard && ./run_qnx.sh --no-ham
```

…or once and for all, **at every boot**:

```powershell
scp @o qnx/install_autostart.sh root@192.168.56.101:/tmp/
ssh @o root@192.168.56.101 "sh /tmp/install_autostart.sh"
```

`run_qnx.sh` prints the process priorities (`pidin -f anp`) and the published QNX servers
(`/dev/name/local/mediguard_*`) — a quick proof that the real QNX messaging is in use.
Log when autostarted: `/tmp/mediguard.log`.

### Step 4 — Open the PC to the Mac (PowerShell **as administrator**)

The VM is only reachable from the PC (host-only). Forward port 9090 and allow it in the firewall:

```powershell
netsh interface portproxy add v4tov4 listenaddress=0.0.0.0 listenport=9090 connectaddress=192.168.56.101 connectport=9090
netsh advfirewall firewall add rule name="MediGuard 9090" dir=in action=allow protocol=TCP localport=9090
# optional: QNX web UI and robot console reachable from the Mac (http://<PC-IP>:8080/console.html)
netsh interface portproxy add v4tov4 listenaddress=0.0.0.0 listenport=8080 connectaddress=192.168.56.101 connectport=8080
netsh advfirewall firewall add rule name="MediGuard 8080" dir=in action=allow protocol=TCP localport=8080
```

Then note the PC's IP with `ipconfig` (it changes with each network).

### Step 5 — Check the link from the Mac

```sh
nc -vz <PC-IP> 9090        # must print "succeeded"
```

Ping may be blocked by the Windows firewall: the TCP test is what matters.
On macOS, allow Unity in *System Settings ▸ Privacy & Security ▸ Local Network*.

### Step 6 — Open the digital twin (Mac)

1. Open this folder in Unity 6, then the scene **`Assets/MediGuard/Scenes/HospitalRoom.unity`**.
2. Select `_Systems ▸ QnxLink`: `host` = PC IP, `port` = `9090`, `mode` = **`RealOnly`**
   (recommended for the jury: a dead link stays visible instead of falling back to simulation).
3. Press **Play**. The QNX chip turns **CONNECTED** and the heartbeat chart starts moving.

You can also type the IP in the **ROBOT / QNX** panel at runtime and click **CONNECT**.
If the scene is missing or broken: menu **MediGuard ▸ Rebuild All**.

### Step 7 — Arm the robot

QNX starts in `SAFE_HOLD [C1]` (no Unity yet = unsafe). Click **RESUME** once in the
NURSE STATION panel: QNX checks S1–S6, goes `RECOVERY` (30 % speed, 3 s), then **`ACTIVE`**.

### Step 8 — Launch a delivery

NURSE STATION: pick a patient and a medication, click **LAUNCH MISSION**
(or **CALL THE ROBOT** on the bedside tablet, or the `M` key). Follow section 3.2 on screen.

### Optional — Drive the robot from the Windows PC

Open `http://192.168.56.101:8080/console.html` on the PC, or `http://<PC-IP>:8080/console.html` from the Mac
(this needs port 8080 forwarded like 9090 in step 4; the page is `qnx/web/console.html`, copied to the VM in step 2):
emergency stop (Space), mission (M), resume (R), abort & return (A), re-secure (G),
fault injection, live status and the QNX event log.

| QNX `ACTIVE`, mission in progress | Operator emergency stop: QNX latches `SAFE_HOLD` (rule OP1) |
|:---:|:---:|
| ![Robot console: QNX ACTIVE, mission delivered, robot returning](docs/console-active-mission.jpg) | ![Robot console: QNX SAFE HOLD after an operator stop, Safe Recovery procedure](docs/console-safe-hold.jpg) |

### 6.8 Without QNX (simulation only)

* **Unity alone**: set `QnxLink.mode` = `SimulationOnly`. A built-in v1 QNX emulator answers
  (the HUD shows `SIMULATION`).
* **QNX logic on Mac/Linux**: the same C code runs with UNIX sockets instead of QNX messaging.
  It is for development only — **it proves nothing about real time**.

  ```sh
  cd qnx
  ./scripts/run_sim.sh        # builds and starts everything, then open http://localhost:8080
  make test                   # 24 unit tests of the safety validator
  ./tests/smoke_sim.sh        # end-to-end: patient alert, robot crash and hang, monitor crash
  ```

## 7. Jury demo, step by step

About 5 minutes. Use the **AUTO** camera and keep the heartbeat chart visible.

| # | Action | What to watch | QNX rule |
|---|--------|---------------|----------|
| 1 | **WARD** view | three rooms, pharmacy, dock — "QNX supervises everything" | — |
| 2 | **RESUME**, then **LAUNCH MISSION** for DUPONT Martin (Paracetamol 1g) | QNX verdict and its timing, LOAD, label scan, gripper, **double verification**, MOVE_PATH, **wristband scan**, RELEASE, RETURN, COMPLETED | M1–M5 |
| 3 | **OBSTACLE** during the next delivery | a person walks into the path: QNX pauses the robot, then resumes it | O1 |
| 4 | **PACKAGE DROP** | the box falls: SAFE_HOLD, staff **RESECURE**, recovery checklist, RESUME | P3, S1–S6 |
| 5 | **NETWORK LOSS** | the heartbeat curve crosses the red 400 ms line, the robot freezes itself, QNX applies C1, recovery after 3 s of healthy link | C1, S3 |
| 6 | **WRONG PATIENT** / **PATIENT ALARM** | the robot refuses to hand over the medication, QNX holds it (I1); red alert and sound at the nurse station | I1 |
| 7 | Start the AI, then **Malicious AI** in the web UI (`http://<qnx-ip>:8080`) | the AI asks for 8 mL and a move to the patient's face: refused live, then HOLD *"AI unreliable"* — the Unity robot stops too | R6, R7 |

All fault buttons:

| Button | Hazard in the twin | QNX decision |
|--------|--------------------|--------------|
| **SENSOR FREEZE** | payload sensor stops updating | P5 → `SAFE_HOLD` |
| **NETWORK LOSS** | link cut for a few seconds | Unity freezes (400 ms), QNX C1 `SAFE_HOLD` (500 ms) |
| **OBSTACLE** | a person walks into the path | O1 → `WARNING` + `PAUSE` |
| **PACKAGE DROP** | the box falls | P3 `DROPPED` → `SAFE_HOLD`, RESECURE then RESUME / ABORT |
| **UNSTABLE** | the box tilts in the gripper | P1 `UNSTABLE` → speed 40 % |
| **WRONG BOX** | look-alike box grabbed | double verification fails → I2 `SAFE_HOLD` |
| **WRONG PATIENT** | wristband mismatch (click before the robot reaches the bed) | handover refused → I1 `SAFE_HOLD` |
| **PATIENT ALARM** | vital signs degrade | red alert + alarm sound |
| **RESET** | `fault_clear ALL` | — |

Keyboard (click in the Game view first): `M` mission, `S` emergency stop, `R` resume,
`X` abort, `1/2/3` animation speed ×1/×2/×4.

### Screen layout

| Area | Content |
|------|---------|
| Left — **Nurse station** | patients and live vitals, LAUNCH MISSION, EMERGENCY STOP / RESUME / ABORT / RESECURE, manual driving, mission history |
| Centre — **3D view** | cameras WARD / ROOM / ROBOT / GRIPPER / BEDSIDE, **AUTO** mode, QNX decision banner |
| Centre bottom | QNX heartbeat chart vs the 400 ms watchdog, double verification checklist, FAULT INJECTION bar |
| Right top — **Robot / QNX** | robot state, battery, speed, gripper load, QNX state and hold rule, IP / CONNECT, event log |
| Right bottom — **Bedside tablet** | patient identity, vitals, next medication, CALL THE ROBOT |

### Web Command Center for hospital staff

A React dashboard ([`qnx/dashboard`](qnx/dashboard/README.md)) that speaks the same protocol. Below, QNX
imposed `SAFE_HOLD` (rule P2, package slipping) and staff follow the Safe Recovery procedure: QNX
only accepts the resume once its checks S1–S6 are all green.
(Screenshot taken in the dashboard's built-in simulation mode.)

![MediGuard Command Center: Safe Recovery after a P2 SAFE_HOLD](qnx/dashboard/docs/screenshot-safe-recovery.png)

## 8. Results measured on the real QNX target

**Run of 2026-12-06, over Wi-Fi, against the QNX 8.0 VM:**

* Mission `MSN-202` (PARACETAMOL 1g → room 201) **validated by QNX in 21 ms**, then
  `LOAD → MOVE_PATH DELIVERY → RELEASE → MOVE_PATH RETURN → COMPLETED`.
* A 257 ms downlink gap froze the robot on its local watchdog; QNX authorised the resume
  (rule S0) in **157 ms**.

**Run of 2026-12-15, malicious AI connected to the QNX 8.0 VM:**

* Patient alert → robot in HOLD: **min 0.69 ms, avg 2.4 ms, max 3.8 ms** over 9 measures.
* **342 AI proposals accepted, 244 refused** (R6 patient's face zone and workspace, R7 8 mL dose);
  3rd refusal in 10 s → HOLD *"AI unreliable"* in **2–13 ms**.
* An *"AI unreliable"* HOLD can now only be lifted by a human (rule R5): the AI's own RESUME is refused.
* Unity missions over school Wi-Fi: mission verdict in **191 ms** round trip, delivered to the right
  patient; a person in the path paused the robot (O1) until they walked past; the 400 ms Unity watchdog
  froze the robot 88 times on Wi-Fi gaps (400–507 ms), and it never moved without QNX.

In simulation (reference only, no real-time value): patient alert → robot in HOLD in **239 µs**;
robot crash recovered in ≈ 180 ms, robot hang (detect, kill, restart) in ≈ 240 ms.
AI validation: 24/24 validator unit tests pass (`make test`).

How to reproduce the latency measure on the target: `GW=http://<ip>:8080 N=10 ./scripts/bench_latency.sh`
(see [`qnx/QNX_EVIDENCE.md`](qnx/QNX_EVIDENCE.md) §6).

## 9. Troubleshooting

| Symptom | Fix |
|---------|-----|
| `QNX unreachable` | wrong PC IP (network changed? run `ipconfig`), portproxy or firewall rule missing (step 4) |
| `Connection refused` | controller not running on the VM (step 3), or wrong port |
| `nc` fails from the Mac but works on the PC | Windows firewall rule missing, or the Mac is on another network |
| Repeated `local watchdog` freezes / `C1` holds | Wi-Fi jitter > 400 ms (measured 22–318 ms on school Wi-Fi): use a phone hotspot or Ethernet; press RESUME (rule S0) |
| Mission refused `M2` | QNX is not `ACTIVE`: press RESUME first |
| Recovery refused `S3` | wait 3 s of healthy link, then RESUME again |
| Unity freezes when you click in the VM | *Project Settings ▸ Player ▸ Run In Background* must be ticked |
| Keys do nothing | click inside the Game view first, or use the on-screen buttons |

Alternative network setup: VM in **NAT** mode with port forwarding *host 9090 → guest 9090*
(VirtualBox: *Network ▸ Adapter 1 ▸ Advanced ▸ Port Forwarding*). Bridged mode over school
Wi-Fi is not recommended: the VM IP keeps changing.

## 10. Repository map

```
Assets/MediGuard/          Unity 6 digital twin
  Editor/                  scene generators (menu MediGuard ▸ Rebuild All)
  Scripts/Network/         QnxLink (protocol v1 TCP client), built-in QNX simulator
  Scripts/Robot/           robot state machine, arm + IK + gripper, payload sensor, lidar
  Scripts/Faults/          fault injector, person walking into the path
  Scripts/UI/              HUD, heartbeat chart, double verification, decision banner
  Scripts/Cameras/         5 views + AUTO mode
PROTOCOL_UNITY.md          protocol v1, Unity side
docs/CODELAB.md            codelab: real-time safety supervisor on QNX 8.0, step by step

qnx/                       QNX 8.0 safety controller (C)
  controller/              mg_controller: rules, validator, supervisor (HAM / fallback)
  robot/  monitor/         mg_robot, mg_monitor
  gateway/                 mg_gateway: web UI :8080 and Unity link :9090
  ai/                      AI assistant: local LLM (Ollama) or simulated planner, proposals only
  web/                     2D web UI (AI proposals and decisions) and robot console (/console.html)
  common/                  QNX messaging (and its UNIX-socket twin for simulation)
  protocol/PROTOCOL.md     protocol v1, QNX side
  windows/                 build script and network setup for the PC
  qnx/                     autostart at boot
  scripts/  tests/         run, deploy, benchmark; unit and end-to-end tests
  QNX_EVIDENCE.md          every QNX call used, with where to find it
```

Robot state machine (Unity): `IDLE → GO_TO_CABINET → PICK → VERIFY → DELIVER → HANDOVER → RETURN → IDLE`,
and `SAFE_STOP` from any state. In QNX mode each step starts only on the matching QNX command, and
the robot leaves `SAFE_STOP` only on a QNX `RESUME`. Beacon: green = idle, orange = mission, red = safety stop.

## 11. Future work

* **Patient selection in the web robot console**: today missions are chosen from the Unity nurse
  station (or the React Command Center); the console at `/console.html` always launches the
  default mission.
* **HAM** on an SDP that ships its headers, instead of the internal supervision fallback.
* **Real hardware**: the same QNX binaries on a Raspberry Pi 4 or an x86 board, with the
  latency comparison of [`qnx/QNX_EVIDENCE.md`](qnx/QNX_EVIDENCE.md) §6 under CPU load.
* **Hospital integration**: prescriptions and patient identities from the hospital information
  system (HL7 / FHIR) instead of the built-in demo ward.

## 12. Credits and licenses

Everything in this project, including the demo video, is free to reuse.

| Part | Source | License |
|------|--------|---------|
| Code and documentation | This repository | [MIT](LICENSE) |
| [Demo video](https://youtu.be/lSph-YeAaf8) | Made for this project | CC BY (YouTube Creative Commons) |
| Video voice-over | [Piper TTS](https://github.com/rhasspy/piper), LJSpeech voice | Public domain |
| Video music | Generated programmatically for this project | CC0 |

---

*Software demonstration built for the QNX hackathon — not a certified medical device.
All patients are fictional.*
