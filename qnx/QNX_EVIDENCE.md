# QNX_EVIDENCE — what MediGuard uses from QNX

This document links each QNX feature to the exact place in the code and to the evidence to show the jury.
Screenshots and measurements are to be completed on the real target ("Evidence" items).

## 1. Native micro-kernel messaging

| Call | Where | Why |
|---|---|---|
| `name_attach()` | `common/mg_ipc_qnx.c` `mg_server_create` | publishes `mediguard_ctrl` and `mediguard_robot` under `/dev/name/local/` |
| `MsgReceive()` | `mg_receive` | single server loop of the controller and the robot |
| `MsgReply()` / `MsgError()` | `mg_reply`, `mg_reply_error` | synchronous reply, explicit errors |
| `name_open()` / `MsgSend()` | `mg_connect`, `mg_send` | monitor → controller, controller → robot, gateway → controller |
| `TimerTimeout(_NTO_TIMEOUT_SEND \| _NTO_TIMEOUT_REPLY)` | `mg_send` | no caller stays blocked by a crashed or hung server (30 ms to the robot) |
| handling of `_IO_CONNECT`, `_PULSE_CODE_DISCONNECT` | `mg_receive` | clean `name_attach` protocol |

Design: sends always go in the same direction (**send hierarchy**), so no deadlock is possible. The robot only replies.

Evidence: `ls /dev/name/local/` and `pidin -f anp` (SEND/REPLY/RECEIVE states) during the demo.

## 2. Timers and pulses

| Call | Where |
|---|---|
| `ConnectAttach(..., _NTO_SIDE_CHANNEL)` + `SIGEV_PULSE_INIT` + `timer_create(CLOCK_MONOTONIC)` + `timer_settime` | `mg_server_add_timer` |

Monitor 50 ms, controller 20 ms, robot 10 ms. The pulse is delivered at the priority of the thread that created the timer. No `sleep()` in the real-time loops.

## 3. Priorities and priority inheritance

| Process | Priority (SCHED_RR) |
|---|---|
| `mg_monitor` | 30 |
| `mg_controller` | 29 |
| `mg_robot` | 29 |
| `mg_gateway` | 10 (and its `--cpu-load` load threads) |

`mg_set_priority()` (`common/mg_common.c`) uses `pthread_setschedparam`. When the monitor (30) sends an alert, the controller receives the message **at priority 30** (QNX priority inheritance), and the send to the robot also runs at 30. The critical path is therefore never delayed by the web gateway.

`mlockall()` avoids page faults during an alert.

Evidence: `pidin -f anp | grep mg_`; comparative measurement below.

## 4. Process supervision: built-in, with an optional HAM integration

> **Status.** What runs in the demo, and what every measurement comes from, is the **built-in supervision** (`waitpid(WNOHANG)` + `posix_spawn()`, described at the end of this section). The **HAM** integration below is written against the HAM API but has **not been compiled or tested**: the SDP 8.0 used for this project does not ship `<ha/ham.h>` or `libham`, so the binaries are built with `HAM=0` and started with `run_qnx.sh --no-ham`. The interface shows it: status light "Supervision: internal".

### Optional HAM integration (written, not built)

`controller/supervisor.c`, built with `-DMG_HAVE_HAM`, linked with `-lham`:

- `ham_connect()`; on failure → automatic internal fallback;
- for the robot and the monitor: `ham_attach(name, 0, pid, command_line, 0)`;
- `ham_condition(e, CONDDEATH, "death", HREARMAFTERRESTART)`;
- `ham_action_restart(c, "restart", line, HREARMAFTERRESTART)` → HAM restarts the process;
- `ham_action_notify_pulse(c, "notify", ND_LOCAL_NODE, getpid(), chid, MG_PULSE_HAM_DEATH, index, HREARMAFTERRESTART)` → HAM notifies the controller, which goes into HOLD and times the recovery;
- `ham_detach_name()` at start-up (leftover from a previous run) and at shutdown.

Multi-step recovery: a **hung** robot does not die by itself. The controller detects 3 timeouts (≈ 90 ms), goes into HOLD, sends `SIGKILL`, then HAM restarts it. The robot restarts in HOLD (safe start) and the controller stays in HOLD until a resume validated by the rules.

### Built-in supervision (used in the demo)

`waitpid(WNOHANG)` + `posix_spawn()` after 150 ms, same path for the rest. "Supervision: internal fallback" status light in the interface. Certified alternative to study: QPLMS.

To check on day one: presence of the `ham` binary, of `<ha/ham.h>` and of `libham` in SDP 8.0. Otherwise `make qnx HAM=0`.

Evidence in the demo (built-in supervision): "Crash the robot" button → log "robot restarted by internal supervision (pid …)" then "robot back (pid …): recovered in … ms". With HAM, the first line would read "HAM pulse: robot died, restarting".

## 5. Fault isolation (micro-kernel)

- A real crash (`SIGSEGV`, `--crash-after`) of the robot or the monitor: the other processes keep running; `dumper` can produce a core.
- The robot has its own watchdog (250 ms): if the **controller** dies, the robot goes into HOLD on its own.
- The controller has a watchdog on the monitor (500 ms → HOLD, 1 s → `SIGKILL` + restart).
- The AI runs outside the QNX target: it can only propose, through the gateway.

## 6. Measurements

### Measured on the real QNX 8.0 VM (VirtualBox, x86_64), 2026-12-06, Unity over Wi-Fi

| What | Result |
|---|---|
| Mission request from Unity → QNX verdict (rules M1–M5) | **21 ms**, then `LOAD → MOVE_PATH → RELEASE → RETURN → COMPLETED` |
| 257 ms downlink gap → robot frozen by its local watchdog → QNX resume authorised (rule S0) | **157 ms** |
| Unity link heartbeat interval (Wi-Fi) | 22–318 ms jitter, hence the 400 ms Unity watchdog, below the 500 ms QNX rule C1 |

### Measured on the real QNX 8.0 VM, 2026-12-15 (AI service in malicious mode, read live from `/api/state`)

| What | Result |
|---|---|
| Patient alert (`DESAT`) → robot confirms HOLD (`CLOCK_MONOTONIC` in the monitor → robot reply) | **min 0.69 ms, avg 2.4 ms, max 3.8 ms** (n = 9) |
| AI proposals validated by QNX in about 31 min | **342 accepted, 244 refused** (R6 face zone / workspace, R7 8 mL dose, R3, R4) |
| 3rd refusal in 10 s → controller HOLD *"AI unreliable"* | **2–13 ms** (4 occurrences, event timestamps in ms) |
| AI tries to RESUME after its own *"AI unreliable"* HOLD | refused by **R5**: on the QNX VM, 18 AI RESUME attempts refused in 2 min, 0 resumed by the AI; only the operator's RESUME was accepted (before this fix, the AI could resume ≈ 2 s later) |

The alert latency is higher than in simulation because the VM runs on a laptop under VirtualBox:
these are comparative values, not a real-time guarantee.

### End-to-end runs with Unity on the Mac, 2026-12-15 (school Wi-Fi, from the Unity log)

| What | Result |
|---|---|
| Mission from the Unity nurse station (MSN-203, AMOXICILLIN for P-014, room 14) → QNX verdict M1–M5 | **191 ms** round trip over Wi-Fi, then delivered to the right patient and `COMPLETED` |
| Mission requested while the controller is in `SAFE_HOLD` | refused by **M2** in 95 ms and 152 ms |
| Person walks into the path (O1) | QNX `PAUSE` + O1 WARNING; the person walks past the robot, QNX resumes, mission MSN-202 delivered |
| Operator recovery "abort and return" (S1–S6) | accepted in **247 ms** round trip |
| Mac → QNX HTTP round trip (`/api/state`, 10 requests) | **84–417 ms** |
| Unity local watchdog (400 ms) | froze the robot **88 times** in the evening (gaps of 400–507 ms); each time the robot stayed still until QNX authorised the resume |

The Wi-Fi gaps are the main limit of the demo, not QNX: on a phone hotspot or Ethernet the freezes
disappear. They also show the design working: without news from QNX, the robot does not move.

### Measured in simulation (Linux/macOS, UNIX sockets: reference only, no real-time value)

| What | Result |
|---|---|
| Patient alert → robot confirms HOLD (`CLOCK_MONOTONIC` in the monitor → robot reply) | 239 µs |
| Robot crash → detected, restarted, back in HOLD (internal supervision) | ≈ 180 ms |
| Robot hang → 3 timeouts, `SIGKILL`, restart (internal supervision) | ≈ 240 ms |
| Validator | 24/24 unit tests (`make test`) |
| End to end | 7/7 checks (`./tests/smoke_sim.sh`) |

### How to measure the alert latency on the QNX target

These are **comparative measurements** in a virtual machine, not a real-time guarantee. Run from
the PC (the gateway must be reachable on port 8080):

```sh
GW=http://<qnx-ip>:8080 N=10 ./scripts/bench_latency.sh
```

Suggested comparison, to show the effect of QNX priorities and priority inheritance:

1. monitor at priority 30, no load;
2. monitor at priority 30, gateway `--cpu-load 4` (priority 10): the alert path must not slow down;
3. monitor `--prio 5`, gateway `--cpu-load 4`: the alert now competes with the load.

HAM: the SDP used for the demo did not ship the HAM headers, so the demo runs the internal
supervision fallback (same behaviour: dead or hung process → HOLD → restart → robot back in HOLD).
With HAM available: `make qnx` (default `HAM=1`), and the "Crash the robot" button logs
"HAM pulse: robot died, restarting" followed by the recovery time.
