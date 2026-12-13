/*
 * MediGuard - supervision des processus robot et moniteur.
 *
 * 1. Si HAM (High Availability Manager) est présent : chaque enfant est
 *    attaché à HAM avec une condition CONDDEATH et deux actions :
 *      - ham_action_restart       : HAM relance le processus ;
 *      - ham_action_notify_pulse  : HAM prévient le contrôleur (pulse).
 *    HREARMAFTERRESTART garde la supervision active après chaque relance.
 * 2. Sinon (HAM absent, ou simulation Linux/macOS) : repli interne, dans
 *    l'esprit de QPLMS : le contrôleur récolte la mort de l'enfant
 *    (waitpid) et le relance lui-même avec un délai de garde.
 *
 * Dans les deux cas, un processus figé (qui ne répond plus) est tué par
 * le contrôleur (SIGKILL), ce qui ramène au cas « mort -> relance » :
 * récupération en plusieurs étapes.
 */
#ifndef MG_SUPERVISOR_H
#define MG_SUPERVISOR_H

#include <sys/types.h>
#include <stdint.h>

#define MG_SUP_MAX 4

typedef struct {
    char    name[16];
    char    cmdline[256];
    pid_t   pid;              /* pid connu (enfant ou relancé par HAM) */
    int     alive;
    int     ham;              /* supervisé par HAM */
    int     restarts;
    int64_t down_since_ms;    /* 0 si vivant */
    int64_t respawn_at_ms;
} mg_child_t;

typedef void (*mg_sup_event_fn)(int level, const char *src, const char *fmt, ...);

/* chid/pulse : où HAM doit envoyer la notification de mort. */
int  mg_sup_init(int use_ham, int chid, int pulse_code, mg_sup_event_fn ev);
int  mg_sup_using_ham(void);
mg_child_t *mg_sup_spawn(const char *name, const char *cmdline);
/* À appeler à chaque tick : récolte les morts, relance (mode interne). */
void mg_sup_poll(int64_t now_ms);
/* Un processus ne répond plus : le tuer pour forcer la relance. */
void mg_sup_kill_hung(mg_child_t *c, const char *why);
/* Notification HAM reçue (valeur du pulse = index de l'enfant). */
void mg_sup_ham_death(int index, int64_t now_ms);
/* Le processus ne répond plus (détecté par le contrôleur). */
void mg_sup_mark_down(mg_child_t *c, int64_t now_ms);
/* Le processus a été revu vivant : renvoie la durée de récupération en
 * ms s'il était tombé, -1 sinon. */
int64_t mg_sup_seen_alive(mg_child_t *c, pid_t pid, int64_t now_ms);
mg_child_t *mg_sup_child(int index);
void mg_sup_shutdown(void);

#endif
