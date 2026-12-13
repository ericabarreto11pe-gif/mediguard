#include "supervisor.h"
#include "mg_common.h"

#include <errno.h>
#include <signal.h>
#include <spawn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/wait.h>
#include <unistd.h>

#if defined(MG_QNX) && defined(MG_HAVE_HAM)
#include <ha/ham.h>
#include <sys/netmgr.h>
#endif

extern char **environ;

static mg_child_t g_kids[MG_SUP_MAX];
static int g_nkids;
static int g_ham;
static int g_chid = -1, g_pulse;
static mg_sup_event_fn g_ev;

#define RESPAWN_DELAY_MS 150

int mg_sup_using_ham(void) { return g_ham; }
mg_child_t *mg_sup_child(int i) { return (i >= 0 && i < g_nkids) ? &g_kids[i] : NULL; }

int mg_sup_init(int use_ham, int chid, int pulse_code, mg_sup_event_fn ev)
{
    g_ev = ev;
    g_chid = chid;
    g_pulse = pulse_code;
    g_ham = 0;
#if defined(MG_QNX) && defined(MG_HAVE_HAM)
    if (use_ham) {
        if (ham_connect(0) == -1) {
            g_ev(1, "superv", "HAM not available (%s): falling back to internal supervision", strerror(errno));
        } else {
            g_ham = 1;
            g_ev(3, "superv", "HAM connected: supervision by the High Availability Manager");
        }
    }
#else
    if (use_ham)
        g_ev(1, "superv", "HAM not compiled in (simulation or HAM=0): internal supervision");
#endif
    return g_ham;
}

static pid_t do_spawn(mg_child_t *c)
{
    char buf[256];
    char *argv[24];
    int argc = 0;
    snprintf(buf, sizeof buf, "%s", c->cmdline);
    for (char *t = strtok(buf, " "); t && argc < 23; t = strtok(NULL, " ")) argv[argc++] = t;
    argv[argc] = NULL;
    if (argc == 0) return -1;
    pid_t pid;
    int rc = posix_spawn(&pid, argv[0], NULL, NULL, argv, environ);
    if (rc != 0) {
        g_ev(2, "superv", "cannot start %s: %s", c->name, strerror(rc));
        return -1;
    }
    return pid;
}

#if defined(MG_QNX) && defined(MG_HAVE_HAM)
static void ham_attach_child(mg_child_t *c, int index)
{
    char ename[32];
    snprintf(ename, sizeof ename, "mediguard_%s", c->name);
    ham_detach_name(0, ename, 0);                  /* reste d'une exécution précédente */

    ham_entity_t *e = ham_attach(ename, 0, c->pid, c->cmdline, 0);
    if (!e) { g_ev(1, "superv", "ham_attach(%s): %s", ename, strerror(errno)); return; }
    ham_condition_t *cd = ham_condition(e, CONDDEATH, "mort", HREARMAFTERRESTART);
    if (!cd) { g_ev(1, "superv", "ham_condition: %s", strerror(errno)); return; }
    ham_action_t *a1 = ham_action_restart(cd, "relance", c->cmdline, HREARMAFTERRESTART);
    ham_action_t *a2 = ham_action_notify_pulse(cd, "prevenir", ND_LOCAL_NODE, getpid(), g_chid,
                                               g_pulse, index, HREARMAFTERRESTART);
    if (!a1 || !a2) { g_ev(1, "superv", "HAM actions: %s", strerror(errno)); return; }
    c->ham = 1;
    ham_action_handle_free(a1);
    ham_action_handle_free(a2);
    ham_condition_handle_free(cd);
    ham_entity_handle_free(e);
    g_ev(0, "superv", "%s attached to HAM (CONDDEATH -> restart + pulse)", c->name);
}
#endif

mg_child_t *mg_sup_spawn(const char *name, const char *cmdline)
{
    if (g_nkids >= MG_SUP_MAX) return NULL;
    int index = g_nkids;
    mg_child_t *c = &g_kids[g_nkids++];
    memset(c, 0, sizeof *c);
    snprintf(c->name, sizeof c->name, "%s", name);
    snprintf(c->cmdline, sizeof c->cmdline, "%s", cmdline);
    c->pid = do_spawn(c);
    c->alive = c->pid > 0;
    if (c->alive) g_ev(0, "superv", "%s started (pid %d)", name, (int)c->pid);
#if defined(MG_QNX) && defined(MG_HAVE_HAM)
    if (g_ham && c->alive) ham_attach_child(c, index);
#else
    (void)index;
#endif
    return c;
}

void mg_sup_mark_down(mg_child_t *c, int64_t now_ms)
{
    if (!c) return;
    if (c->down_since_ms == 0) c->down_since_ms = now_ms;
}

static void on_death(mg_child_t *c, int status, int64_t now_ms)
{
    c->alive = 0;
    mg_sup_mark_down(c, now_ms);
    if (WIFSIGNALED(status))
        g_ev(2, "superv", "%s (pid %d) died: signal %d", c->name, (int)c->pid, WTERMSIG(status));
    else
        g_ev(2, "superv", "%s (pid %d) exited: code %d", c->name, (int)c->pid, WEXITSTATUS(status));
    if (c->ham)
        g_ev(0, "superv", "HAM will restart %s", c->name);
    else
        c->respawn_at_ms = now_ms + RESPAWN_DELAY_MS;
}

void mg_sup_poll(int64_t now_ms)
{
    int status;
    pid_t pid;
    /* récolte des enfants morts (zombies) */
    while ((pid = waitpid(-1, &status, WNOHANG)) > 0) {
        for (int i = 0; i < g_nkids; i++)
            if (g_kids[i].pid == pid) on_death(&g_kids[i], status, now_ms);
    }
    /* Processus relancé par HAM : ce n'est plus notre enfant, waitpid ne le
     * voit pas. On vérifie qu'il existe toujours. */
    for (int i = 0; i < g_nkids; i++) {
        mg_child_t *c = &g_kids[i];
        if (c->alive && c->pid > 0 && kill(c->pid, 0) == -1 && errno == ESRCH) {
            c->alive = 0;
            mg_sup_mark_down(c, now_ms);
            g_ev(2, "superv", "%s (pid %d) disappeared", c->name, (int)c->pid);
        }
        if (!c->alive && !c->ham && c->respawn_at_ms && now_ms >= c->respawn_at_ms) {
            c->respawn_at_ms = 0;
            c->pid = do_spawn(c);
            if (c->pid > 0) {
                c->alive = 1;
                c->restarts++;
                g_ev(1, "superv", "%s restarted by internal supervision (pid %d)", c->name, (int)c->pid);
            } else {
                c->respawn_at_ms = now_ms + 1000;
            }
        }
    }
}

void mg_sup_kill_hung(mg_child_t *c, const char *why)
{
    if (!c || c->pid <= 0) return;
    mg_sup_mark_down(c, mg_now_ms());
    g_ev(2, "superv", "%s hung (%s): SIGKILL pid %d", c->name, why, (int)c->pid);
    kill(c->pid, SIGKILL);
}

void mg_sup_ham_death(int index, int64_t now_ms)
{
    mg_child_t *c = mg_sup_child(index);
    if (!c) return;
    c->alive = 0;
    mg_sup_mark_down(c, now_ms);
    c->restarts++;
    g_ev(2, "HAM", "HAM pulse: %s died, restarting", c->name);
}

int64_t mg_sup_seen_alive(mg_child_t *c, pid_t pid, int64_t now_ms)
{
    if (!c) return -1;
    int64_t rec = -1;
    if (pid > 0 && pid != c->pid) {
        c->pid = pid;                     /* nouveau pid (relance par HAM) */
    }
    c->alive = 1;
    if (c->down_since_ms) {
        rec = now_ms - c->down_since_ms;
        c->down_since_ms = 0;
    }
    return rec;
}

void mg_sup_shutdown(void)
{
    for (int i = 0; i < g_nkids; i++) {
#if defined(MG_QNX) && defined(MG_HAVE_HAM)
        if (g_kids[i].ham) {
            char ename[32];
            snprintf(ename, sizeof ename, "mediguard_%s", g_kids[i].name);
            ham_detach_name(0, ename, 0);
        }
#endif
        if (g_kids[i].pid > 0) kill(g_kids[i].pid, SIGTERM);
    }
#if defined(MG_QNX) && defined(MG_HAVE_HAM)
    if (g_ham) ham_disconnect(0);
#endif
}
