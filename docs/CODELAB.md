# Codelab — Build a real-time safety supervisor on QNX 8.0

> **Build it, break it, watch QNX keep it safe.**
> You will write a small QNX server and client, then watch the same techniques protect a
> medication-delivery robot in [MediGuard](../README.md): a patient alert stops the arm in
> microseconds, a frozen process is detected in about 100 ms, a crashed one comes back in a safe state.

| | |
|---|---|
| ⏱ **Time** | about 45 minutes (8 steps) |
| 🎯 **Level** | you know C; no QNX experience needed |
| 🖥 **Target** | QNX 8.0: VM (VirtualBox/VMware), QEMU, or Raspberry Pi 4 — or **simulation** on Linux/macOS to start |
| 📦 **You get** | a working named server, a timeout-safe client, and a measured safety chain |
| 🧰 **Tools** | macOS: `xcode-select --install` · Linux: `gcc`, `make` · QNX target: QNX SDP 8.0 (`qcc`), `ssh`/`scp` · all: `git`, `curl` |

## Contents

0. [The idea in 2 minutes](#step-0--the-idea-in-2-minutes)
1. [Set up](#step-1--set-up-5-min)
2. [Your first QNX server](#step-2--your-first-qnx-server-8-min)
3. [A client that can never be blocked](#step-3--a-client-that-can-never-be-blocked-5-min)
4. [Watch it from the QNX shell](#step-4--watch-it-from-the-qnx-shell-3-min)
5. [Scale up: the MediGuard safety chain](#step-5--scale-up-the-mediguard-safety-chain-5-min)
6. [Priorities and priority inheritance](#step-6--priorities-and-priority-inheritance-10-min)
7. [Supervision: crash it, hang it](#step-7--supervision-crash-it-hang-it-5-min)
8. [Recap, cheat sheet, troubleshooting](#step-8--recap-cheat-sheet-troubleshooting)

---

## Step 0 — The idea in 2 minutes

QNX is a **micro-kernel**: drivers, services and applications are ordinary processes, each in its
own memory space. They talk with **messages that go through the kernel**. Three ideas are enough
for this codelab.

**1. A message is a phone call, not a letter.** The client calls (`MsgSend`) and *waits on the
line* until the server answers (`MsgReply`). No queue fills up, no answer gets lost.

```
 client                      kernel                       server
   │  MsgSend(PING) ─────────▶  copies the message  ─────────▶ │ MsgReceive() returns
   │  (blocked: REPLY)                                         │ ... works ...
   │ ◀──────────────────────── copies the answer ◀──────────── │ MsgReply(PONG)
   ▼  continues                                                ▼ back to MsgReceive()
```

**2. A pulse is a pager.** A tiny one-way notification (a code and a value) that never blocks the
sender. Timers can send pulses: that is how a server gets its periodic "tick".

**3. The urgency travels with the call.** When a priority-30 thread calls a priority-29 server,
the server works on that call **at priority 30** (priority inheritance). An urgent caller is
never stuck behind the server's own, less urgent work.

> 💡 **Why this matters for a robot at a bedside:** the safety path (patient alert → stop the
> arm) is a chain of calls between processes. With QNX, each call is **bounded in time**, keeps
> its **priority** end to end, and a **crashed process cannot take the others down**.

---

## Step 1 — Set up (5 min)

```sh
git clone https://github.com/ericabarreto11pe-gif/mediguard.git
cd mediguard/qnx
```

Pick one option. You can start with A and move to B later: the code is the same.

<table>
<tr><th>Option A — Simulation (Linux/macOS)</th><th>Option B — Real QNX 8.0 target</th></tr>
<tr><td valign="top">

```sh
make codelab
# -> build/sim/hello_server
#    build/sim/hello_client
```

The QNX calls are emulated with UNIX
sockets (`common/mg_ipc_posix.c`).
Great to learn the code, but it gives
**no real-time guarantee**.

</td><td valign="top">

```sh
source ~/qnx800/qnxsdp-env.sh   # your SDP path
make codelab-qnx                # x86_64
make codelab-qnx ARCH=aarch64le # Raspberry Pi 4

T=root@192.168.56.101           # your target
scp build/qnx-x86_64/hello_* $T:/tmp/
```

**On Windows** (no `make`): one script
builds MediGuard *and* these examples:

```powershell
powershell -ExecutionPolicy Bypass `
  -File windows\build_qnx.ps1
```

Then open **two SSH sessions** on the target
and run the programs from `/tmp`, **as root**
(real-time priorities need it).

</td></tr>
</table>

> ℹ️ **Linux, not root?** You will see `simulation: real-time priority 29 ignored` instead of
> `real-time priority SCHED_RR 29`. That is fine for steps 2–3: the simulation has no real-time
> value anyway. **Windows `ssh`/`scp` to a QNX VM** may need `-c aes128-ctr -o MACs=hmac-sha2-256`.

Where is the QNX code? All of it is in **one 150-line file**,
[`qnx/common/mg_ipc_qnx.c`](../qnx/common/mg_ipc_qnx.c), behind a small interface,
[`qnx/common/mg_ipc.h`](../qnx/common/mg_ipc.h). Each `mg_*` helper is a thin wrapper:

| Helper you call | QNX calls inside |
|---|---|
| `mg_server_create(name)` | `name_attach` |
| `mg_server_add_timer(s, ms, code)` | `ConnectAttach` + `timer_create(CLOCK_MONOTONIC, SIGEV_PULSE)` + `timer_settime` |
| `mg_receive(s, buf, len, &code, &value)` | `MsgReceive` (+ handling of system pulses and `_IO_CONNECT`) |
| `mg_reply(s, rcvid, buf, len)` | `MsgReply` |
| `mg_connect(name)` | `name_open` |
| `mg_send(coid, ..., timeout_ms)` | `TimerTimeout` + `MsgSend` |

---

## Step 2 — Your first QNX server (8 min)

Open [`qnx/codelab/hello_server.c`](../qnx/codelab/hello_server.c) (60 lines). It plays a tiny
"robot": it publishes a name, ticks every 100 ms, and answers `PING` with how many ticks it has seen.

**① Define the messages** — [`hello_proto.h`](../qnx/codelab/hello_proto.h)

```c
#define HELLO_NAME     "codelab_robot"   /* published as /dev/name/local/codelab_robot */
#define HELLO_MSG_PING 0x2001            /* above the _IO_* range used by the system */

typedef struct { mg_hdr_t hdr; int32_t seq; } hello_ping_t;            /* request */
typedef struct { int32_t seq; int32_t ticks; } hello_pong_t;           /* reply   */
```

> ⚠️ Keep your message types **above `_IO_MAX`** (MediGuard starts at `0x1000`): the low values
> belong to system messages such as `_IO_CONNECT`, which `name_open()` sends.

**② Publish a name and start a timer**

```c
mg_set_priority(29);                              /* SCHED_RR priority 29 */
mg_server_t *srv = mg_server_create(HELLO_NAME);  /* name_attach: clients find us by name */
mg_server_add_timer(srv, 100, PULSE_TICK);        /* a pulse every 100 ms, on CLOCK_MONOTONIC */
```

Inside `mg_server_add_timer`, the timer is told to deliver a **pulse at the server's own
priority** to the server's own channel:

```c
SIGEV_PULSE_INIT(&ev, s->self_coid, sp.sched_priority, code, 0);
timer_create(CLOCK_MONOTONIC, &ev, &tid);   /* a wall-clock change cannot stretch a period */
```

**③ One loop, one blocking point** (simplified)

```c
for (;;) {
    int rcvid = mg_receive(srv, &msg, sizeof msg, &code, &value);   /* MsgReceive */
    if (rcvid == 0) { ticks++; continue; }                          /* a pulse: the timer ticked */
    hello_pong_t pong = { msg.ping.seq, ticks };
    mg_reply(srv, rcvid, &pong, sizeof pong);                       /* MsgReply unblocks the client */
}
```

Ticks and requests arrive at the **same** `MsgReceive`: no extra thread, no lock, no race.

▶️ **Run it**

```sh
./build/sim/hello_server        # Option B: /tmp/hello_server
```

```
server     real-time priority SCHED_RR 29
server     periodic timer 100 ms -> pulse 1 (simulated)
server     tick 10 (1 s)
server     tick 20 (2 s)
```

On the QNX target, the second line reads `QNX server published: /dev/name/local/codelab_robot (chid 1)`
and the timer line ends with `(prio 29)` instead of `(simulated)`.

✅ **Checkpoint:** one `tick` line per second. Leave it running.

---

## Step 3 — A client that can never be blocked (5 min)

Open [`qnx/codelab/hello_client.c`](../qnx/codelab/hello_client.c). Remember the phone call: if
the server never answers, a plain `MsgSend` waits **forever**. For a safety controller that is
not acceptable, so every call gets a budget — **30 ms** here, as in MediGuard:

```c
int coid = mg_connect(HELLO_NAME);                                   /* name_open */
int rc = mg_send(coid, &ping, sizeof ping, &pong, sizeof pong, 30);  /* 30 ms max */
if (rc != 0 && errno == ETIMEDOUT) { /* robot would go to HOLD */ }
```

Inside `mg_send`, one kernel call arms a timeout **for the next blocking call only**:

```c
TimerTimeout(CLOCK_MONOTONIC, _NTO_TIMEOUT_SEND | _NTO_TIMEOUT_REPLY, NULL, &ns, NULL);
MsgSend(coid, sbuf, slen, rbuf, rlen);     /* returns -1, errno = ETIMEDOUT, after 30 ms at most */
```

▶️ **Run it** in a second terminal:

```sh
./build/sim/hello_client        # Option B: /tmp/hello_client
```

```
client     PING 1 -> PONG (server ticks 1) in 65 us
client     PING 2 -> PONG (server ticks 3) in 129 us
client     PING 3 -> PONG (server ticks 5) in 132 us
```

💥 **Now break it.** Stop both programs (`Ctrl+C`), then start a server that freezes after 2 s,
and the client again:

```sh
./build/sim/hello_server --freeze-after 2      # terminal 1
./build/sim/hello_client                       # terminal 2
```

```
client     PING 8 -> PONG (server ticks 18) in 124 us
client     PING 9 -> TIMEOUT after 31039 us: robot would go to HOLD
client     PING 10 -> TIMEOUT after 31046 us: robot would go to HOLD
client     PING 11 -> TIMEOUT after 31049 us: robot would go to HOLD
client     3 timeouts in a row: the server is hung -> kill and restart it
```

✅ **Checkpoint:** each timeout costs ~30 ms, never more, and after 3 the client takes a decision.
That is exactly the escalation the MediGuard controller applies to its robot (step 7).

---

## Step 4 — Watch it from the QNX shell (3 min)

*Option B only.* With the server and a client running, open a third SSH session:

```sh
ls /dev/name/local/                  # codelab_robot is there: that is name_attach
pidin -f anp | grep hello            # the prio column: 29 for the server, 30 for the client
pidin | grep hello                   # STATE column of each thread
```

| You see | Meaning |
|---|---|
| server `RECEIVE` | waiting in `MsgReceive` for a message or a pulse — it costs no CPU |
| client `NANOSLEEP` | between two pings (`usleep(200 ms)`) |
| client `REPLY` | waiting for the server's answer: catch it with `--freeze-after` |

Run it a few times: the server is almost always in `RECEIVE`. Then restart the server with
`--freeze-after 5`: once frozen, the server never reaches `RECEIVE` again, and the client spends
up to 30 ms in `REPLY` or `SEND` before each timeout.

---

## Step 5 — Scale up: the MediGuard safety chain (5 min)

The same pattern, four times, gives MediGuard's safety controller:

```
 mg_monitor (prio 30) ── vitals 20 Hz ──▶ mg_controller (prio 29) ── commands 50 Hz, 30 ms max ──▶ mg_robot (prio 29)
 patient monitor          MsgSend          rules + supervisor            MsgSend + TimerTimeout          arm + own watchdog
                                                    ▲
 mg_gateway (prio 10) ── MsgSend ──────────────────┘   web UI :8080, the ONLY process exposed to the network
```

| Process | Server name | Timer | Priority | Role |
|---|---|---|---|---|
| `mg_monitor` | one per monitor | 50 ms | **30** | samples the patient's vitals, sends them |
| `mg_controller` | `mediguard_ctrl` | 20 ms | 29 | safety rules, supervisor, single authority |
| `mg_robot` | `mediguard_robot` | 10 ms | 29 | the arm; HOLDs itself after 250 ms without orders |
| `mg_gateway` | — | — | **10** | web UI and Unity link: cannot delay anything above |

▶️ **Start it**

```sh
./scripts/run_sim.sh                     # Option A, then open http://localhost:8080
```

Option B (on Windows, `windows\build_qnx.ps1` builds the same binaries):

```sh
make qnx                                 # add HAM=0 if your SDP has no ha/ham.h
ssh $T "mkdir -p /data/home/root/mediguard/web"
scp build/qnx-x86_64/mg_* scripts/run_qnx.sh $T:/data/home/root/mediguard/
scp web/* $T:/data/home/root/mediguard/web/
ssh $T "cd /data/home/root/mediguard && ./run_qnx.sh --no-ham"
```

📜 **Where are the logs?** In the terminal where you started `run_sim.sh` or `run_qnx.sh`: keep it
visible, and send the commands of the next steps from **another** terminal.

✅ **Checkpoint:** http://&lt;target-ip&gt;:8080 shows the controller `ACTIVE`, and `run_qnx.sh`
prints the priorities and the published names (`mediguard_ctrl`, `mediguard_robot`).

In the next steps, `GW` is the gateway address:

```sh
GW=http://localhost:8080          # Option A
GW=http://192.168.56.101:8080     # Option B (your target's IP)
```

> 🪟 In **Windows PowerShell**, type `curl.exe`, not `curl` (an alias of `Invoke-WebRequest`
> that does not understand `-XPOST`), and use `$GW="http://192.168.56.101:8080"`.

---

## Step 6 — Priorities and priority inheritance (10 min)

Every MediGuard process takes a **fixed real-time priority** and **locks its memory**, so that an
alert never waits for a page fault ([`mg_common.c`](../qnx/common/mg_common.c)):

```c
sp.sched_priority = prio;
pthread_setschedparam(pthread_self(), SCHED_RR, &sp);   /* monitor 30, controller 29, robot 29, gateway 10 */
mlockall(MCL_CURRENT | MCL_FUTURE);
```

**Follow one patient alert, hop by hop:**

| # | Who | Runs at | What happens |
|---|---|---|---|
| 1 | `mg_monitor` | 30 | samples SpO2 = 90 %, stamps it with `CLOCK_MONOTONIC`, `MsgSend` to the controller |
| 2 | `mg_controller` | **30** (inherited) | sees a critical alert and, **before even replying**, sends `HOLD` to the robot |
| 3 | `mg_robot` | **30** (inherited) | stops the arm, replies |
| 4 | `mg_controller` | 30 | measures *sample → robot stopped* and logs it |

▶️ **Trigger it**

```sh
curl -s -XPOST $GW/api/inject -d '{"op":"DESAT"}'
```

```
controller [CRIT] patient: patient CRITICAL ALERT (HR 91, SpO2 90%, BP 113/78)
controller [CRIT] ctrl: HOLD: patient alert (SpO2 90%, HR 91)
robot      HOLD: controller order (position 60,60)
controller [ok] ctrl: robot in HOLD 204 us after the measurement
```

🧪 **Experiment — does load slow down the alert?** Measure the same alert three times, changing
one thing each time. `bench_latency.sh` triggers N alerts (16 s each) and prints min / avg / max.
It needs `sh`, `curl` and `python3`: run it from macOS/Linux, or from WSL / Git Bash on Windows.
With `N=5`, each run takes about 1.5 minutes:

```sh
GW=$GW N=5 ./scripts/bench_latency.sh
```

On the target, stop the previous run with `slay mg_controller mg_gateway`, then start each run:

```sh
cd /data/home/root/mediguard
# Run A — default priorities
./run_qnx.sh --no-ham
# Run B — 4 busy CPU threads inside the gateway, at its priority 10
./mg_controller --no-ham --robot-cmd "$PWD/mg_robot" --monitor-cmd "$PWD/mg_monitor" &
./mg_gateway --port 8080 --www "$PWD/web" --cpu-load 4 &
# Run C — same load, but the alert source (monitor) demoted to priority 5
./mg_controller --no-ham --robot-cmd "$PWD/mg_robot" --monitor-cmd "$PWD/mg_monitor --prio 5" &
./mg_gateway --port 8080 --www "$PWD/web" --cpu-load 4 &
```

Write your numbers down:

| Run | Setup | Expected | min | avg | max |
|---|---|---|---|---|---|
| A | default priorities | baseline | | | |
| B | load at priority 10 | **≈ A**: the load sits below the alert path | | | |
| C | load at 10, monitor at 5 | **worse**: the alert now starts below the load | | | |

> 💡 Run B is the guarantee you want; run C shows that priorities are not decoration. Run these
> on the QNX target: in simulation the host OS decides, and the numbers mean nothing.

---

## Step 7 — Supervision: crash it, hang it (5 min)

The controller starts the robot and the monitor itself, and watches them
([`supervisor.c`](../qnx/controller/supervisor.c)):

```c
posix_spawn(&pid, argv[0], NULL, NULL, argv, environ);   /* start a child             */
waitpid(-1, &status, WNOHANG);                           /* every tick: who died?     */
kill(pid, SIGKILL);                                      /* a hung child is killed    */
```

With the **High Availability Manager** (HAM), each child is declared once and HAM restarts it,
then sends a pulse to the controller (simplified excerpt of `ham_attach_child()`):

```c
ham_entity_t    *e  = ham_attach("mediguard_robot", 0, pid, cmdline, 0);
ham_condition_t *cd = ham_condition(e, CONDDEATH, "death", HREARMAFTERRESTART);
ham_action_restart(cd, "restart", cmdline, HREARMAFTERRESTART);
ham_action_notify_pulse(cd, "notify", ND_LOCAL_NODE, getpid(), chid, MG_PULSE_HAM_DEATH, index, HREARMAFTERRESTART);
```

> 🔑 The key safety rule is not the restart: a restarted robot **always starts in HOLD**. Only a
> validated resume moves it again.

💥 **Crash the robot** (a real `SIGSEGV`):

```sh
curl -s -XPOST $GW/api/inject -d '{"op":"CRASH_ROBOT"}'
```

```
controller [CRIT] superv: robot (pid 74146) died: signal 11
controller [WARN] superv: robot restarted by internal supervision (pid 74244)
robot      HOLD: startup (position 60,60)
controller [ok] robot: robot back (pid 74244): recovered in 181 ms, starting in HOLD
```

💥 **Hang the robot** (alive, but no longer answers) — this is step 3 at full scale:

```sh
curl -s -XPOST $GW/api/inject -d '{"op":"RESUME"}'      # resume first
curl -s -XPOST $GW/api/inject -d '{"op":"HANG_ROBOT"}'
```

```
controller [CRIT] ctrl: HOLD: robot unavailable
controller [CRIT] superv: robot hung (response timeout): SIGKILL pid 74244
controller [WARN] superv: robot restarted by internal supervision (pid 74279)
controller [ok] robot: robot back (pid 74279): recovered in 190 ms, starting in HOLD
```

✅ **Checkpoint:** in both cases the controller kept running, the monitor and the gateway never
stopped (separate address spaces), and the robot came back **in HOLD**.

---

## Step 8 — Recap, cheat sheet, troubleshooting

### What you built and broke

| You did | QNX gave you |
|---|---|
| published a server by name | `name_attach` / `name_open` — no hard-coded addresses |
| ticked without a thread or a lock | timer **pulses** on `CLOCK_MONOTONIC`, same `MsgReceive` as messages |
| froze a server | `TimerTimeout` — the caller decides after 30 ms instead of waiting forever |
| sent an alert through 3 processes | `SCHED_RR` + **priority inheritance** — the alert keeps priority 30 end to end |
| crashed and hung a process | micro-kernel isolation + `posix_spawn` / `waitpid` (or HAM) — back in HOLD |

### Cheat sheet

| Call | Side | Use it to | In MediGuard |
|---|---|---|---|
| `name_attach(NULL, "name", 0)` | server | create a channel and publish a name | `mg_server_create` |
| `MsgReceive(chid, buf, len, NULL)` | server | wait for a message (`rcvid > 0`) or a pulse (`rcvid == 0`) | `mg_receive` |
| `MsgReply(rcvid, EOK, buf, len)` / `MsgError(rcvid, err)` | server | answer and unblock the client | `mg_reply`, `mg_reply_error` |
| `name_open("name", 0)` | client | connect by name | `mg_connect` |
| `TimerTimeout(..., _NTO_TIMEOUT_SEND \| _NTO_TIMEOUT_REPLY, ...)` | client | bound the next blocking call | `mg_send` |
| `MsgSend(coid, sbuf, slen, rbuf, rlen)` | client | call and wait for the answer | `mg_send` |
| `SIGEV_PULSE_INIT` + `timer_create(CLOCK_MONOTONIC, ...)` | server | periodic pulse | `mg_server_add_timer` |
| `pthread_setschedparam(..., SCHED_RR, ...)` | all | fixed real-time priority | `mg_set_priority` |
| `mlockall(MCL_CURRENT \| MCL_FUTURE)` | all | no page fault on the critical path | `mg_lock_memory` |
| `ham_attach` / `ham_condition` / `ham_action_restart` | supervisor | restart a dead process | `supervisor.c` |

### Troubleshooting

| Symptom | Fix |
|---|---|
| `qcc: command not found` | source the SDP environment first: `source ~/qnx800/qnxsdp-env.sh` |
| `ha/ham.h: No such file` | your SDP has no HAM headers: build with `HAM=0`, run with `--no-ham` |
| `priority 29 refused` | run on the target **as root** |
| client prints `server not found, retrying` | start the server first, on the **same** machine (`ls /dev/name/local/`) |
| `scp`/`ssh` from Windows fails with a cipher or MAC error | add `-c aes128-ctr -o MACs=hmac-sha2-256` (see [`qnx/windows/README.md`](../qnx/windows/README.md)) |
| `curl $GW/...` times out from another machine | the VM is host-only: run `curl` on the PC that hosts it, or forward port 8080 |
| PowerShell: `Invoke-WebRequest: A parameter cannot be found that matches parameter name 'XPOST'` | type `curl.exe` instead of `curl` |
| latency numbers jump around | you are in simulation, or the target is a VM on a busy host: compare runs, not absolute values |

### Check your understanding

<details><summary>1. Why does the server use pulses for its tick instead of a second thread with <code>sleep()</code>?</summary>

Pulses arrive at the same `MsgReceive` as requests: one thread, one blocking point, no lock and no
race between "tick" code and "request" code. And `CLOCK_MONOTONIC` timers do not drift like a
`sleep()` loop whose work time adds up.
</details>

<details><summary>2. The robot server is frozen. What prevents the controller from freezing too?</summary>

`TimerTimeout` armed before every `MsgSend`: after 30 ms the kernel unblocks the controller with
`ETIMEDOUT`. The controller puts the robot in HOLD, and after 3 timeouts kills and restarts it.
</details>

<details><summary>3. The gateway runs 4 busy threads. Why does the patient alert not slow down?</summary>

The busy threads run at priority 10; the alert path runs at 29–30, and through priority
inheritance the controller and the robot handle the alert at the monitor's priority 30. The
scheduler always runs the higher priority first.
</details>

<details><summary>4. Why does a restarted robot start in HOLD instead of resuming its last command?</summary>

After a crash nobody knows the real state of the arm. "Unknown" is treated as unsafe: only a
validated resume, after the safety checks, moves it again.
</details>

### Go further

* Fill in the comparison table of [`qnx/QNX_EVIDENCE.md`](../qnx/QNX_EVIDENCE.md) §6 with your step 6 runs.
* Connect the Unity digital twin and the AI assistant whose proposals QNX validates: main
  [README](../README.md), sections 5 and 6.
* Every QNX call used in MediGuard, with its location: [`qnx/QNX_EVIDENCE.md`](../qnx/QNX_EVIDENCE.md).

---

### Limits of this codelab

* The examples call thin `mg_*` helpers so that the same code also runs in simulation. The raw
  QNX calls are one click away: the table of step 1, and [`mg_ipc_qnx.c`](../qnx/common/mg_ipc_qnx.c).
* The simulation proves the logic, never the timing. Only step 6 on a QNX target says something
  about real time, and a VM shares its CPU with the host: compare runs, do not quote absolutes.
* HAM (step 7) needs an SDP that ships `ha/ham.h`; without it, the same supervisor uses its
  internal fallback, with the same behaviour.

---

*Logs in this codelab were captured in simulation (Linux/macOS, UNIX sockets) to show what to look
for; timings on your QNX target will differ.*
