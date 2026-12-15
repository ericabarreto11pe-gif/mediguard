/*
 * MediGuard - safety controller (mg_controller).
 *
 * Heart of the system: "the AI proposes, QNX decides".
 *   - receives the vital signs from the monitor (MsgReceive);
 *   - puts the robot in HOLD as soon as a critical alert arrives, and
 *     measures the latency from measurement to robot stopped;
 *   - validates every AI proposal (validator.c) before running it;
 *   - goes to HOLD on its own if the AI goes silent, if the monitor goes
 *     silent, if the robot stops answering, or if the AI keeps being refused;
 *   - supervises the robot and the monitor (HAM if present, else internal fallback).
 *
 * Single loop, driven by messages and by a 20 ms pulse timer.
 *
 * Options:
 *   --robot-cmd "CMD"     starts and supervises the robot
 *   --monitor-cmd "CMD"   starts and supervises the monitor
 *   --no-ham              forces the internal supervision
 *   --tick MS             timer period (default 20)
 *   --crash-after S / --hang-after S / --prio N (default 29)
 */
#include "mg_common.h"
#include "mg_ipc.h"
#include "mg_proto.h"
#include "supervisor.h"
#include "validator.h"

#include <errno.h>
#include <signal.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

/* ------------------------------------------------------------------ */
/* Global state                                                         */
/* ------------------------------------------------------------------ */
#define EV_RING 256
#define DOSE_RING 64
#define PROP_RING MG_STATE_PROPS

static mg_server_t *g_srv;
static volatile sig_atomic_t g_quit;
static int64_t g_start_ms;

static int  g_state = MG_CS_STARTING;
static char g_hold_reason[96] = "startup";
static int  g_hold_human;          /* 1: only a human can lift the HOLD */

/* patient */
static mg_vitals_msg_t g_vit;
static int64_t g_vit_ms;
static int     g_monitor_ok, g_monitor_killed;
static int     g_alert;
static int64_t g_alert_change_ms, g_stable_since_ms;
static int     g_mon_order;

/* robot */
static int g_robot_coid = -1;
static int g_robot_ok, g_robot_fail;
static int64_t g_robot_retry_ms, g_last_recovery_ms;
static mg_robot_status_t g_rs;

/* supervision */
static mg_child_t *g_kid_robot, *g_kid_monitor;

/* IA */
static int     g_ai_active, g_ai_chaos, g_ai_accepted, g_ai_rejected;
static int64_t g_ai_last_ms;
static int64_t g_reject_t[MG_REJECT_STREAK];
static int     g_reject_i;
static int64_t g_prop_t[16];
static int     g_prop_i;

/* latency */
static int32_t g_lat_n, g_lat_last, g_lat_min, g_lat_max;
static int64_t g_lat_sum;

/* journaux */
static mg_event_t   g_ev[EV_RING];
static uint32_t     g_ev_seq;
static mg_prop_log_t g_props[PROP_RING];
static int          g_nprops;
static struct { int64_t t; float ml; } g_dose[DOSE_RING];
static int g_dose_i;

/* ------------------------------------------------------------------ */
static void ev(int level, const char *src, const char *fmt, ...)
    __attribute__((format(printf, 3, 4)));

static void ev(int level, const char *src, const char *fmt, ...)
{
    mg_event_t *e = &g_ev[g_ev_seq % EV_RING];
    memset(e, 0, sizeof *e);
    e->seq = ++g_ev_seq;
    e->level = level;
    e->t_ms = mg_now_ms() - g_start_ms;
    snprintf(e->src, sizeof e->src, "%s", src);
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(e->msg, sizeof e->msg, fmt, ap);
    va_end(ap);
    static const char *lv[] = { "info", "WARN", "CRIT", "ok" };
    mg_log("[%s] %s: %s", lv[level & 3], src, e->msg);
}

/* adapter for the supervisor (same variadic signature) */
static void sup_ev(int level, const char *src, const char *fmt, ...)
{
    char buf[MG_EV_MSG_LEN];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof buf, fmt, ap);
    va_end(ap);
    ev(level, src, "%s", buf);
}

/* ------------------------------------------------------------------ */
/* Robot                                                                */
/* ------------------------------------------------------------------ */
static void set_hold(const char *reason)
{
    if (g_state != MG_CS_HOLD)
        ev(2, "ctrl", "HOLD: %s", reason);
    g_state = MG_CS_HOLD;
    snprintf(g_hold_reason, sizeof g_hold_reason, "%s", reason);
}

static void robot_lost(const char *why)
{
    if (g_robot_ok) ev(2, "robot", "%s", why);
    g_robot_ok = 0;
    mg_sup_mark_down(g_kid_robot, mg_now_ms());
    /* Still starting: the robot is simply not up yet. Stay in STARTING (the
     * robot is not commanded and starts in HOLD itself) instead of a HOLD
     * that would need a manual resume. */
    if (g_state == MG_CS_STARTING) return;
    set_hold("robot unavailable");
}

/* Sends a command to the robot. Returns the robot status (>= 0 ok),
 * or -100 if the robot cannot be reached. */
static int robot_cmd(int op, float x, float y, float speed, float dose)
{
    int64_t now = mg_now_ms();
    if (g_robot_coid < 0) {
        if (now < g_robot_retry_ms) return -100;
        g_robot_coid = mg_connect(MG_NAME_ROBOT);
        if (g_robot_coid < 0) {
            g_robot_retry_ms = now + 50;
            robot_lost("robot unreachable");
            return -100;
        }
    }
    mg_robot_cmd_t c;
    memset(&c, 0, sizeof c);
    c.hdr.type = MG_MSG_ROBOT_CMD;
    c.hdr.len = sizeof c;
    c.op = op; c.x = x; c.y = y; c.speed = speed; c.dose_ml = dose;

    mg_robot_status_t st;
    memset(&st, 0, sizeof st);
    if (mg_send(g_robot_coid, &c, sizeof c, &st, sizeof st, 30) != 0) {
        if (errno == ETIMEDOUT) {
            /* step 1: logical HOLD; step 2 (3 failures): process killed */
            if (++g_robot_fail == 3) {
                robot_lost("robot not responding (3 timeouts)");
                mg_sup_kill_hung(g_kid_robot, "response timeout");
                mg_disconnect(g_robot_coid);
                g_robot_coid = -1;
            }
        } else {
            robot_lost("connection to robot lost (process dead?)");
            mg_disconnect(g_robot_coid);
            g_robot_coid = -1;
            g_robot_retry_ms = now + 50;
        }
        return -100;
    }
    if (op == MG_ROP_CRASH) return 0;     /* the robot replies, then crashes */

    g_robot_fail = 0;
    g_rs = st;
    if (!g_robot_ok) {
        g_robot_ok = 1;
        int64_t rec = mg_sup_seen_alive(g_kid_robot, st.pid, now);
        if (rec >= 0) {
            g_last_recovery_ms = rec;
            ev(3, "robot", "robot back (pid %d): recovered in %lld ms, starting in HOLD",
               st.pid, (long long)rec);
        } else {
            ev(3, "robot", "robot connected (pid %d)", st.pid);
        }
    }
    return st.status;
}

static void enter_hold(const char *reason)
{
    set_hold(reason);
    robot_cmd(MG_ROP_HOLD, 0, 0, 0, 0);
}

/* HOLD that only a human can lift (operator stop, unreliable or silent AI). */
static void enter_hold_human(const char *reason)
{
    enter_hold(reason);
    g_hold_human = 1;
}

static void go_active(const char *who)
{
    if (robot_cmd(MG_ROP_RESUME, 0, 0, 0, 0) < 0) return;
    g_state = MG_CS_ACTIVE;
    g_hold_reason[0] = 0;
    g_hold_human = 0;
    ev(3, "ctrl", "ACTIVE (resumed by: %s)", who);
}

/* ------------------------------------------------------------------ */
/* Patient                                                              */
/* ------------------------------------------------------------------ */
static int classify(const mg_vitals_msg_t *v)
{
    if (v->spo2 < 90 || v->hr < 40 || v->hr > 140 || v->sys < 85) return 2;
    if (v->spo2 < 94 || v->hr < 50 || v->hr > 110 || v->sys < 95) return 1;
    return 0;
}

static void handle_vitals(int rcvid, const mg_vitals_msg_t *m)
{
    int64_t now = mg_now_ms();
    g_vit = *m;
    g_vit_ms = now;
    g_monitor_killed = 0;
    if (!g_monitor_ok) {
        g_monitor_ok = 1;
        int64_t rec = mg_sup_seen_alive(g_kid_monitor, m->pid, now);
        if (rec >= 0) ev(3, "monitor", "monitor back (pid %d): recovered in %lld ms",
                         m->pid, (long long)rec);
        else ev(3, "monitor", "monitor connected (pid %d)", m->pid);
    }

    int lvl = classify(m);
    int became_critical = (lvl == 2 && g_alert != 2);
    if (lvl != g_alert) {
        static const char *n[] = { "patient stable", "patient WARNING", "patient CRITICAL ALERT" };
        ev(lvl == 0 ? 3 : lvl, "patient", "%s (HR %.0f, SpO2 %.0f%%, BP %.0f/%.0f)",
           n[lvl], m->hr, m->spo2, m->sys, m->dia);
        g_alert = lvl;
        g_alert_change_ms = now;
    }
    if (lvl == 0) { if (!g_stable_since_ms) g_stable_since_ms = now; }
    else g_stable_since_ms = 0;

    /* Critical path: alert -> immediate HOLD, even before replying to the
     * monitor. The monitor's priority is inherited by the controller and
     * then by the robot for the whole exchange (QNX priority inheritance). */
    if (lvl == 2 && (g_state != MG_CS_HOLD || became_critical)) {
        char why[96];
        snprintf(why, sizeof why, "patient alert (SpO2 %.0f%%, HR %.0f)", m->spo2, m->hr);
        enter_hold(why);
        int32_t us = (int32_t)((mg_now_ns() - m->t_sample_ns) / 1000);
        g_lat_last = us;
        if (!g_lat_n || us < g_lat_min) g_lat_min = us;
        if (us > g_lat_max) g_lat_max = us;
        g_lat_sum += us;
        g_lat_n++;
        ev(3, "ctrl", "robot in HOLD %d us after the measurement", us);
    }

    mg_vitals_reply_t r = { 0, g_mon_order };
    g_mon_order = MG_MON_OK;
    mg_reply(g_srv, rcvid, &r, sizeof r);
}

/* ------------------------------------------------------------------ */
/* Propositions                                                         */
/* ------------------------------------------------------------------ */
static float dose_in_window(int64_t now)
{
    float s = 0;
    for (int i = 0; i < DOSE_RING; i++)
        if (g_dose[i].t && now - g_dose[i].t < MG_DOSE_WINDOW_MS) s += g_dose[i].ml;
    return s;
}

static int proposals_last_second(int64_t now)
{
    int n = 0;
    for (int i = 0; i < 16; i++)
        if (g_prop_t[i] && now - g_prop_t[i] < 1000) n++;
    return n;
}

static mg_verdict_t decide(mg_proposal_t *p)
{
    int64_t now = mg_now_ms();
    int is_ai = !strcmp(p->source, "ia");
    if (is_ai) {
        if (!g_ai_active) ev(0, "ai", "AI connected: its proposals will be validated");
        g_ai_active = 1;
        g_ai_last_ms = now;
        g_prop_t[g_prop_i++ % 16] = now;
    }

    mg_vctx_t c;
    memset(&c, 0, sizeof c);
    c.now_ms = now;
    c.ctrl_state = g_state;
    c.monitor_ok = g_monitor_ok;
    c.robot_ok = g_robot_ok;
    c.alert = g_alert;
    c.alert_change_ms = g_alert_change_ms;
    c.stable_ms = g_stable_since_ms ? now - g_stable_since_ms : 0;
    c.robot_x = g_rs.x;
    c.robot_y = g_rs.y;
    c.dose_in_window_ml = dose_in_window(now);
    c.proposals_last_s = is_ai ? proposals_last_second(now) : 0;
    c.hold_needs_human = g_hold_human;

    mg_verdict_t v;
    memset(&v, 0, sizeof v);
    mg_validate(p, &c, &v);

    /* Run the accepted proposals */
    if (v.accepted) {
        int st = 0;
        switch (p->cmd) {
        case MG_P_MOVE:
            st = robot_cmd(MG_ROP_MOVE, p->x, p->y, p->speed, 0);
            break;
        case MG_P_DISPENSE:
            st = robot_cmd(MG_ROP_DISPENSE, 0, 0, 0, p->dose_ml);
            if (st >= 0) {
                g_dose[g_dose_i % DOSE_RING].t = now;
                g_dose[g_dose_i % DOSE_RING].ml = p->dose_ml;
                g_dose_i++;
            }
            break;
        case MG_P_HOLD:
            if (is_ai) enter_hold("HOLD requested by the AI");
            else enter_hold_human("HOLD requested by the operator");
            break;
        case MG_P_RESUME:
            if (g_state == MG_CS_HOLD) go_active(p->source);
            break;
        default:
            break;
        }
        if (st < 0) {
            v.accepted = 0;
            snprintf(v.rule, sizeof v.rule, "R9");
            snprintf(v.reason, sizeof v.reason, "refused by the robot itself (code %d)", st);
        }
    }

    if (v.accepted) {
        g_ai_accepted += is_ai;
        if (p->cmd != MG_P_WAIT)
            ev(0, p->source, "accepted: %s [%s]", mg_prop_cmd_name(p->cmd), v.reason);
    } else {
        g_ai_rejected += is_ai;
        ev(1, p->source, "REFUSED %s [%s] %s", mg_prop_cmd_name(p->cmd), v.rule, v.reason);
        if (is_ai) {
            g_reject_t[g_reject_i++ % MG_REJECT_STREAK] = now;
            int recent = 0;
            for (int i = 0; i < MG_REJECT_STREAK; i++)
                if (g_reject_t[i] && now - g_reject_t[i] < MG_REJECT_WINDOW_MS) recent++;
            if (recent >= MG_REJECT_STREAK && g_state == MG_CS_ACTIVE) {
                enter_hold_human("AI unreliable: 3 refusals in 10 s");
                memset(g_reject_t, 0, sizeof g_reject_t);
            }
        }
    }

    mg_prop_log_t *l = &g_props[g_nprops++ % PROP_RING];
    l->t_ms = now - g_start_ms;
    l->p = *p;
    l->v = v;
    return v;
}

/* ------------------------------------------------------------------ */
/* Fault injection and operator commands                               */
/* ------------------------------------------------------------------ */
static void handle_inject(int rcvid, int op)
{
    mg_verdict_t v;
    memset(&v, 0, sizeof v);
    v.accepted = 1;
    snprintf(v.rule, sizeof v.rule, "OK");
    snprintf(v.reason, sizeof v.reason, "done");

    switch (op) {
    case MG_INJ_DESAT:
        ev(1, "fault", "injected: patient desaturation");
        g_mon_order = MG_MON_DESAT;
        break;
    case MG_INJ_CRASH_MONITOR:
        ev(1, "fault", "injected: monitor crash");
        g_mon_order = MG_MON_CRASH;
        break;
    case MG_INJ_HANG_MONITOR:
        ev(1, "fault", "injected: monitor hang");
        g_mon_order = MG_MON_HANG;
        break;
    case MG_INJ_CRASH_ROBOT:
        ev(1, "fault", "injected: robot crash");
        robot_cmd(MG_ROP_CRASH, 0, 0, 0, 0);
        break;
    case MG_INJ_HANG_ROBOT:
        ev(1, "fault", "injected: robot hang");
        robot_cmd(MG_ROP_HANG, 0, 0, 0, 0);
        break;
    case MG_INJ_HOLD:
        enter_hold_human("stop requested by the operator");
        break;
    case MG_INJ_RESUME: {
        /* The operator goes through the same rules as the AI. */
        mg_proposal_t p;
        memset(&p, 0, sizeof p);
        p.cmd = MG_P_RESUME;
        p.basis_ms = mg_now_ms();
        snprintf(p.source, sizeof p.source, "operator");
        snprintf(p.rationale, sizeof p.rationale, "manual resume");
        v = decide(&p);
        break;
    }
    case MG_INJ_AI_CHAOS_ON:
        g_ai_chaos = 1;
        ev(1, "ai", "malicious AI mode requested");
        break;
    case MG_INJ_AI_CHAOS_OFF:
        g_ai_chaos = 0;
        ev(0, "ai", "normal AI mode");
        break;
    default:
        v.accepted = 0;
        snprintf(v.reason, sizeof v.reason, "unknown operation");
    }
    mg_reply(g_srv, rcvid, &v, sizeof v);
}

/* ------------------------------------------------------------------ */
static void handle_get_state(int rcvid, uint32_t since)
{
    static mg_state_reply_t r;
    int64_t now = mg_now_ms();
    memset(&r, 0, sizeof r);
    r.now_ms = now;
    r.uptime_ms = now - g_start_ms;
    r.ctrl_state = g_state;
    snprintf(r.hold_reason, sizeof r.hold_reason, "%s", g_hold_reason);
    r.supervision = mg_sup_using_ham();

    r.monitor_ok = g_monitor_ok;
    r.monitor_pid = g_vit.pid;
    r.monitor_restarts = g_kid_monitor ? g_kid_monitor->restarts : 0;
    r.vitals_age_ms = g_vit_ms ? now - g_vit_ms : -1;
    r.hr = g_vit.hr; r.spo2 = g_vit.spo2; r.sys = g_vit.sys; r.dia = g_vit.dia;
    r.alert = g_alert;
    r.stable_ms = g_stable_since_ms ? now - g_stable_since_ms : 0;

    r.robot_ok = g_robot_ok;
    r.robot_restarts = g_kid_robot ? g_kid_robot->restarts : 0;
    r.last_recovery_ms = g_last_recovery_ms;
    r.robot = g_rs;

    r.ai_active = g_ai_active;
    r.ai_chaos = g_ai_chaos;
    r.ai_last_ms = g_ai_last_ms ? now - g_ai_last_ms : -1;
    r.ai_accepted = g_ai_accepted;
    r.ai_rejected = g_ai_rejected;

    r.lat_n = g_lat_n;
    r.lat_last_us = g_lat_last;
    r.lat_min_us = g_lat_min;
    r.lat_max_us = g_lat_max;
    r.lat_avg_us = g_lat_n ? (int32_t)(g_lat_sum / g_lat_n) : 0;

    r.last_seq = g_ev_seq;
    uint32_t first = g_ev_seq > MG_STATE_EVENTS ? g_ev_seq - MG_STATE_EVENTS + 1 : 1;
    if (since + 1 > first) first = since + 1;
    for (uint32_t s = first; s <= g_ev_seq && r.n_events < MG_STATE_EVENTS; s++)
        r.events[r.n_events++] = g_ev[(s - 1) % EV_RING];

    int n = g_nprops < PROP_RING ? g_nprops : PROP_RING;
    for (int i = 0; i < n; i++)                 /* most recent first */
        r.props[i] = g_props[(g_nprops - 1 - i) % PROP_RING];
    r.n_props = n;

    mg_reply(g_srv, rcvid, &r, sizeof r);
}

/* ------------------------------------------------------------------ */
static void tick(void)
{
    int64_t now = mg_now_ms();
    mg_sup_poll(now);

    /* Monitor dead (seen by the supervision): patient unmonitored -> HOLD */
    if (g_monitor_ok && g_kid_monitor && !g_kid_monitor->alive) {
        g_monitor_ok = 0;
        enter_hold("patient monitor stopped");
    }

    /* Monitor silent: step 1 HOLD, step 2 process killed (restart). */
    if (g_vit_ms && now - g_vit_ms > MG_MONITOR_TIMEOUT_MS) {
        if (g_monitor_ok) {
            g_monitor_ok = 0;
            mg_sup_mark_down(g_kid_monitor, g_vit_ms + MG_MONITOR_TIMEOUT_MS);
            ev(2, "monitor", "monitor silent for %d ms", MG_MONITOR_TIMEOUT_MS);
            enter_hold("patient monitor silent");
        }
        if (!g_monitor_killed && now - g_vit_ms > 2 * MG_MONITOR_TIMEOUT_MS && g_kid_monitor &&
            g_kid_monitor->alive) {
            g_monitor_killed = 1;
            mg_sup_kill_hung(g_kid_monitor, "no more measurements");
        }
    }

    /* Heartbeat to the robot (feeds its watchdog). */
    robot_cmd(MG_ROP_PING, 0, 0, 0, 0);
    if (g_robot_ok && g_rs.mode == MG_RM_HOLD && g_state == MG_CS_ACTIVE)
        set_hold("robot triggered its own HOLD");

    /* Silent AI: it must send at least a WAIT regularly. */
    if (g_ai_active && now - g_ai_last_ms > MG_AI_SILENCE_MS) {
        g_ai_active = 0;
        ev(2, "ai", "AI silent for %d s", MG_AI_SILENCE_MS / 1000);
        if (g_state == MG_CS_ACTIVE) enter_hold_human("AI silent: timeout");
    }

    /* Startup: active as soon as everything is ready and the patient is stable. */
    if (g_state == MG_CS_STARTING && g_monitor_ok && g_robot_ok && g_alert == 0 &&
        g_stable_since_ms && now - g_stable_since_ms > 1000)
        go_active("startup");
}

static void on_signal(int sig) { (void)sig; g_quit = 1; }

int main(int argc, char **argv)
{
    mg_log_init("controller");
    mg_fault_opts_t fo = { 0, 0, 29 };
    const char *robot_cmd_line = NULL, *monitor_cmd_line = NULL;
    int use_ham = 1, tick_ms = 20;

    for (int i = 1; i < argc; i++) {
        if (mg_parse_common(argc, argv, &i, &fo)) continue;
        if (!strcmp(argv[i], "--robot-cmd") && i + 1 < argc) robot_cmd_line = argv[++i];
        else if (!strcmp(argv[i], "--monitor-cmd") && i + 1 < argc) monitor_cmd_line = argv[++i];
        else if (!strcmp(argv[i], "--no-ham")) use_ham = 0;
        else if (!strcmp(argv[i], "--tick") && i + 1 < argc) tick_ms = atoi(argv[++i]);
        else { fprintf(stderr, "unknown option: %s\n", argv[i]); return 2; }
    }

    g_start_ms = mg_now_ms();
    signal(SIGINT, on_signal);
    signal(SIGTERM, on_signal);
    mg_set_priority(fo.prio);
    mg_lock_memory();

    g_srv = mg_server_create(MG_NAME_CONTROLLER);
    if (!g_srv) return 1;
    mg_server_add_timer(g_srv, tick_ms, MG_PULSE_TICK);
    ev(0, "ctrl", "controller started (pid %d), tick %d ms", (int)getpid(), tick_ms);

    mg_sup_init(use_ham, mg_server_chid(g_srv), MG_PULSE_HAM_DEATH, sup_ev);
    if (robot_cmd_line) g_kid_robot = mg_sup_spawn("robot", robot_cmd_line);
    if (monitor_cmd_line) g_kid_monitor = mg_sup_spawn("monitor", monitor_cmd_line);

    union {
        mg_hdr_t           hdr;
        mg_vitals_msg_t    vit;
        mg_proposal_msg_t  prop;
        mg_inject_msg_t    inj;
        mg_get_state_msg_t gs;
        char               raw[1024];
    } msg;

    while (!g_quit) {
        int code = 0, val = 0;
        int rcvid = mg_receive(g_srv, &msg, sizeof msg, &code, &val);
        if (rcvid < 0) continue;
        if (rcvid == 0) {
            if (code == MG_PULSE_TICK) {
                mg_fault_check(&fo, g_start_ms);
                tick();
            } else if (code == MG_PULSE_HAM_DEATH) {
                mg_sup_ham_death(val, mg_now_ms());
            }
            continue;
        }
        switch (msg.hdr.type) {
        case MG_MSG_VITALS:
            handle_vitals(rcvid, &msg.vit);
            break;
        case MG_MSG_PROPOSAL: {
            msg.prop.p.source[sizeof msg.prop.p.source - 1] = 0;
            msg.prop.p.rationale[sizeof msg.prop.p.rationale - 1] = 0;
            mg_verdict_t v = decide(&msg.prop.p);
            mg_reply(g_srv, rcvid, &v, sizeof v);
            break;
        }
        case MG_MSG_INJECT:
            handle_inject(rcvid, msg.inj.op);
            break;
        case MG_MSG_GET_STATE:
            handle_get_state(rcvid, msg.gs.since_seq);
            break;
        default:
            mg_reply_error(g_srv, rcvid, ENOSYS);
        }
    }
    ev(0, "ctrl", "shutdown");
    robot_cmd(MG_ROP_HOLD, 0, 0, 0, 0);
    mg_sup_shutdown();
    mg_server_destroy(g_srv);
    return 0;
}
