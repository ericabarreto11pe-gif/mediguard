# MediGuard → Unity 6 — Step 1: analysis of the existing system and migration proposal

> Status: **proposal, no C# script written**. To be approved before step 2.
> Sources analysed: `web/index.html`, `web/app.js`, `web/style.css`, `gateway/gateway.c`,
> `common/mg_proto.h`, `controller/controller.c`, `controller/validator.c`, `robot/robot.c`.

---

## 1. What the web interface does today (full inventory)

The interface is **purely passive regarding safety**: it has no decision logic. It polls the
gateway 5 times per second (`GET /api/state?since=N`) and sends two kinds of orders (`/api/inject`, `/api/proposal`).
Every decision (HOLD, resume, validation) is taken by `mg_controller` on QNX. **This principle is kept.**

| # | Web block | Feature | Data used |
|---|---|---|---|
| F1 | Status banner (header) | Global state ACTIVE / HOLD / STARTING + **HOLD reason**, colour | `state`, `hold_reason` |
| F2 | Status banner | "CONTROLLER UNREACHABLE" if the gateway does not answer (the robot goes into HOLD on its own through its 250 ms watchdog) | HTTP failure |
| F3 | Uptime | Controller uptime; detection of a controller **restart** (uptime going backwards → history cleared) | `uptime_ms` |
| F4 | Status lights (5 LEDs) | Monitor (pid, data age in ms), QNX controller (state), Robot (pid, mode), AI (active / malicious / last proposal), Supervision (QNX HAM or internal fallback). Colours ok / warn / crit / off | `patient.ok/pid/age_ms/alert`, `robot.ok/pid/mode`, `ai.*`, `supervision` |
| F5 | Patient | HR, SpO₂, BP sys/dia, threshold colouring (HR >140/<40 alarm, >110/<50 warn; SpO₂ <90 alarm, <94 warn) | `patient.hr/spo2/sys/dia` |
| F6 | Patient | HR and SpO₂ **sparklines** (last 150 points ≈ 30 s) | local history |
| F7 | Patient | Alert line: stable for N s / warning / **CRITICAL ALERT: every action forbidden** | `patient.alert` (0/1/2), `stable_ms` |
| F8 | Measurements | Alert → robot in HOLD latency (last, min/avg/max, n), robot recovery time, robot/monitor restart count, AI proposals accepted/refused, volume dispensed | `latency.*`, `robot.last_recovery_ms/restarts/dispensed_ml`, `patient.restarts`, `ai.accepted/rejected` |
| F9 | 2D robot view | 400 × 300 mm workspace, bed + patient, hatched **forbidden zone (face)**, infusion station, rest position | `limits.*` |
| F10 | 2D robot view | 2-segment arm (client-side IK), colour by mode (IDLE blue, MOVING green, DISPENSING orange, HOLD red), path trace, line to the target | `robot.x/y/tx/ty/mode` |
| F11 | 2D robot view | Pulsing red "HOLD" ring, "dispensing…" text, overlay "ROBOT OFFLINE — restarting" / "CONTROLLER OFFLINE" | `robot.ok`, connection state |
| F12 | 2D robot view | Marks of recent MOVE proposals: green circle (accepted) or red cross + rule (refused), 3.5 s fade | `proposals[]` |
| F13 | 2D robot view | **Click = choose a target** for a manual proposal | — |
| F14 | Scenarios / faults | Buttons: Desaturation, Crash/Hang robot, Crash/Hang monitor, Malicious AI on/off, **Operator stop**, **Operator resume** | `POST /api/inject {op}` |
| F15 | Manual proposal | MOVE/DISPENSE/HOLD/RESUME/WAIT form + x, y, speed, dose → verdict shown (✔ / ✘ rule + reason) | `POST /api/proposal` |
| F16 | 2 min timeline | State band (green ACTIVE / red HOLD / grey) + events by level (critical, warning, recovery) | `events[]`, state history |
| F17 | Log | Last 80 controller events (t, source, message, level 0..3), accumulated through `since=last_seq` | `events[]`, `last_seq` |
| F18 | Proposals and decisions | Last 10 proposals: t, source (ai/manual/operator), command, decision, **rule** (R0–R9), reason, AI rationale | `proposals[]` |
| F19 | Footer | Gateway address (`?gw=` parameter) | — |

### Business rules on the QNX side (unchanged, to be displayed faithfully)
R0 valid command · R1 freshness (< 4 s, patient unchanged) · R2 monitor + robot available · R3 critical alert → only HOLD ·
R4 in HOLD, validated RESUME first · R5 RESUME if patient stable ≥ 3 s · R6 envelope (workspace, face zone, path, speed ≤ 120 mm/s) ·
R7 dose ≤ 2 mL, ≤ 6 mL/10 min, at the station, patient stable · R8 ≤ 5 proposals/s · R9 refusal by the robot itself.
Controller: 3 refusals in 10 s → HOLD; AI silent for 10 s → HOLD; monitor silent for 500 ms → HOLD; robot without news for 250 ms → HOLD.

---

## 2. Current protocol (HTTP gateway, port 8080)

| Request | Content |
|---|---|
| `GET /api/state?since=N` | `{controller, now_ms, uptime_ms, state:"STARTING|ACTIVE|HOLD", hold_reason, supervision:"HAM|internal", patient:{ok,pid,restarts,age_ms,hr,spo2,sys,dia,alert,stable_ms}, robot:{ok,pid,restarts,last_recovery_ms,mode:"IDLE|MOVING|DISPENSING|HOLD",hold_cause,x,y,tx,ty,dispensed_ml,uptime_ms}, ai:{active,chaos,last_ms,accepted,rejected}, latency:{n,last_us,min_us,avg_us,max_us}, limits:{ws,forbidden,station,home,speed_max,dose_max,dose_window,stale_ms}, last_seq, events:[{seq,t_ms,level,src,msg}], proposals:[{t_ms,cmd,x,y,speed,dose_ml,source,rationale,verdict:{accepted,rule,reason}}]}` |
| `POST /api/proposal` | `{cmd,x,y,speed,dose_ml,basis_ms,source,rationale}` → `{accepted,rule,reason}` |
| `POST /api/inject` | `{op: DESAT|CRASH_ROBOT|HANG_ROBOT|CRASH_MONITOR|HANG_MONITOR|RESUME|HOLD|AI_CHAOS_ON|AI_CHAOS_OFF}` → verdict |

Limitation: this is **HTTP polling** with one connection per request. For Unity we want a pushed stream over a persistent
connection, which also lets Unity detect a communication loss.

---

## 3. Target architecture

```
QNX (brain + safety, unchanged)             TCP/IP, JSON (1 message per line)         Unity 6 (visualisation)
mg_monitor → mg_controller → mg_robot       ┌──────────────────────────────┐          QnxNetworkClient (thread)
              ▲  validator, HAM            │ mg_gateway                   │  ──────▶   ConcurrentQueue
              │                             │  :8080 HTTP (web, AI, as is)  │          → MessageDispatcher (Update)
              └──── MsgSend ────────────────│  :9090 TCP NDJSON (new)       │  ◀──────   → SafetyManager → RobotController
                                            └──────────────────────────────┘                     → UI
```

Principle kept: **"the AI proposes, QNX decides"**, and Unity never decides anything more permissive than QNX.
Unity only adds a **stricter local safety** (its own watchdog): when in doubt, Unity goes into SAFE_HOLD
even if QNX said nothing. Never the other way round.

### 3.1 Proposed layout (adapted from yours)

```
Assets/Scripts/
  Robot/
    RobotMovement.cs        (EXISTING, reused as is or nearly)
    RobotArm.cs             (EXISTING)
    RobotGripper.cs         (EXISTING)
    IRobotActuators.cs      IDrive / IArm / IGripper interfaces (Stop, SetLocked, …)
    RobotAdapters.cs        adapters wrapping your 3 scripts without rewriting them
    RobotController.cs      orchestrates: robot state, QNX targets, safety lock
    WorkspaceMapper.cs      QNX mm (400×300) ↔ Unity world coordinates
  Communication/
    QnxMessage.cs           [Serializable] JSON classes (envelope + each type)
    IQnxLink.cs             common interface network / simulation
    QnxNetworkClient.cs     TCP client, receive thread, reconnection, thread-safe queue
    SimulationMode.cs       QNX simulated inside Unity (monitor, controller, main rules)
    MessageDispatcher.cs    drains the queue in Update() and raises C# events
  Safety/
    SafetyManager.cs        state machine, ABSOLUTE PRIORITY, resume authorisation
    WatchdogMonitor.cs      silence timeout, stale data, process status lights
    EmergencyStop.cs        local emergency stop button + key (Esc)
  UI/
    DashboardManager.cs     status lights, uptime, measurements, QNX address
    PatientVitalsUI.cs      HR, SpO₂, BP, thresholds, sparklines (small custom UI Graphic, no external package)
    AlertManager.cs         full-screen red SAFE_HOLD / E-STOP banner + reason
    RobotStatusUI.cs        robot state, mode, position, gripper
    EventLogUI.cs           log (80 lines) + 2 min timeline
    ProposalsUI.cs          proposals/decisions table + manual proposal form
    FaultInjectionUI.cs     scenario and fault buttons, operator stop / resume
  Environment/
    MedicalBox.cs           grabbable object (already detected by RobotGripper? to confirm)
    HospitalZones.cs        forbidden zone, infusion station, rest position (gizmos + visuals)
```

`QnxNetworkClient` and `SimulationMode` implement the **same `IQnxLink` interface**: the rest of the code does not know whether it talks
to QNX or to the simulator. A simple Inspector choice (`Mode: Simulation | QNX`) switches between them.

### 3.2 Robot states on the Unity side and mapping to QNX

| Unity state | Origin | Rule |
|---|---|---|
| `IDLE` | QNX `ACTIVE` + robot `IDLE` | commands allowed |
| `MOVING` | robot `MOVING` (QNX order) **or** keyboard driving | |
| `ARM_ACTIVE` | arm moving (E/A) | Unity local |
| `GRIPPING` | gripper closed on an object | Unity local |
| `DELIVERING` | robot `DISPENSING` (QNX) **or** carrying the MedicalBox | |
| `WARNING` | `patient.alert == 1`, or data older than 300 ms | movement allowed, **handling (gripper) forbidden** |
| `SAFE_HOLD` | QNX `HOLD` (reason = `hold_reason`) **or** Unity watchdog (TCP loss, data > 500 ms, QNX process `ok:false`, critical alert) | everything frozen, explicit resume required |
| `EMERGENCY_STOP` | local stop button/key or "Operator stop" | same as SAFE_HOLD, operator resume only |

Strict priority (strongest first): **EMERGENCY_STOP > SAFE_HOLD > WARNING > network commands > keyboard commands**.
Implementation: `SafetyManager` is the only one that can unlock `RobotController`; it runs first
(`[DefaultExecutionOrder(-100)]`), and entering SAFE_HOLD happens in the same frame as the detection:
1) `IDrive.Stop()` + velocities to 0, 2) `IArm.Freeze()`, 3) `IGripper.SetLocked(true)` (the gripper keeps its object and takes no other),
4) `SAFE_HOLD` state, 5) red banner, 6) reason displayed, 7) resume only through the "Resume" button, which sends
`RESUME` to QNX (subject to rules R4/R5); in simulation mode, the same rules are reproduced locally.

### 3.3 Web → Unity mapping

| Web feature | Unity script | UI component |
|---|---|---|
| F1, F2 | `AlertManager`, `SafetyManager` | top banner panel (TMP), full-screen red panel |
| F3, F4, F8, F19 | `DashboardManager` | 5 LED `Image` + TMP, TMP table |
| F5, F6, F7 | `PatientVitalsUI` | TMP + curve (custom UI `Graphic`) |
| F9 | `HospitalZones`, `WorkspaceMapper` | scene sprites (bed, face, infusion, rest) |
| F10, F11 | `RobotController` + your scripts, `RobotStatusUI` | the real animated robot, `SpriteRenderer` tinted by state, pulsing HOLD halo |
| F12, F13 | `ProposalsUI` + `WorkspaceMapper` | markers in the scene, mouse click → x,y mm |
| F14 | `FaultInjectionUI` | Buttons |
| F15, F18 | `ProposalsUI` | TMP_Dropdown, TMP_InputField, ScrollView |
| F16, F17 | `EventLogUI` | ScrollView + timeline (RawImage/Texture2D) |

Nothing is dropped: all 19 features have a destination.

---

## 4. Proposed TCP/JSON protocol (Unity ↔ QNX gateway)

- Port **9090**, TCP, **one JSON line per message** (NDJSON, `\n`). Easy to read in C and in C#.
- Every message has `"type"` and `"t_ms"` (controller clock).
- QNX → Unity, pushed at **10 Hz** (+ immediately on state change):

```json
{"type":"heartbeat","t_ms":123456,"seq":812}
{"type":"robot_state","state":"SAFE_HOLD","reason":"Communication timeout","qnx_state":"HOLD","mode":"HOLD","x":120.0,"y":80.0,"tx":200,"ty":120,"ok":true,"pid":4101,"restarts":1,"dispensed_ml":1.0}
{"type":"patient_vitals","hr":72,"spo2":97,"sys":120,"dia":80,"alert":0,"age_ms":40,"stable_ms":15000,"ok":true,"pid":4099}
{"type":"safety_alert","severity":"CRITICAL","message":"Patient monitoring data unavailable","rule":"R2"}
{"type":"robot_command","command":"MOVE","x":200,"y":120,"speed":80}
{"type":"system_status","supervision":"HAM","uptime_ms":...,"ai":{...},"latency":{...},"limits":{...}}
{"type":"event","seq":57,"level":2,"src":"ctrl","msg":"HOLD: ..."}
{"type":"proposal_log","cmd":"MOVE","source":"ia","accepted":false,"rule":"R6","reason":"...","rationale":"..."}
```

- Unity → QNX:

```json
{"type":"hello","client":"unity","version":1}
{"type":"heartbeat","t_ms":...}
{"type":"operator_command","op":"HOLD|RESUME|DESAT|CRASH_ROBOT|...","id":17}
{"type":"proposal","id":18,"cmd":"MOVE","x":200,"y":120,"speed":80,"dose_ml":0,"source":"unity"}
```
reply: `{"type":"verdict","id":18,"accepted":true,"rule":"OK","reason":"..."}`

### Change on the QNX side (gateway.c only)
- A second listening socket `--unity-port 9090` in `mg_gateway`, **at the same low priority (10)**: Unity cannot delay
  the critical path monitor → controller → robot.
- One thread per Unity client: every 100 ms it calls the same `MG_MSG_GET_STATE` as `/api/state`, splits the reply into the typed
  messages above, emits `safety_alert` on transitions (ACTIVE→HOLD, `monitor_ok`/`robot_ok` false, `alert` 2) and reads incoming lines
  (`operator_command` → `MG_MSG_INJECT`, `proposal` → `MG_MSG_PROPOSAL`).
- **No change** to `mg_proto.h`, the controller, the robot, the monitor or the validator. The web interface and `ai_service.py`
  keep working in parallel on port 8080 (useful for the demo and as a fallback).

---

## 5. Points to settle before writing the code

1. **Who owns the robot position?** QNX simulates a **fixed 2D arm** in a 400 × 300 mm workspace; your Unity robot is **mobile** (wheels)
   with an arm and a gripper. Proposal: *digital twin*. When QNX sends a validated MOVE, Unity drives the robot to the point (mm → world through
   `WorkspaceMapper`); the keyboard (ZQSD, E/A, Space) stays available **only** when the state is IDLE/MOVING/ARM_ACTIVE and QNX is ACTIVE.
   `DISPENSE` at the infusion station = "deliver the MedicalBox to the station". Later, `GRIP`/`RELEASE` can be added as QNX-validated commands.
2. **Your existing scripts**: I do not have access to them. To wrap them properly, I need `RobotMovement.cs`, `RobotArm.cs`,
   `RobotGripper.cs` (names of the speed/angle fields, open/close methods, how the object is attached). Without them, the adapter
   locks them by disabling the component (`enabled = false`) and zeroing the `Rigidbody2D`, which works but is less precise.
3. **2D view**: the Q/D rotation suggests a **top-down view**. Is that right (and not a side view)? It changes the coordinate mapping.
4. **Versions**: TextMeshPro (included in Unity 6 through `com.unity.ugui`) and the **Input System** or the old `Input.GetKey`? I assume the old
   `Input` if your scripts use `Input.GetKey`.

---

## 6. Incremental delivery plan (after your approval)

1. **Step 2** — `Communication/` + `Safety/` + `SimulationMode` + `RobotController`/adapters → robot that goes into SAFE_HOLD in simulation.
2. **Step 3** — `UI/` (dashboard, alerts, log, proposals, faults) + detailed Inspector guide.
3. **Step 4** — `gateway.c` change (port 9090) + end-to-end test with `run_sim.sh`, then QNX.

Each step is delivered in `/mnt/project-files/mediguard/unity/` with a "which script goes where, which references to wire" guide.

*Software demonstration, not a certified medical device.*
