#include "mg_common.h"

#include <errno.h>
#include <pthread.h>
#include <sched.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <time.h>
#include <unistd.h>

static const char *g_prog = "mediguard";

int64_t mg_now_ns(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (int64_t)ts.tv_sec * 1000000000LL + ts.tv_nsec;
}

int64_t mg_now_ms(void) { return mg_now_ns() / 1000000LL; }

void mg_log_init(const char *progname) { g_prog = progname; }

void mg_log(const char *fmt, ...)
{
    char buf[512];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof buf, fmt, ap);
    va_end(ap);
    /* Plain ASCII only: the QNX console does not render UTF-8 (accents in
       operator names or Unity text would show as garbage). */
    for (char *c = buf; *c; c++)
        if ((unsigned char)*c >= 0x80) *c = '?';
    int64_t ms = mg_now_ms();
    fprintf(stderr, "[%6lld.%03lld] %-10s %s\n", (long long)(ms / 1000) % 1000000,
            (long long)(ms % 1000), g_prog, buf);
    fflush(stderr);
}

int mg_set_priority(int prio)
{
    if (prio <= 0) return 0;
    struct sched_param sp;
    memset(&sp, 0, sizeof sp);
    sp.sched_priority = prio;
    int rc = pthread_setschedparam(pthread_self(), SCHED_RR, &sp);
    if (rc != 0) {
#ifdef MG_QNX
        mg_log("priority %d refused: %s", prio, strerror(rc));
#else
        mg_log("simulation: real-time priority %d ignored (%s)", prio, strerror(rc));
#endif
        return -1;
    }
    mg_log("real-time priority SCHED_RR %d", prio);
    return 0;
}

void mg_lock_memory(void)
{
#ifdef MG_QNX
    /* Évite les défauts de page pendant le traitement d'une alerte. */
    if (mlockall(MCL_CURRENT | MCL_FUTURE) != 0)
        mg_log("mlockall: %s", strerror(errno));
#endif
}

int mg_parse_common(int argc, char **argv, int *i, mg_fault_opts_t *o)
{
    const char *a = argv[*i];
    if (*i + 1 >= argc) return 0;
    if (!strcmp(a, "--crash-after")) { o->crash_after_s = atof(argv[++*i]); return 1; }
    if (!strcmp(a, "--hang-after"))  { o->hang_after_s = atof(argv[++*i]); return 1; }
    if (!strcmp(a, "--prio"))        { o->prio = atoi(argv[++*i]); return 1; }
    return 0;
}

void mg_crash_now(const char *why)
{
    mg_log("FAULT INJECTION: crash (%s)", why);
    volatile int *p = NULL;
    *p = 42;                    /* vrai SIGSEGV : HAM voit une mort réelle */
    abort();
}

void mg_hang_now(const char *why)
{
    mg_log("FAULT INJECTION: hang (%s)", why);
    volatile unsigned long n = 0;
    for (;;) {                  /* ne répond plus aux messages */
        n++;
        if ((n & 0xFFFFFF) == 0) usleep(1000);
    }
}

void mg_fault_check(const mg_fault_opts_t *o, int64_t start_ms)
{
    double el = (mg_now_ms() - start_ms) / 1000.0;
    if (o->crash_after_s > 0 && el >= o->crash_after_s) mg_crash_now("--crash-after");
    if (o->hang_after_s > 0 && el >= o->hang_after_s) mg_hang_now("--hang-after");
}
