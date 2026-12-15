/*
 * MediGuard - supervision of the robot and monitor processes.
 *
 * 1. If HAM (High Availability Manager) is present: each child is
 *    attached to HAM with a CONDDEATH condition and two actions:
 *      - ham_action_restart       : HAM restarts the process;
 *      - ham_action_notify_pulse  : HAM notifies the controller (pulse).
 *    HREARMAFTERRESTART keeps the supervision armed after each restart.
 * 2. Otherwise (no HAM, or Linux/macOS simulation): internal fallback, in
 *    the spirit of QPLMS: the controller reaps the child's death
 *    (waitpid) and restarts it itself after a guard delay.
 *
 * In both cases, a frozen process (one that no longer answers) is killed
 * by the controller (SIGKILL), which brings us back to "death -> restart":
 * recovery in several steps.
 */
#ifndef MG_SUPERVISOR_H
#define MG_SUPERVISOR_H

#include <sys/types.h>
#include <stdint.h>

#define MG_SUP_MAX 4

typedef struct {
    char    name[16];
    char    cmdline[256];
    pid_t   pid;              /* known pid (child, or restarted by HAM) */
    int     alive;
    int     ham;              /* supervised by HAM */
    int     restarts;
    int64_t down_since_ms;    /* 0 if alive */
    int64_t respawn_at_ms;
} mg_child_t;

typedef void (*mg_sup_event_fn)(int level, const char *src, const char *fmt, ...);

/* chid/pulse: where HAM must send the death notification. */
int  mg_sup_init(int use_ham, int chid, int pulse_code, mg_sup_event_fn ev);
int  mg_sup_using_ham(void);
mg_child_t *mg_sup_spawn(const char *name, const char *cmdline);
/* Call on every tick: reaps dead children, restarts them (internal mode). */
void mg_sup_poll(int64_t now_ms);
/* A process no longer answers: kill it to force a restart. */
void mg_sup_kill_hung(mg_child_t *c, const char *why);
/* HAM notification received (pulse value = child index). */
void mg_sup_ham_death(int index, int64_t now_ms);
/* The process no longer answers (seen by the controller). */
void mg_sup_mark_down(mg_child_t *c, int64_t now_ms);
/* The process was seen alive again: returns the recovery time in ms
 * if it had gone down, -1 otherwise. */
int64_t mg_sup_seen_alive(mg_child_t *c, pid_t pid, int64_t now_ms);
mg_child_t *mg_sup_child(int index);
void mg_sup_shutdown(void);

#endif
