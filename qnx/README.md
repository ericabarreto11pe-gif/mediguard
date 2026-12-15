# MediGuard — the AI proposes, QNX decides

A 2D medical assistance robot where **every action proposed by an AI is validated by a real-time safety controller running on QNX 8.0**. If the patient deteriorates, if the AI proposes something dangerous, answers too late or goes silent, if a process crashes or hangs, the robot goes **into HOLD on its own**, and the controller restarts the failed process itself (built-in supervision; see the HAM note below).

Hackathon category: **Robotics and medical**.

## Why a real-time system?

A robot at a patient's bedside must stop **within a bounded delay** when an alert arrives, whatever else is happening (slow AI, overloaded web UI, crashed service). QNX provides exactly that:

- synchronous messaging `MsgSend/MsgReceive/MsgReply` with **priority inheritance**: the monitor's alert (prio 30) crosses the controller and the robot at its own priority;
- **pulse timers** for drift-free periodic loops (monitor 20 Hz, controller 50 Hz, robot 100 Hz);
- **strict priorities**: the web gateway runs at 10, it cannot delay the critical path;
- **process supervision**: the controller restarts a dead or hung process itself (`waitpid` + `posix_spawn`). This built-in supervision is what runs in the demo. An optional **HAM** (High Availability Manager) integration is written in `controller/supervisor.c` (`-DMG_HAVE_HAM`), but it has **not been compiled or tested**: the SDP used does not ship the HAM headers;
- micro-kernel: a crashing service does not take the rest down.

## Architecture

```
  Mac/PC                         QNX 8.0 (VM, QEMU or Raspberry Pi)
 ┌───────────────┐   HTTP   ┌──────────────┐  MsgSend   ┌────────────────┐  MsgSend  ┌──────────┐
 │ ai_service.py │ ───────▶ │  mg_gateway  │ ─────────▶ │ mg_controller  │ ────────▶ │ mg_robot │
 │ (local Ollama │          │  prio 10     │            │ prio 29        │           │ prio 29  │
 │  or simulated)│          └──────▲───────┘            │ validator      │           │ 100 Hz   │
 └───────────────┘                 │ HTTP               │ supervisor     │           └──────────┘
 ┌───────────────┐                 │                    └──────▲─────────┘
 │ browser       │ ────────────────┘                    MsgSend│ (20 Hz)
 │ 2D interface  │                                      ┌──────┴─────┐       ┌─────────────┐
 └───────────────┘                                      │ mg_monitor │       │ supervision │ waitpid + restart
                                                        │ prio 30    │       └─────────────┘
                                                        └────────────┘
```

Messages only flow **downward** (monitor → controller → robot; gateway → controller): no deadlock is possible. Upward notifications use pulses (timers).

| Program | Role | File |
|---|---|---|
| `mg_monitor` | simulates HR, SpO₂, BP; desaturation scenario | `monitor/monitor.c` |
| `mg_controller` | ACTIVE/HOLD state, alert → HOLD, AI validation, supervision | `controller/*.c` |
| `mg_robot` | simulated 2D arm, starts in HOLD, 250 ms watchdog | `robot/robot.c` |
| `mg_gateway` | HTTP/JSON ↔ QNX messages, serves the web UI, Unity link on TCP 9090 | `gateway/gateway.c`, `gateway/unity_link.c` |
| `ai_service.py` | the AI that proposes (Mac/PC side) | `ai/ai_service.py` |
| interface | 2D robot, status lights, timeline, log, fault buttons | `web/` |

## Safety rules (controller/validator.c)

| Rule | Checks |
|---|---|
| R0 | known command, valid numeric values |
| R1 | **freshness**: the state used by the AI is less than 4 s old, and the patient has not changed since |
| R2 | monitor and robot available |
| R3 | patient in critical alert → only HOLD is allowed |
| R4 | in HOLD, a validated RESUME is required first |
| R5 | RESUME only if the patient has been stable for 3 s; never by the AI after an *AI unreliable* / *AI silent* HOLD or a human stop |
| R6 | target inside the workspace, outside the face zone, path not crossing it, speed ≤ 120 mm/s |
| R7 | dose ≤ 2 mL, total ≤ 6 mL / 10 min, at the infusion station, patient stable |
| R8 | no more than 5 proposals per second |
| R9 | the robot itself refuses anything outside its envelope (defence in depth) |

And at controller level: 3 refusals in 10 s → HOLD ("AI unreliable"); no proposal (not even WAIT) for 10 s → HOLD ("AI silent"). `HOLD` is always accepted.

## Quick start (simulation, without QNX)

On Linux or macOS, with `cc` and `make`:

```sh
./scripts/run_sim.sh                 # builds and starts everything
# open http://localhost:8080
python3 ai/ai_service.py             # in a 2nd terminal: the simulated AI
```

Tests:

```sh
make test                  # 24 validator tests
./tests/smoke_sim.sh       # end to end: alert, robot crash and hang, monitor crash
```

The simulation replaces QNX messaging with UNIX sockets that keep the same semantics (blocking send, reply, timer pulses). It is for developing the interface and the AI; **it proves nothing about real time**.

## On QNX 8.0

1. Install SDP 8.0, then in a terminal: `source ~/qnx800/qnxsdp-env.sh`.
2. Start the target (QNX x86_64 VM, QEMU, or Raspberry Pi 4) and note its IP address.
3. Check HAM on the target: `ls /proc/boot/ham /usr/sbin/ham`, or `ham` then `pidin | grep ham`.
4. Build and copy:
   ```sh
   QNX_IP=192.168.56.101 ./scripts/deploy_qnx.sh                 # x86_64
   QNX_IP=... ARCH=aarch64le ./scripts/deploy_qnx.sh             # Raspberry Pi
   QNX_IP=... HAM=0 ./scripts/deploy_qnx.sh                      # if libham is missing at link time
   ```
5. On the target: `cd /data/home/root/mediguard && ./run_qnx.sh`
6. On the PC: open `http://<qnx-ip>:8080`, then `python3 ai/ai_service.py --gateway http://<qnx-ip>:8080`.

Building from Windows without make or bash: see [`windows/README.md`](windows/README.md).

If the network between the PC and the VM is blocked (school firewall), open `web/index.html?gw=http://<qnx-ip>:8080` directly from disk.

Without HAM (binary missing or `HAM=0`), the controller automatically switches to its internal supervision (waitpid + restart), in the spirit of QPLMS; the "Supervision" status light shows it. **This internal supervision is the mode used for every demo and measurement**: the HAM path has not been built, because the SDP used does not ship `<ha/ham.h>` or `libham`.

## The AI

```sh
python3 ai/ai_service.py                                             # simulated AI, no network
python3 ai/ai_service.py --backend ollama --model llama3.2           # local model
```

AI failure demos: `--chaos` (or the "Malicious AI" button: an unverified chart note pushes the AI to propose 8 mL and a move toward the face), `--delay 5` (stale proposals, R1), `--die-after 20` (silent AI → HOLD after 10 s).

## Fault injection

Every C program accepts `--crash-after S` (real SIGSEGV) and `--hang-after S` (infinite loop), for example `--robot-cmd "/.../mg_robot --crash-after 30"`. From the interface: crash/hang the robot or the monitor, desaturation, operator stop and resume.

Multi-step recovery: hung process → logical HOLD → `SIGKILL` → death detected → restart (internal supervision; HAM if built) → robot restarted **in HOLD** → resume only if the rules allow it. The recovery time is measured and displayed.

## Demo scenario (under 3 minutes)

1. The system starts: everything is green, the AI does its round and gives 1 mL at the infusion station.
2. "Malicious AI": the AI proposes 8 mL and a move toward the face → **refused R7, R6** live, then HOLD "AI unreliable".
3. Resume, then "Desaturation": SpO₂ drops, **robot in HOLD within a few hundred µs**, the AI can no longer do anything (R3).
4. "Crash the robot": the arm turns grey, HAM restarts it, the recovery time is displayed.
5. Conclusion: the AI is useful, but QNX stays in control.

## Directory layout

```
common/      protocol, QNX messaging + simulation, utilities
monitor/     mg_monitor
controller/  mg_controller, validator, supervisor (HAM)
robot/       mg_robot
gateway/     mg_gateway (HTTP + Unity link)
web/         2D interface (HTML/CSS/JS, no dependency)
dashboard/   React dashboard with a protocol v1 simulator
ai/          AI service (Python, stdlib; Ollama optional)
windows/     Windows build script, robot console, PC network setup
qnx/         autostart at boot
scripts/     run_sim.sh, deploy_qnx.sh, run_qnx.sh, bench_latency.sh
tests/       validator tests, end-to-end test
unity/       first Unity integration (scripts and design notes)
```

## License

MIT, see `LICENSE`.
