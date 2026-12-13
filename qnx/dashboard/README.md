# MediGuard Command Center (React)

Hospital staff dashboard for **supervising and securing robotic medical deliveries**. It is the front end of the MediGuard chain:

```
React Command Center  --WebSocket-->  Node.js bridge  --TCP/JSON-->  QNX 8.0 safety controller  --TCP/JSON-->  Unity 6 robot simulator
```

**QNX is the safety authority.** The dashboard only displays state and sends requests; every request is answered by a QNX `verdict`.
Until the bridge, QNX and Unity are connected, the app runs a faithful **in-browser simulation** of QNX and Unity that speaks the exact same protocol (`../protocol/PROTOCOL.md`).

## Run

```sh
cd dashboard
npm install
npm run dev            # http://localhost:5173
npm run test:protocol  # headless end-to-end scenario test (23 checks)
npm run build          # static build in dist/
```

Node.js 20+ required. Top right of the app: choose **Simulation** (default) or **Node.js bridge** (`ws://localhost:8787`).

## Pages

| Page | What it shows |
|---|---|
| Overview | Controller state, Payload Guardian, robot, alerts, link latency, live floor map, current mission, event log |
| Patients | Fictional ward patients with prescriptions; create a delivery |
| Missions | Mission Manager: create (validated by QNX rules M1–M5), live progress, history, cancel |
| Robot | Digital twin map (same coordinates as Unity), telemetry, links and watchdogs |
| Payload Guardian | NORMAL / WARNING / CRITICAL classification, raw sensor facts (tilt, grip, slip), rules P1–P5 |
| Alerts | Alerts with acknowledgement, full event log |
| Fault Injection Lab | One-click faults (package unstable/drop/lost, communication loss, network delay, simulator crash, sensor freeze, obstacle) and the guided hackathon scenario |
| Safe Recovery | Incident report and timeline, step-by-step recovery procedure, live QNX checks S1–S6, human authorisation (resume or abort & return) |

The red **EMERGENCY STOP** and **Hold robot** buttons are always visible in the safety banner.

## Hackathon demo (3 minutes)

1. Fault Injection Lab → **Run scenario**: a delivery of insulin to room 204 (Casey Dubois, fictional) is created and validated by QNX.
2. Mid-corridor the package becomes unstable: Payload Guardian raises **WARNING** (speed 40 %), then detects slipping and QNX imposes **SAFE_HOLD** before the package falls.
3. Safe Recovery: acknowledge the alert, clear the fault, re-secure the payload, sign, request recovery. QNX checks S1–S6, goes to **RECOVERY** (30 % speed) then **ACTIVE**, and the delivery completes.
4. Bonus: **Simulate communication loss** (C1 → SAFE_HOLD, Unity freezes itself) and **Simulate package drop** (P3 → human intervention, abort & return).

## Code map

```
src/protocol/protocol.js   states, message types, request builder (shared vocabulary)
src/sim/qnxSim.js          simulated QNX controller: M/P/C/S rules, missions, alerts, incidents
src/sim/unitySim.js        simulated Unity robot: motion, gripper, payload physics, local watchdog
src/sim/simWorld.js        wires them with JSON serialisation and a faultable network link
src/transport/transport.js SimTransport (in-browser) and WebSocketTransport (Node.js bridge)
src/state/store.jsx        React store, mirror of QNX broadcasts; send() resolves with the verdict
src/pages/*.jsx            the eight pages
scripts/protocol-selftest.mjs  headless scenario test
```

To plug in the real system, write the Node.js bridge (WebSocket :8787 ↔ TCP NDJSON to the QNX gateway) and port `qnxSim.js` logic into `mg_controller` / `mg_gateway`. No change is needed in the React pages.

*Software demonstration, not a certified medical device. All patients and data are fictional.*
