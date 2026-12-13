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

## 4. HAM (High Availability Manager)

`controller/supervisor.c`, built with `-DMG_HAVE_HAM`, linked with `-lham`:

- `ham_connect()`; on failure → automatic internal fallback;
- for the robot and the monitor: `ham_attach(name, 0, pid, command_line, 0)`;
- `ham_condition(e, CONDDEATH, "death", HREARMAFTERRESTART)`;
- `ham_action_restart(c, "restart", line, HREARMAFTERRESTART)` → HAM restarts the process;
- `ham_action_notify_pulse(c, "notify", ND_LOCAL_NODE, getpid(), chid, MG_PULSE_HAM_DEATH, index, HREARMAFTERRESTART)` → HAM notifies the controller, which goes into HOLD and times the recovery;
- `ham_detach_name()` at start-up (leftover from a previous run) and at shutdown.

Multi-step recovery: a **hung** robot does not die by itself. The controller detects 3 timeouts (≈ 90 ms), goes into HOLD, sends `SIGKILL`, then HAM restarts it. The robot restarts in HOLD (safe start) and the controller stays in HOLD until a resume validated by the rules.

Fallback without HAM: `waitpid(WNOHANG)` + `posix_spawn()` after 150 ms, same path for the rest. "Supervision: internal fallback" status light in the interface. Certified alternative to study: QPLMS.

To check on day one: presence of the `ham` binary, of `<ha/ham.h>` and of `libham` in SDP 8.0. Otherwise `make qnx HAM=0`.

Evidence: "Crash the robot" button → log "HAM pulse: robot dead" then "robot back (pid …): recovered in … ms".

## 5. Fault isolation (micro-kernel)

- A real crash (`SIGSEGV`, `--crash-after`) of the robot or the monitor: the other processes keep running; `dumper` can produce a core.
- The robot has its own watchdog (250 ms): if the **controller** dies, the robot goes into HOLD on its own.
- The controller has a watchdog on the monitor (500 ms → HOLD, 1 s → `SIGKILL` + restart).
- The AI runs outside the QNX target: it can only propose, through the gateway.

## 6. Measurements (to fill in on the target)

Measured latency = time of the measurement (`CLOCK_MONOTONIC` timestamp in the monitor) → robot reply confirming HOLD.
These are **comparative measurements** in a virtual machine, not a real-time guarantee.

```sh
GW=http://<ip>:8080 N=10 ./scripts/bench_latency.sh
```

| Configuration | n | min | avg | max |
|---|---|---|---|---|
| Linux simulation (reference, no real-time value) | 1 | 239 µs | 239 µs | 239 µs |
| QNX VM, monitor prio 30, no load | | | | |
| QNX VM, monitor prio 30, gateway `--cpu-load 4` (prio 10) | | | | |
| QNX VM, monitor `--prio 5`, gateway `--cpu-load 4` (prio 10) | | | | |
| Raspberry Pi 4 (if available) | | | | |

Robot recovery time:

| Fault | Supervision | Recovery |
|---|---|---|
| crash (Linux simulation, internal fallback) | internal | ≈ 180 ms |
| hang (Linux simulation, internal fallback) | internal | ≈ 240 ms |
| crash (QNX) | HAM | |
| hang (QNX) | HAM | |
