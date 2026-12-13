/* MediGuard - utilitaires communs (temps, journal, priorités, pannes). */
#ifndef MG_COMMON_H
#define MG_COMMON_H

#include <stdint.h>
#include <stdio.h>

int64_t mg_now_ns(void);                 /* CLOCK_MONOTONIC */
int64_t mg_now_ms(void);

void mg_log_init(const char *progname);
void mg_log(const char *fmt, ...) __attribute__((format(printf, 1, 2)));

/* Fixe la priorité temps réel du thread courant (SCHED_RR sur QNX).
 * En simulation Linux/macOS, l'échec (droits) est simplement signalé. */
int  mg_set_priority(int prio);
void mg_lock_memory(void);

/* Options d'injection de pannes communes à tous les programmes :
 *   --crash-after S   plante (SIGSEGV réel) après S secondes
 *   --hang-after S    se bloque (boucle infinie) après S secondes
 *   --prio N          priorité temps réel */
typedef struct {
    double crash_after_s;
    double hang_after_s;
    int    prio;
} mg_fault_opts_t;

/* Lit les options communes ; renvoie 1 si argv[*i] a été consommé. */
int  mg_parse_common(int argc, char **argv, int *i, mg_fault_opts_t *o);
void mg_fault_check(const mg_fault_opts_t *o, int64_t start_ms);
void mg_crash_now(const char *why) __attribute__((noreturn));
void mg_hang_now(const char *why) __attribute__((noreturn));

#endif
