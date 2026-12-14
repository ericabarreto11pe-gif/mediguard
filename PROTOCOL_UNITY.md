# MediGuard — Unity side of the Shared Protocol v1

Unity implements the **MediGuard Shared Protocol v1** (the specification shared by the QNX 8.0
safety controller, the Node.js bridge, the React Command Center and this Unity simulator).
This file documents **what Unity sends, what it expects, and how it maps the protocol onto
the digital twin**. Principle: **QNX decides, Unity executes and reports raw facts.**

| Item | Value |
|------|-------|
| Transport | TCP, Unity is the **client**, the QNX gateway is the **server** |
| Default endpoint | `10.73.111.155:9090` (Windows PC hosting the QNX VM, port forwarded to the VM) |
| Framing | one JSON object per line (NDJSON), UTF-8, `\n` terminated, max 16 KiB |
| Envelope | `v:1`, `type`, `src:"unity"`, `t_ms` (epoch ms), `id` on requests |
| Unity telemetry | `robot_telemetry` + `payload_telemetry` + `obstacle` every **50 ms** (20 Hz) |
| QNX heartbeat | 20 Hz |
| Unity local watchdog | no message from QNX for **400 ms** ⇒ the robot freezes itself (`local_watchdog: true`); kept below the QNX C1 limit (500 ms) and above typical Wi-Fi heartbeat jitter |
| QNX watchdog (C1) | no Unity telemetry for **500 ms** ⇒ QNX `SAFE_HOLD` |
| Reconnect | every 1 s |

Implementation:

- `Assets/MediGuard/Scripts/Network/QnxLink.cs` — TCP client, message mapping, request gateway
- `Assets/MediGuard/Scripts/Network/QnxSimulator.cs` — built-in v1 QNX emulator (same rules, used when the PC is unreachable)
- `Assets/MediGuard/Scripts/Network/MiniJson.cs` / `JsonLine.cs` — JSON reader / writer

---

## 1. Mission sequence

```
Unity                                                      QNX 8.0 controller
  | -- hello ------------------------------------------------> |
  | -- robot_telemetry / payload_telemetry / obstacle 20 Hz --> |
  | <------------------------------------------- heartbeat 20 Hz |
  | <------------------------- controller_state (5 Hz + change) |
  |                                                            |
  | -- mission_create {id, room, item, target, home} ---------> |  rules M1..M5
  | <--------------------- verdict {accepted, mission_id, ...}  |
  | <-------------------------------- robot_command LOAD ------ |
  |    pharmacy: label scan, grasp, double verification        |
  | -- robot_telemetry {last_action_done:"LOAD"} -------------> |
  | <------------- robot_command MOVE_PATH {purpose:DELIVERY} - |
  | -- robot_telemetry {last_action_done:"ARRIVED"} ----------> |
  | <-------------------------------- robot_command RELEASE --- |
  |    wristband scan, handover                                 |
  | -- robot_telemetry {last_action_done:"RELEASE"} ----------> |
  | <--------------- robot_command MOVE_PATH {purpose:RETURN} - |
  | -- robot_telemetry {last_action_done:"ARRIVED_HOME"} -----> |
  | <------------------------ mission_update {status:COMPLETED} |
```

Measured on 2026-12-06 against the real QNX controller over Wi-Fi: mission `MSN-202` validated
in **21 ms**, completed end to end (LOAD → MOVE_PATH → RELEASE → RETURN → COMPLETED).

---

## 2. Unity → QNX

### 2.1 Streams (every 50 ms)

```json
{"type":"robot_telemetry","v":1,"src":"unity","t_ms":1765050529000,"mode":"MOVING","x":10.42,"y":11.20,"heading_deg":90.0,"speed_mps":0.85,"speed_limit":1.00,"path_remaining":3.10,"battery_pct":97.5,"gripper":"CLOSED","arm":"STOWED","local_watchdog":false,"last_action_done":null,"unity_state":"DELIVER","mission_id":"MSN-202"}
{"type":"payload_telemetry","v":1,"src":"unity","t_ms":1765050529000,"sensor_seq":812,"present":true,"attached":true,"detected":true,"grip_force_n":42.0,"tilt_deg":1.2,"slip_mm":0.0,"on_ground":false,"x":10.40,"y":11.30,"box_id":"MED-001"}
{"type":"obstacle","v":1,"src":"unity","t_ms":1765050529000,"present":false,"distance_m":99.00}
```

`last_action_done` is sent **once** (`LOAD`, `ARRIVED`, `RELEASE`, `ARRIVED_HOME`), then `null`.
`unity_state`, `mission_id` and `box_id` are optional fields; QNX ignores them for its decisions.

Unity state machine → protocol `mode`:

| Unity state | `mode` |
|-------------|--------|
| `IDLE` | `IDLE` |
| `GO_TO_CABINET`, `PICK`, `VERIFY` | `LOADING` |
| `DELIVER` | `MOVING` |
| `HANDOVER` | `DELIVERING` |
| `RETURN` | `RETURNING` |
| `SAFE_STOP` | `PAUSED` (after a QNX `PAUSE`) or `HOLD` |

### 2.2 Requests (each answered by one `verdict` with the same `id`)

| `type` | Fields | Sent by |
|--------|--------|---------|
| `hello` | `client:"unity"`, `version:1`, `restarted` | on connect |
| `mission_create` | `room`, `item`, `priority`, `notes`, `target_x`, `target_y`, `home_x`, `home_y` | NURSE STATION, bedside tablet, `M` key |
| `recovery_request` | `decision:"RESUME"\|"ABORT_RETURN"`, `confirmed:true` | RESUME / ABORT buttons, `R` / `X` keys |
| `recovery_action` | `action:"RESECURE_PAYLOAD"` | RESECURE button (staff put the package back) |
| `emergency_stop` | — | EMERGENCY STOP button, `S` key |
| `mission_cancel` | `mission_id` | ABORT while QNX is not holding |
| `fault_inject` / `fault_clear` | `fault` (or `"ALL"`) | FAULT INJECTION bar |
| `safety_event` | `code:"WRONG_PATIENT"\|"VERIFY_FAILED"\|"BOX_NOT_FOUND"`, `detail`, `mission_id` | the robot's identity check failed (wristband or label): QNX applies SAFE_HOLD (I1 / I2) |

Every request also carries `operator` (`"Unity nurse station"` by default).

```json
{"type":"mission_create","v":1,"src":"unity","t_ms":1765050529000,"room":"201","item":"PARACETAMOL 1g","priority":"URGENT","notes":"MED-001 1 tab for P-012 (Unity room 12)","target_x":10.42,"target_y":11.20,"home_x":8.80,"home_y":6.05,"id":3,"operator":"Unity nurse station"}
{"v":1,"type":"verdict","src":"qnx","id":3,"request":"mission_create","accepted":true,"rule":"M1-M5","reason":"MSN-202 validated: PARACETAMOL 1g to room 201","mission_id":"MSN-202","t_ms":5230}
```

---

## 3. QNX → Unity

| `type` | Unity reaction |
|--------|----------------|
| `heartbeat` | feeds the local watchdog; the interval is drawn on the **QNX HEARTBEAT INTERVAL** chart |
| `controller_state` | HUD controller row (`ctrl_state`, `hold_rule`, `hold_reason`, `speed_limit`, payload status). When QNX holds, the robot is frozen defensively even before the `HOLD` command arrives |
| `robot_command` | executed as below, then acknowledged with `ack {id}` |
| `verdict` | accepted `mission_create` ⇒ the robot prepares the mission and waits for `LOAD`; refusals are shown with their rule (e.g. `M2`, `S3`) |
| `mission_update` | missions created from the React Command Center are adopted by Unity |
| `event`, `alert` | shown in the event log and the decision banner |
| `fault_apply` | applies the physical fault in the twin (see §5) |

| `robot_command` | Unity behaviour |
|-----------------|-----------------|
| `LOAD` | go to the pharmacy, scan labels, grasp, double verification (box, dose, patient, load cell) → `last_action_done:"LOAD"`. A failed verification puts the robot in local `SAFE_STOP` |
| `MOVE_PATH` `purpose:"DELIVERY"` | NavMesh drive to the patient's bedside → `ARRIVED` |
| `RELEASE` | wristband scan, handover → `RELEASE` |
| `MOVE_PATH` `purpose:"RETURN"` | drive back to the dock → `ARRIVED_HOME` |
| `PAUSE` / `HOLD` | freeze in place (`SAFE_STOP`, red beacon); the gripper keeps the box |
| `RESUME` | leave PAUSE / HOLD / local watchdog freeze and continue the current step |
| `SET_SPEED_LIMIT` `factor` | scale the nominal speed |
| `REGRIP` | package back in the gripper, slip reset |
| `CLEAR_PAYLOAD` | the robot is empty (staff removed the package) |

---

## 4. Coordinates and rooms

The protocol world is a top view in metres (x right, y up). Unity is y-up 3D, so
`protocol (x, y) = (unity.x + 10, unity.z + 10)` (`QnxLink.worldOffset`).
`heading_deg = 90 - unity yaw` (0 = +x, counter-clockwise).

Unity rooms are mapped to QNX room numbers with `QnxLink.roomMap`:

| Unity room | Patient | QNX room |
|-----------|---------|----------|
| 12 | P-012 DUPONT Martin | 201 |
| 14 | P-014 MOREAU Claire | 202 |
| 15 | P-015 BENALI Ahmed | 203 |

The bedside position is sent as `target_x/target_y` and the dock as `home_x/home_y`; the QNX
`MOVE_PATH` path ends at those points.

---

## 5. Faults

| HUD button | Protocol | Expected QNX decision |
|------------|----------|-----------------------|
| SENSOR FREEZE | `fault_inject SENSOR_FREEZE` → `fault_apply` | P5: `sensor_seq` frozen > 1 s ⇒ SAFE_HOLD |
| NETWORK LOSS | `fault_inject COMM_LOSS` + local link cut | Unity watchdog freeze (400 ms), QNX C1 SAFE_HOLD (500 ms) |
| OBSTACLE | `fault_inject OBSTACLE`, person walks into the path | O1: WARNING + `PAUSE` until the path is clear |
| PACKAGE DROP | box falls (`attached:false`, `on_ground:true`) | P3: `DROPPED` ⇒ SAFE_HOLD, human intervention (RESECURE) |
| UNSTABLE | tilt / low grip force | P1: `UNSTABLE`, WARNING, speed 40 % |
| WRONG BOX / WRONG PATIENT | local double verification fails, reported with `safety_event` | robot `SAFE_STOP` (local interlock) and QNX `SAFE_HOLD` + CRITICAL alert (I2 / I1); after `recovery_request` the robot scans again |
| PATIENT ALARM | vital-signs alarm (local) | red alert at the nurse station, alarm sound |
| RESET | `fault_clear ALL` | — |

## 6. Recovery

After any hold, QNX requires a `recovery_request` (rules S1–S6, including **S3: 3 s of healthy
Unity link**). If QNX is not holding but Unity froze on its local watchdog, QNX answers
`accepted:true, rule:"S0"` and sends `RESUME`. QNX often starts in `SAFE_HOLD [C1]` before
Unity connects: press **RESUME** once before the first mission.

*Software demonstration, not a certified medical device. All patients are fictional.*
