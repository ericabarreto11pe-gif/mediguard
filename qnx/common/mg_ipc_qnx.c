/*
 * MediGuard - messagerie native QNX (micro-noyau Neutrino, QNX SDP 8.0).
 * Compilé uniquement avec -DMG_QNX.
 */
#ifdef MG_QNX
#include "mg_ipc.h"
#include "mg_common.h"
#include "mg_proto.h"

#include <errno.h>
#include <pthread.h>
#include <sched.h>
#include <signal.h>
#include <stdlib.h>
#include <string.h>
#include <sys/dispatch.h>
#include <sys/iomsg.h>
#include <sys/neutrino.h>
#include <time.h>

struct mg_server {
    name_attach_t *att;
    int            self_coid;   /* connexion latérale pour les pulses de timer */
};

mg_server_t *mg_server_create(const char *name)
{
    mg_server_t *s = calloc(1, sizeof *s);
    if (!s) return NULL;
    /* name_attach crée le canal (avec _NTO_CHF_DISCONNECT / _NTO_CHF_UNBLOCK)
     * et publie le nom sous /dev/name/local/<name>. */
    s->att = name_attach(NULL, name, 0);
    if (!s->att) {
        mg_log("name_attach(%s): %s", name, strerror(errno));
        free(s);
        return NULL;
    }
    s->self_coid = -1;
    mg_log("QNX server published: /dev/name/local/%s (chid %d)", name, s->att->chid);
    return s;
}

void mg_server_destroy(mg_server_t *s)
{
    if (!s) return;
    if (s->self_coid >= 0) ConnectDetach(s->self_coid);
    name_detach(s->att, 0);
    free(s);
}

int mg_server_chid(mg_server_t *s) { return s->att->chid; }

int mg_server_add_timer(mg_server_t *s, int period_ms, int code)
{
    if (s->self_coid < 0) {
        s->self_coid = ConnectAttach(0, 0, s->att->chid, _NTO_SIDE_CHANNEL, 0);
        if (s->self_coid == -1) return -1;
    }
    /* Le pulse du timer est livré à la priorité du thread serveur : une
     * échéance de sécurité n'est pas retardée par des tâches moins urgentes. */
    struct sched_param sp;
    int policy;
    pthread_getschedparam(pthread_self(), &policy, &sp);

    struct sigevent ev;
    SIGEV_PULSE_INIT(&ev, s->self_coid, sp.sched_priority, code, 0);

    timer_t tid;
    if (timer_create(CLOCK_MONOTONIC, &ev, &tid) == -1) {
        mg_log("timer_create: %s", strerror(errno));
        return -1;
    }
    struct itimerspec its;
    its.it_value.tv_sec = period_ms / 1000;
    its.it_value.tv_nsec = (period_ms % 1000) * 1000000L;
    its.it_interval = its.it_value;
    if (timer_settime(tid, 0, &its, NULL) == -1) return -1;
    mg_log("periodic timer %d ms -> pulse %d (prio %d)", period_ms, code, sp.sched_priority);
    return 0;
}

int mg_receive(mg_server_t *s, void *buf, size_t len, int *pulse_code, int *pulse_value)
{
    for (;;) {
        int rcvid = MsgReceive(s->att->chid, buf, len, NULL);
        if (rcvid == -1) {
            if (errno == EINTR) continue;
            return -1;
        }
        if (rcvid == 0) {                       /* pulse */
            struct _pulse *p = buf;
            switch (p->code) {
            case _PULSE_CODE_DISCONNECT:        /* un client a fermé sa connexion */
                ConnectDetach(p->scoid);
                continue;
            case _PULSE_CODE_UNBLOCK:           /* client expiré : nos réponses sont immédiates */
                continue;
            default:
                if (p->code < 0) continue;      /* autres pulses système */
                if (pulse_code) *pulse_code = p->code;
                if (pulse_value) *pulse_value = p->value.sival_int;
                return 0;
            }
        }
        mg_hdr_t *h = buf;
        if (h->type == _IO_CONNECT) {           /* name_open() d'un client */
            MsgReply(rcvid, EOK, NULL, 0);
            continue;
        }
        if (h->type > _IO_BASE && h->type <= _IO_MAX) {
            MsgError(rcvid, ENOSYS);
            continue;
        }
        return rcvid;
    }
}

int mg_reply(mg_server_t *s, int rcvid, const void *buf, size_t len)
{
    (void)s;
    return MsgReply(rcvid, EOK, buf, len) == -1 ? -1 : 0;
}

int mg_reply_error(mg_server_t *s, int rcvid, int err)
{
    (void)s;
    return MsgError(rcvid, err) == -1 ? -1 : 0;
}

int mg_connect(const char *name) { return name_open(name, 0); }

void mg_disconnect(int coid)
{
    if (coid >= 0) name_close(coid);
}

int mg_send(int coid, const void *sbuf, size_t slen, void *rbuf, size_t rlen, int timeout_ms)
{
    if (coid < 0) { errno = EBADF; return -1; }
    if (timeout_ms > 0) {
        /* Borne le temps passé bloqué en SEND et en REPLY : un serveur
         * planté ou figé ne peut pas bloquer l'appelant. */
        uint64_t ns = (uint64_t)timeout_ms * 1000000ULL;
        TimerTimeout(CLOCK_MONOTONIC, _NTO_TIMEOUT_SEND | _NTO_TIMEOUT_REPLY, NULL, &ns, NULL);
    }
    return MsgSend(coid, sbuf, slen, rbuf, rlen) == -1 ? -1 : 0;
}
#endif
