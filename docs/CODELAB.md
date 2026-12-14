# Codelab — Build a real-time safety supervisor on QNX 8.0 with native message passing

**Duration:** about 45 minutes · **Level:** intermediate C · **Target:** QNX 8.0 (x86_64 VM or QEMU, or Raspberry Pi 4)

A robot that brings medication to a patient's bed must stop **within a bounded time** when the
patient's condition degrades, whatever else is going on: a slow user interface, a busy network,
a crashed process. In this codelab you will build and explore that path on QNX 8.0, using the
real code of [MediGuard](../README.md).

## What you will learn

| # | QNX technique | Why it matters for safety |
|---|---------------|---------------------------|
| 1 | Named servers with `name_attach` / `MsgReceive` / `MsgReply` | processes talk through the micro-kernel, no shared memory to corrupt |
| 2 | Periodic **pulses** from a POSIX timer on `CLOCK_MONOTONIC` | a 50 Hz loop that does not drift and that shares one blocking point with messages |
| 3 | Bounded sends with `TimerTimeout` | a frozen server can never block the safety controller |
| 4 | `SCHED_RR` priorities and **priority inheritance** | a patient alert crosses three processes at the alert's priority |
| 5 | Process supervision with `posix_spawn` / `waitpid` (and HAM) | a crashed or hung process is restarted, and the robot comes back **in HOLD** |

## What you will build

```
 mg_monitor  (prio 30)  ── vitals, 20 Hz ──▶  mg_controller (prio 29)  ── commands, 50 Hz ──▶  mg_robot (prio 29)
 patient monitor           MsgSend              safety rules + supervisor    MsgSend, 30 ms max      arm, own watchdog
                                                        ▲
 mg_gateway  (prio 10)  ── MsgSend ────────────────────┘   web UI :8080 — the only process exposed to the network
```

Four processes, three named QNX servers (`mediguard_ctrl`, `mediguard_robot`, one per monitor),
and one rule: **the network-facing gateway runs at the lowest priority and can never delay the
alert path.**

## Before you start

* QNX SDP 8.0 installed on your development machine (`qcc` available), and a QNX 8.0 target
  you can reach over SSH: a VirtualBox/VMware VM, QEMU, or a Raspberry Pi 4.
* `git`, `make`, `curl`, `python3` on your development machine.
* No QNX at hand yet? Every step also runs in **simulation** on Linux/macOS (the same C code
  over UNIX sockets). It is good for learning the code, but it gives **no real-time guarantee**.

---

## Step 1 — Get the code and run it once in simulation (5 min)

```sh
git clone https://github.com/ericabarreto11pe-gif/mediguard.git
cd mediguard/qnx
./scripts/run_sim.sh            # builds build/sim/ and starts everything
```

Open http://localhost:8080. In the terminal you should see each process take its priority and
its periodic timer:

```
controller real-time priority SCHED_RR 29
controller periodic timer 20 ms -> pulse 1 (simulated)
robot      real-time priority SCHED_RR 29
robot      periodic timer 10 ms -> pulse 1 (simulated)
monitor    real-time priority SCHED_RR 30
monitor    periodic timer 50 ms -> pulse 1 (simulated)
gateway    real-time priority SCHED_RR 10
```

Stop it with `Ctrl+C`. All the QNX-specific code is in one file,
[`qnx/common/mg_ipc_qnx.c`](../qnx/common/mg_ipc_qnx.c) (150 lines), behind a small interface,
[`qnx/common/mg_ipc.h`](../qnx/common/mg_ipc.h). The simulation twin is `mg_ipc_posix.c`.

## Step 2 — Build for QNX 8.0 and deploy (5 min)

```sh
source ~/qnx800/qnxsdp-env.sh   # QNX SDP environment (adapt the path)
make qnx                        # x86_64 target   -> build/qnx-x86_64/
make qnx ARCH=aarch64le         # Raspberry Pi 4  -> build/qnx-aarch64le/
make qnx HAM=0                  # if your SDP has no HAM headers (ha/ham.h)
```

On Windows, `powershell -ExecutionPolicy Bypass -File windows\build_qnx.ps1` does the same.

Copy the binaries and start them **on the target**, as root:

```sh
TARGET=root@192.168.56.101      # your target's IP
ssh $TARGET "mkdir -p /data/home/root/mediguard/web"
scp build/qnx-x86_64/mg_* scripts/run_qnx.sh $TARGET:/data/home/root/mediguard/
scp web/* $TARGET:/data/home/root/mediguard/web/
ssh $TARGET "cd /data/home/root/mediguard && ./run_qnx.sh --no-ham"
```

`run_qnx.sh` lists what you just created. Note the `prio` column and the published names:

```
pidin -f anp | grep mg_          # mg_monitor 30, mg_controller 29, mg_robot 29, mg_gateway 10
ls /dev/name/local/ | grep mediguard
```

✅ **Checkpoint:** http://&lt;target-ip&gt;:8080 shows the controller `ACTIVE`.

## Step 3 — A named server: `name_attach` and `MsgReceive` (5 min)

On QNX, a server is a **channel** that clients find **by name**. `name_attach` creates the channel
and publishes the name under `/dev/name/local/`:

```c
/* qnx/common/mg_ipc_qnx.c — mg_server_create() */
s->att = name_attach(NULL, name, 0);       /* creates the channel + /dev/name/local/<name> */
```

The server then blocks in **one** place, `MsgReceive`, and gets either a message (`rcvid > 0`,
which it must answer with `MsgReply`) or a pulse (`rcvid == 0`, a small non-blocking
notification):

```c
/* qnx/common/mg_ipc_qnx.c — mg_receive(), simplified */
int rcvid = MsgReceive(s->att->chid, buf, len, NULL);
if (rcvid == 0) {                              /* pulse */
    struct _pulse *p = buf;
    if (p->code == _PULSE_CODE_DISCONNECT) { ConnectDetach(p->scoid); continue; }  /* a client left */
    *pulse_code = p->code;                     /* our own pulse, e.g. the timer tick */
    return 0;
}
if (h->type == _IO_CONNECT) { MsgReply(rcvid, EOK, NULL, 0); continue; }        /* name_open() */
return rcvid;                                  /* an application message: caller will MsgReply */
```

Two details worth copying in your own servers:

* `name_open()` from a client sends an `_IO_CONNECT` message: the server must answer it.
* Application message types start at `0x1000` (`MG_MSG_BASE`), above the `_IO_*` range, so they
  never collide with system messages.

The controller's main loop ([`controller.c`](../qnx/controller/controller.c)) is then a plain
`switch` on the message type: `MG_MSG_VITALS`, `MG_MSG_PROPOSAL`, `MG_MSG_INJECT`, `MG_MSG_GET_STATE`.

## Step 4 — Periodic pulses: a loop that does not drift (5 min)

Instead of `sleep()` in a separate thread, MediGuard asks the kernel to deliver a **pulse** to its
own channel at a fixed period. The tick and the messages arrive at the same `MsgReceive`: no
locks, no extra thread.

```c
/* qnx/common/mg_ipc_qnx.c — mg_server_add_timer(), simplified */
s->self_coid = ConnectAttach(0, 0, s->att->chid, _NTO_SIDE_CHANNEL, 0);   /* connection to ourselves */

struct sigevent ev;
SIGEV_PULSE_INIT(&ev, s->self_coid, sp.sched_priority, code, 0);           /* pulse at OUR priority */

timer_t tid;
timer_create(CLOCK_MONOTONIC, &ev, &tid);                                  /* immune to clock changes */
its.it_value.tv_nsec = period_ms * 1000000L;  its.it_interval = its.it_value;
timer_settime(tid, 0, &its, NULL);
```

* `CLOCK_MONOTONIC`: a wall-clock change (NTP, user) cannot stretch or skip a safety period.
* The pulse carries the **server's priority**, so a safety deadline is not delayed by less urgent work.
* Periods used: monitor 50 ms (20 Hz), controller 20 ms (50 Hz), robot 10 ms (100 Hz).

The robot uses its tick for its **own watchdog**: no command from the controller for 250 ms, and it
puts itself in HOLD (`robot/robot.c`, `MG_ROBOT_WATCHDOG_MS`).

## Step 5 — Never block forever: `TimerTimeout` (5 min)

`MsgSend` is synchronous: the client waits until the server replies. If the server is frozen, the
client would wait forever — unacceptable for a safety controller. QNX lets you arm a kernel timeout
**for the next blocking call only**:

```c
/* qnx/common/mg_ipc_qnx.c — mg_send() */
uint64_t ns = (uint64_t)timeout_ms * 1000000ULL;
TimerTimeout(CLOCK_MONOTONIC, _NTO_TIMEOUT_SEND | _NTO_TIMEOUT_REPLY, NULL, &ns, NULL);
return MsgSend(coid, sbuf, slen, rbuf, rlen) == -1 ? -1 : 0;     /* errno == ETIMEDOUT on expiry */
```

The controller talks to the robot with a **30 ms** budget, and escalates
([`controller.c`](../qnx/controller/controller.c), `robot_cmd()`):

1. first timeout → logical HOLD (the robot is considered unavailable);
2. third timeout in a row → the robot process is killed and restarted (step 7).

**Try it.** Freeze the robot (it stops answering messages but stays alive):

```sh
GW=http://<target-ip>:8080
curl -s -XPOST $GW/api/inject -d '{"op":"HANG_ROBOT"}'
```

Expected log (measured in simulation):

```
controller [CRIT] ctrl: HOLD: robot unavailable
controller [CRIT] superv: robot hung (response timeout): SIGKILL pid 74244
controller [WARN] superv: robot restarted by internal supervision (pid 74279)
controller [ok] robot: robot back (pid 74279): recovered in 190 ms, starting in HOLD
```

The controller itself never stopped running: its loop kept ticking at 50 Hz during the whole incident.

## Step 6 — Priorities and priority inheritance (10 min)

Every process sets a **fixed real-time priority** at start-up and locks its memory, so that an
alert never waits for a page fault:

```c
/* qnx/common/mg_common.c */
sp.sched_priority = prio;
pthread_setschedparam(pthread_self(), SCHED_RR, &sp);    /* monitor 30, controller 29, robot 29, gateway 10 */
mlockall(MCL_CURRENT | MCL_FUTURE);                      /* mg_lock_memory() */
```

Now follow a patient alert:

1. `mg_monitor` (prio **30**) samples the vitals, stamps them with `CLOCK_MONOTONIC`, and
   `MsgSend`s them to the controller.
2. The controller's thread **inherits priority 30** while it handles that message — this is QNX
   message-passing priority inheritance, no extra code needed. It detects the alert and, **before
   replying**, sends `HOLD` to the robot.
3. The robot thread inherits the priority in turn and stops the arm.
4. The controller measures the time from the sample to the robot's reply and logs it.

**Try it.** Trigger a simulated desaturation:

```sh
curl -s -XPOST $GW/api/inject -d '{"op":"DESAT"}'
```

```
controller [CRIT] patient: patient CRITICAL ALERT (HR 91, SpO2 90%, BP 113/78)
controller [CRIT] ctrl: HOLD: patient alert (SpO2 90%, HR 91)
robot      HOLD: controller order (position 60,60)
controller [ok] ctrl: robot in HOLD 204 us after the measurement
```

(204 µs was measured in simulation on a laptop; your QNX target gives its own figure.)

**Experiment — does load slow down the alert?** Run the benchmark three times, changing one thing
each time, and write down min / avg / max:

```sh
GW=http://<target-ip>:8080 N=10 ./scripts/bench_latency.sh      # each run takes N × 16 s
```

`run_qnx.sh` uses fixed options, so for runs B and C start the processes by hand on the target
(stop the previous run first with `slay mg_controller mg_gateway`):

```sh
cd /data/home/root/mediguard
# Run A — default priorities
./run_qnx.sh --no-ham
# Run B — 4 CPU-load threads inside the gateway, at its priority 10
./mg_controller --no-ham --robot-cmd "$PWD/mg_robot" --monitor-cmd "$PWD/mg_monitor" &
./mg_gateway --port 8080 --www "$PWD/web" --cpu-load 4 &
slay mg_controller mg_gateway
# Run C — same load, but the monitor (the alert source) demoted to priority 5
./mg_controller --no-ham --robot-cmd "$PWD/mg_robot" --monitor-cmd "$PWD/mg_monitor --prio 5" &
./mg_gateway --port 8080 --www "$PWD/web" --cpu-load 4 &
```

| Run | What QNX should show |
|-----|----------------------|
| A | baseline |
| B | **about the same as A**: the priority-10 load cannot delay the priority 29–30 alert path |
| C | **worse**: the alert now starts below the load and waits behind it |

Run C shows why the priorities are not decoration: put the safety path below the noise and it
waits behind it. Run B shows the QNX guarantee you want for the real system.

## Step 7 — Supervise processes, restart them in a safe state (5 min)

The controller starts the robot and the monitor itself, and watches them
([`controller/supervisor.c`](../qnx/controller/supervisor.c)):

```c
posix_spawn(&pid, argv[0], NULL, NULL, argv, environ);          /* mg_sup_spawn() */
...
while ((pid = waitpid(-1, &status, WNOHANG)) > 0)               /* mg_sup_poll(), every tick */
    on_death(child, status, now);                               /* schedule a restart in 150 ms */
```

With the **High Availability Manager** (HAM) available, the same supervisor instead declares each
child as a HAM entity: on `CONDDEATH`, HAM restarts it and sends a pulse to the controller
(simplified excerpt of `ham_attach_child()`):

```c
ham_entity_t    *e  = ham_attach("mediguard_robot", 0, pid, cmdline, 0);
ham_condition_t *cd = ham_condition(e, CONDDEATH, "death", HREARMAFTERRESTART);
ham_action_restart(cd, "restart", cmdline, HREARMAFTERRESTART);
ham_action_notify_pulse(cd, "notify", ND_LOCAL_NODE, getpid(), chid, MG_PULSE_HAM_DEATH, index, HREARMAFTERRESTART);
```

The important safety rule is not the restart itself: a restarted robot **always starts in HOLD**,
and only a validated resume moves it again.

**Try it.** Crash the robot with a real `SIGSEGV`:

```sh
curl -s -XPOST $GW/api/inject -d '{"op":"CRASH_ROBOT"}'
```

```
controller [CRIT] superv: robot (pid 74146) died: signal 11
controller [WARN] superv: robot restarted by internal supervision (pid 74244)
robot      HOLD: startup (position 60,60)
controller [ok] robot: robot back (pid 74244): recovered in 181 ms, starting in HOLD
```

Because each process has its own address space on the micro-kernel, the crash stays inside
`mg_robot`: the controller, the monitor and the gateway keep running.

## Step 8 — Recap and next steps

You have seen, in a working system, how QNX 8.0 lets you build a safety path that is **bounded**
and **isolated**:

* `name_attach` / `MsgSend` / `MsgReceive` / `MsgReply` — simple, synchronous IPC through the kernel;
* pulses from a `CLOCK_MONOTONIC` timer — one blocking point for ticks and messages;
* `TimerTimeout` — no caller is ever blocked by a frozen server;
* `SCHED_RR` + priority inheritance — an alert keeps its priority across processes;
* `posix_spawn` / `waitpid` or HAM — crash or hang, the robot comes back in HOLD.

To go further:

* Fill in the comparison table of [`qnx/QNX_EVIDENCE.md`](../qnx/QNX_EVIDENCE.md) §6 with your own runs.
* Connect the Unity digital twin and an AI assistant whose proposals QNX validates:
  see the main [README](../README.md), sections 5 and 6.
* Read every QNX call used, with its location: [`qnx/QNX_EVIDENCE.md`](../qnx/QNX_EVIDENCE.md).

---

*Logs above were captured in simulation (Linux/macOS, UNIX sockets) and are given as examples of
what to look for; timings on your QNX target will differ.*
