/* MediGuard - common utilities (time, log, priorities, faults). */
#ifndef MG_COMMON_H
#define MG_COMMON_H

#include <stdint.h>
#include <stdio.h>

int64_t mg_now_ns(void);                 /* CLOCK_MONOTONIC */
int64_t mg_now_ms(void);

void mg_log_init(const char *progname);
void mg_log(const char *fmt, ...) __attribute__((format(printf, 1, 2)));

/* Sets the real-time priority of the current thread (SCHED_RR on QNX).
 * In the Linux/macOS simulation, a failure (permissions) is only reported. */
int  mg_set_priority(int prio);
void mg_lock_memory(void);

/* Fault-injection options shared by every program:
 *   --crash-after S   crashes (real SIGSEGV) after S seconds
 *   --hang-after S    hangs (endless loop) after S seconds
 *   --prio N          real-time priority */
typedef struct {
    double crash_after_s;
    double hang_after_s;
    int    prio;
} mg_fault_opts_t;

/* Parses the common options; returns 1 if argv[*i] was consumed. */
int  mg_parse_common(int argc, char **argv, int *i, mg_fault_opts_t *o);
void mg_fault_check(const mg_fault_opts_t *o, int64_t start_ms);
void mg_crash_now(const char *why) __attribute__((noreturn));
void mg_hang_now(const char *why) __attribute__((noreturn));

#endif
