# MediGuard Shared Protocol — v1

Single specification shared by the **React Command Center**, the **Node.js bridge**, the **QNX 8.0 safety controller** and the **Unity 6 robot simulator**.

Reference implementation (simulated): `dashboard/src/protocol/protocol.js`, `dashboard/src/sim/qnxSim.js` (QNX behaviour) and `dashboard/src/sim/unitySim.js` (Unity behaviour). The headless test `dashboard/scripts/protocol-selftest.mjs` runs the hackathon scenario against them.

## 1. Architecture and authority

```
React Command Center  <-- WebSocket, 1 JSON object per frame -->  Node.js bridge (:8787)
Node.js bridge        <-- TCP, NDJSON (1 JSON object per line) -->  QNX gateway (:9090)
Unity 6 simulator     <-- TCP, NDJSON -->                           QNX gateway (:9090) (directly, or relayed by the bridge)
```

| Component | Responsibility | Never does |
|---|---|---|
| **QNX** | Only safety authority: validates missions (M-rules), classifies the payload (P-rules), watchdogs (C-rules), imposes SAFE_HOLD, validates recovery (S-rules). Answers every request with a `verdict`. | Trust a client's opinion of safety |
| **Unity** | Executes `robot_command`, reports raw sensor facts, simulates physical faults. Local watchdog: freezes itself if QNX is silent > 400 ms (stricter, never more permissive). | Classify the payload or resume by itself |
| **React** | Displays state, sends requests (missions, faults, acknowledgements, recovery). | Compute a safety state |
| **Bridge** | Forwards messages verbatim; simulates network faults (COMM_LOSS, NETWORK_DELAY) for the lab. | Make a safety decision |

## 2. Envelope

Every message is a JSON object with:

| Field | Type | Meaning |
|---|---|---|
| `v` | int | Protocol version, `1` |
| `type` | string | Message type (below) |
| `src` | string | `qnx`, `unity`, `ui`, `bridge` |
| `t_ms` | int | Sender clock in ms (QNX: controller monotonic clock) |
| `id` | int | Requests only. Echoed in the `verdict`. |

Unknown fields must be ignored (forward compatibility). Unknown `type` from a client gets `verdict {accepted:false, rule:"R0"}`.

## 3. Allowed states

| Enum | Values |
|---|---|
| Controller state `ctrl_state` | `STARTING`, `ACTIVE`, `WARNING`, `SAFE_HOLD`, `EMERGENCY_STOP`, `RECOVERY` |
| Robot mode | `IDLE`, `LOADING`, `MOVING`, `DELIVERING`, `RETURNING`, `PAUSED`, `HOLD`, `OFFLINE` |
| Payload status | `NONE`, `SECURED`, `UNSTABLE`, `SLIPPING`, `DROPPED`, `LOST` |
| Severity | `NORMAL`, `INFO`, `WARNING`, `CRITICAL` |
| Mission status | `REQUESTED`, `REJECTED`, `VALIDATED`, `LOADING`, `IN_TRANSIT`, `PAUSED`, `ON_HOLD`, `ARRIVED`, `DELIVERED`, `RETURNING`, `COMPLETED`, `ABORTED` |
| Priority | `ROUTINE`, `URGENT`, `STAT` |
| Fault | `PACKAGE_UNSTABLE`, `PACKAGE_DROP`, `PACKAGE_LOST`, `COMM_LOSS`, `NETWORK_DELAY`, `UNITY_CRASH`, `SENSOR_FREEZE`, `OBSTACLE` |

Mapping to the existing C code (`common/mg_proto.h`): `MG_CS_STARTING` = `STARTING`, `MG_CS_ACTIVE` = `ACTIVE`/`WARNING`/`RECOVERY`, `MG_CS_HOLD` = `SAFE_HOLD`/`EMERGENCY_STOP`. Robot `MG_RM_DISPENSING` = `DELIVERING`.

### Controller state machine

```
STARTING --self-test + Unity link--> ACTIVE <--> WARNING   (P1 unstable, C2 latency, O1 obstacle)
ACTIVE/WARNING/RECOVERY --any critical rule--> SAFE_HOLD
any state --emergency_stop--> EMERGENCY_STOP
SAFE_HOLD/EMERGENCY_STOP --recovery_request accepted (S1..S6)--> RECOVERY (30 % speed, 3 s) --> ACTIVE
```

Payload severity: `SECURED`/`NONE` → NORMAL, `UNSTABLE` → WARNING, `SLIPPING`/`DROPPED`/`LOST` → CRITICAL.

## 4. Safety rules (decided by QNX)

| Rule | Condition | Reaction |
|---|---|---|
| M1 | Patient and room exist | reject mission |
| M2 | Controller is `ACTIVE` | reject mission |
| M3 | Robot not busy with another mission | reject mission |
| M4 | Item is on the patient's active prescription | reject mission |
| M5 | Unity link healthy | reject mission |
| P1 | tilt > 12° or grip force < 28 N | `UNSTABLE`, WARNING, speed 40 % |
| P2 | slip > 10 mm | `SLIPPING`, SAFE_HOLD (stop before the fall) |
| P3 | `!attached && on_ground` | `DROPPED`, SAFE_HOLD, human intervention |
| P4 | `!attached`, or not detected > 1 s during a mission | `LOST`, SAFE_HOLD |
| P5 | `sensor_seq` unchanged > 1 s while carrying | SAFE_HOLD (unknown = unsafe) |
| C1 | No Unity telemetry > 500 ms | SAFE_HOLD |
| C2 | Unity → QNX latency > 300 ms | WARNING, speed 50 % |
| O1 | Obstacle reported | WARNING, robot `PAUSE` until clear |
| OP1 | `operator_hold` | SAFE_HOLD |
| OP2 | `emergency_stop` | EMERGENCY_STOP |
| I1 | `safety_event WRONG_PATIENT` (wristband ≠ prescribed patient) | SAFE_HOLD + CRITICAL alert, handover refused |
| I2 | `safety_event VERIFY_FAILED` / `BOX_NOT_FOUND` (wrong medication) | SAFE_HOLD + CRITICAL alert |
| S1 | All CRITICAL alerts acknowledged | recovery refused otherwise |
| S2 | No active fault | recovery refused otherwise |
| S3 | Unity link healthy for 3 s | recovery refused otherwise |
| S4 | Robot stationary | recovery refused otherwise |
| S5 | Payload `SECURED`, or decision `ABORT_RETURN` | recovery refused otherwise |
| S6 | Operator named and checklist confirmed | recovery refused otherwise |

## 5. UI → QNX requests (via the bridge)

Every request has `id`, `src:"ui"` and `operator` (name of the staff member on duty). Each gets exactly one `verdict`.

| `type` | Fields |
|---|---|
| `hello` | `client` → answered by `welcome` |
| `heartbeat` | — (1 Hz, informational: the UI is not safety-critical) |
| `mission_create` | `patient_id`, `item`, `priority`, `notes` |
| `mission_cancel` | `mission_id` |
| `operator_hold` | — |
| `emergency_stop` | — |
| `fault_inject` | `fault` |
| `fault_clear` | `fault` or `"ALL"` |
| `alert_ack` | `alert_id` |
| `recovery_action` | `action: "RESECURE_PAYLOAD"` (staff put the package back; QNX sends `REGRIP`) |
| `recovery_request` | `incident_id`, `decision: "RESUME" \| "ABORT_RETURN"`, `confirmed: bool`, `comment` |

QNX always sends `robot_command RESUME` when leaving SAFE_HOLD / EMERGENCY_STOP (after `RECOVERY` is entered) and when going from STARTING to ACTIVE.

If `recovery_request` arrives while QNX is **not** holding but the robot reports `local_watchdog: true` (it froze after a short downlink loss), QNX answers `accepted:true, rule:"S0"` and sends `RESUME`.

Unity's own operator buttons use the same `emergency_stop`, `operator_hold` and `recovery_request` messages with `src:"unity"`.

```json
{"v":1,"type":"mission_create","id":12,"src":"ui","t_ms":1764163200000,"operator":"Nurse Kim","patient_id":"P-1004","item":"Insulin glargine 20 IU","priority":"URGENT","notes":""}
{"v":1,"type":"verdict","src":"qnx","id":12,"request":"mission_create","accepted":true,"rule":"M1-M5","reason":"MSN-201 validated: Insulin glargine 20 IU to room 204","mission_id":"MSN-201","t_ms":5230}
```

`verdict` fields: `id`, `request`, `accepted`, `rule`, `reason`, plus optional `mission_id`, `checks` (for recovery).

## 6. QNX → UI

| `type` | Rate | Fields |
|---|---|---|
| `welcome` | on `hello` | `protocol`, `controller`, `missions[]`, `alerts[]`, `events[]`, `incident`, `limits` |
| `system_state` | 5 Hz | `ctrl_state`, `hold_reason`, `hold_rule`, `uptime_ms`, `speed_limit` (0..1), `warnings[{code,msg}]`, `faults[]`, `links{unity{ok,age_ms,latency_ms}}`, `recovery{checks[{id,label,ok,detail}],ready}` (only when held), `active_mission_id`, `incident_id` |
| `robot_state` | 5 Hz | `online`, `mode`, `x`, `y`, `heading_deg`, `speed_mps`, `speed_limit`, `battery_pct`, `gripper`, `arm`, `local_watchdog` |
| `payload_state` | 5 Hz | `status`, `severity`, `rule`, `sensor_ok`, `grip_force_n`, `tilt_deg`, `slip_mm`, `attached`, `on_ground`, `detected`, `x`, `y` |
| `mission_update` | on change | `mission{mission_id, patient_id, patient_name, room, item, priority, requested_by, notes, status, created_ms, updated_ms, history[{t_ms,status,note}]}` |
| `alert` | on change | `alert_id`, `t_ms`, `severity`, `code` (rule), `title`, `message`, `active`, `acked`, `acked_by`, `mission_id` |
| `event` | on change | `seq`, `t_ms`, `level` (`INFO`/`WARNING`/`CRITICAL`/`SUCCESS`), `src`, `msg` |
| `incident` | on change | `incident{incident_id, kind, rule, reason, opened_ms, closed, closed_ms, mission_id, robot_at, payload_status, timeline[{t_ms,text}], actions[], resolution{decision,operator,comment,t_ms}}` |
| `verdict` | per request | see §5 |

## 7. Unity → QNX

| `type` | Rate | Fields |
|---|---|---|
| `hello` | on connect | `client:"unity"`, `version:1`, `restarted` (bool) |
| `robot_telemetry` | 10–20 Hz | `mode`, `x`, `y`, `heading_deg`, `speed_mps`, `speed_limit`, `path_remaining`, `battery_pct`, `gripper` (`OPEN`/`CLOSED`), `arm` (`STOWED`/`ACTIVE`), `local_watchdog` (bool), `last_action_done` (`LOAD`/`RELEASE`/`ARRIVED`/`ARRIVED_HOME`/null, sent once) |
| `payload_telemetry` | 10–20 Hz | `sensor_seq` (increments on each fresh reading), `present`, `attached`, `detected`, `grip_force_n`, `tilt_deg`, `slip_mm`, `on_ground`, `x`, `y` |
| `obstacle` | 10–20 Hz | `present`, `distance_m` |
| `ack` | optional | `id` of a `robot_command` (ignored safely) |
| `safety_event` | on event | `id`, `code` (`WRONG_PATIENT`, `VERIFY_FAILED`, `BOX_NOT_FOUND`), `detail`, `mission_id` — the robot's identity check failed; answered by a `verdict` (rules I1 / I2) |

Unity may add optional fields (for example `arm_angle`, `gripper_open`, or a `payload_hint` with its own classification). QNX ignores them for decisions.

## 8. QNX → Unity

| `type` | Rate | Fields |
|---|---|---|
| `heartbeat` | 20 Hz | — (Unity freezes itself if none for 400 ms) |
| `controller_state` | 5 Hz + on change | `ctrl_state`, `hold_reason`, `hold_rule`, `speed_limit`, `payload_status`, `payload_severity`, `active_mission_id` |
| `robot_command` | on decision | `id` (increasing), `command`, plus parameters below |
| `event`, `alert`, `mission_update` | on change | Same messages as QNX → UI (§6), forwarded for the Unity HUD. Optional for Unity to display |
| `fault_apply` | lab only | `fault`, `active` (bool) — physical faults: `PACKAGE_UNSTABLE`, `PACKAGE_DROP`, `PACKAGE_LOST`, `SENSOR_FREEZE`, `OBSTACLE`, `UNITY_CRASH` |

`robot_command.command`:

| Command | Parameters | Unity behaviour |
|---|---|---|
| `LOAD` | — | Arm picks the package at the pharmacy (≈2 s), then `last_action_done:"LOAD"` |
| `MOVE_PATH` | `path: [[x,y],...]`, `purpose: "DELIVERY" \| "RETURN"` | Follow waypoints; `ARRIVED` or `ARRIVED_HOME` at the end. A path never releases HOLD or PAUSE: it is stored and followed after `RESUME` |
| `SET_SPEED_LIMIT` | `factor` 0..1 | Scale max speed (1.2 m/s nominal) |
| `PAUSE` | — | Stop in place, keep path |
| `HOLD` | — | Freeze drive, arm and gripper (gripper keeps what it holds) |
| `RESUME` | — | Leave PAUSE/HOLD and local watchdog freeze |
| `RELEASE` | — | Hand the package over (≈2 s), then `last_action_done:"RELEASE"` |
| `REGRIP` | — | Package back in the gripper, slip reset to 0 |
| `CLEAR_PAYLOAD` | — | Staff removed the package; robot is empty |

## 9. World coordinates

Metres, 1 Unity unit = 1 m, top view, origin bottom-left, y up. Floor 40 × 20 m. Pharmacy (4, 10). Corridor y = 10. Rooms 201–204 at y = 16.5 (x = 11, 18, 25, 32), doors at y = 13; rooms 205–208 at y = 3.5, doors at y = 7. See `dashboard/src/data/hospital.js`.

## 10. Transport details

- **TCP (QNX gateway, Unity)**: UTF-8, one JSON object per line terminated by `\n`, max 16 KiB per line. On disconnect, QNX applies C1 after 500 ms; the client reconnects every 1 s.
- **WebSocket (bridge ↔ React)**: one JSON object per text frame, `ws://<host>:8787`. The bridge must not buffer more than 1 s of state messages.
- **Network faults** `COMM_LOSS` / `NETWORK_DELAY` are applied by the bridge between QNX and Unity once QNX accepts the `fault_inject` request.

*Software demonstration, not a certified medical device. All patients are fictional.*
