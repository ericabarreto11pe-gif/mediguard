/*
 * MediGuard - émulation de la messagerie QNX pour la simulation
 * Linux/macOS (sockets UNIX dans /tmp/mediguard).
 *
 * Même sémantique que QNX : le client est bloqué jusqu'à la réponse du
 * serveur ; un timer périodique se présente comme un pulse. Aucune
 * garantie temps réel : c'est un banc de développement.
 */
#ifndef MG_QNX
#include "mg_ipc.h"
#include "mg_common.h"

#include <errno.h>
#include <poll.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <unistd.h>

#define MG_SOCK_DIR "/tmp/mediguard"
#define MAX_CLIENTS 32
#define MAX_TIMERS 4
#define MAX_CONNS 16

struct mg_timer { int period_ms, code; int64_t next_ms; };

struct mg_server {
    int  lfd;
    char path[108];
    int  clients[MAX_CLIENTS];
    int  nclients;
    struct mg_timer timers[MAX_TIMERS];
    int  ntimers;
};

static void sock_path(const char *name, char *out, size_t n)
{
    snprintf(out, n, MG_SOCK_DIR "/%s.sock", name);
}

static int read_full(int fd, void *buf, size_t n)
{
    char *p = buf;
    while (n) {
        ssize_t r = read(fd, p, n);
        if (r == 0) return -1;
        if (r < 0) { if (errno == EINTR) continue; return -1; }
        p += r; n -= (size_t)r;
    }
    return 0;
}

static int write_full(int fd, const void *buf, size_t n)
{
    const char *p = buf;
    while (n) {
        ssize_t r = write(fd, p, n);
        if (r < 0) { if (errno == EINTR) continue; return -1; }
        p += r; n -= (size_t)r;
    }
    return 0;
}

mg_server_t *mg_server_create(const char *name)
{
    signal(SIGPIPE, SIG_IGN);
    mkdir(MG_SOCK_DIR, 0777);
    mg_server_t *s = calloc(1, sizeof *s);
    if (!s) return NULL;
    sock_path(name, s->path, sizeof s->path);
    unlink(s->path);
    s->lfd = socket(AF_UNIX, SOCK_STREAM, 0);
    struct sockaddr_un a;
    memset(&a, 0, sizeof a);
    a.sun_family = AF_UNIX;
    memcpy(a.sun_path, s->path, sizeof a.sun_path);
    if (s->lfd < 0 || bind(s->lfd, (struct sockaddr *)&a, sizeof a) < 0 || listen(s->lfd, 16) < 0) {
        mg_log("server %s: %s", s->path, strerror(errno));
        free(s);
        return NULL;
    }
    mg_log("simulated server: %s", s->path);
    return s;
}

void mg_server_destroy(mg_server_t *s)
{
    if (!s) return;
    for (int i = 0; i < s->nclients; i++) close(s->clients[i]);
    close(s->lfd);
    unlink(s->path);
    free(s);
}

int mg_server_chid(mg_server_t *s) { (void)s; return -1; }

int mg_server_add_timer(mg_server_t *s, int period_ms, int code)
{
    if (s->ntimers >= MAX_TIMERS) return -1;
    struct mg_timer *t = &s->timers[s->ntimers++];
    t->period_ms = period_ms;
    t->code = code;
    t->next_ms = mg_now_ms() + period_ms;
    mg_log("periodic timer %d ms -> pulse %d (simulated)", period_ms, code);
    return 0;
}

static void drop_client(mg_server_t *s, int idx)
{
    close(s->clients[idx]);
    s->clients[idx] = s->clients[--s->nclients];
}

int mg_receive(mg_server_t *s, void *buf, size_t len, int *pulse_code, int *pulse_value)
{
    for (;;) {
        int64_t now = mg_now_ms();
        int timeout = -1;
        for (int i = 0; i < s->ntimers; i++) {
            struct mg_timer *t = &s->timers[i];
            if (now >= t->next_ms) {
                t->next_ms += t->period_ms;
                if (t->next_ms < now) t->next_ms = now + t->period_ms; /* rattrapage */
                if (pulse_code) *pulse_code = t->code;
                if (pulse_value) *pulse_value = 0;
                return 0;
            }
            int d = (int)(t->next_ms - now);
            if (timeout < 0 || d < timeout) timeout = d;
        }

        struct pollfd pf[MAX_CLIENTS + 1];
        pf[0].fd = s->lfd;
        pf[0].events = POLLIN;
        for (int i = 0; i < s->nclients; i++) {
            pf[i + 1].fd = s->clients[i];
            pf[i + 1].events = POLLIN;
        }
        int n = poll(pf, (nfds_t)s->nclients + 1, timeout);
        if (n < 0) { if (errno == EINTR) continue; return -1; }
        if (n == 0) continue;

        if (pf[0].revents & POLLIN) {
            int c = accept(s->lfd, NULL, NULL);
            if (c >= 0) {
                if (s->nclients < MAX_CLIENTS) s->clients[s->nclients++] = c;
                else close(c);
            }
        }
        for (int i = s->nclients - 1; i >= 0; i--) {
            if (!(pf[i + 1].revents & (POLLIN | POLLHUP | POLLERR))) continue;
            int fd = s->clients[i];
            uint32_t mlen;
            if (read_full(fd, &mlen, sizeof mlen) < 0 || mlen > (1u << 20)) {
                drop_client(s, i);
                continue;
            }
            size_t take = mlen < len ? mlen : len;
            memset(buf, 0, len);
            if (read_full(fd, buf, take) < 0) { drop_client(s, i); continue; }
            for (size_t rest = mlen - take; rest > 0;) {      /* surplus ignoré */
                char tmp[256];
                size_t k = rest < sizeof tmp ? rest : sizeof tmp;
                if (read_full(fd, tmp, k) < 0) break;
                rest -= k;
            }
            return fd;                                         /* rcvid = descripteur */
        }
    }
}

static int reply_raw(int rcvid, int32_t status, const void *buf, size_t len)
{
    uint32_t l = (uint32_t)len;
    if (write_full(rcvid, &status, sizeof status) < 0) return -1;
    if (write_full(rcvid, &l, sizeof l) < 0) return -1;
    if (len && write_full(rcvid, buf, len) < 0) return -1;
    return 0;
}

int mg_reply(mg_server_t *s, int rcvid, const void *buf, size_t len)
{
    (void)s;
    return reply_raw(rcvid, 0, buf, len);
}

int mg_reply_error(mg_server_t *s, int rcvid, int err)
{
    (void)s;
    return reply_raw(rcvid, -err, NULL, 0);
}

/* ---------------- côté client ---------------- */
struct mg_conn { int used; int fd; char name[64]; };
static struct mg_conn g_conns[MAX_CONNS];

static int open_fd(const char *name)
{
    char path[108];
    sock_path(name, path, sizeof path);
    int fd = socket(AF_UNIX, SOCK_STREAM, 0);
    if (fd < 0) return -1;
    struct sockaddr_un a;
    memset(&a, 0, sizeof a);
    a.sun_family = AF_UNIX;
    memcpy(a.sun_path, path, sizeof a.sun_path);
    if (connect(fd, (struct sockaddr *)&a, sizeof a) < 0) {
        close(fd);
        errno = ESRCH;          /* comme name_open() sans serveur */
        return -1;
    }
    return fd;
}

int mg_connect(const char *name)
{
    signal(SIGPIPE, SIG_IGN);
    int fd = open_fd(name);
    if (fd < 0) return -1;
    for (int i = 0; i < MAX_CONNS; i++) {
        if (!g_conns[i].used) {
            g_conns[i].used = 1;
            g_conns[i].fd = fd;
            snprintf(g_conns[i].name, sizeof g_conns[i].name, "%s", name);
            return i;
        }
    }
    close(fd);
    errno = EMFILE;
    return -1;
}

void mg_disconnect(int coid)
{
    if (coid < 0 || coid >= MAX_CONNS || !g_conns[coid].used) return;
    if (g_conns[coid].fd >= 0) close(g_conns[coid].fd);
    g_conns[coid].used = 0;
}

int mg_send(int coid, const void *sbuf, size_t slen, void *rbuf, size_t rlen, int timeout_ms)
{
    if (coid < 0 || coid >= MAX_CONNS || !g_conns[coid].used) { errno = EBADF; return -1; }
    struct mg_conn *c = &g_conns[coid];
    if (c->fd < 0) {
        /* connexion perdue (expiration précédente) : comme sur QNX, le
         * serveur mort renvoie ESRCH */
        c->fd = open_fd(c->name);
        if (c->fd < 0) { errno = ESRCH; return -1; }
    }
    uint32_t l = (uint32_t)slen;
    if (write_full(c->fd, &l, sizeof l) < 0 || write_full(c->fd, sbuf, slen) < 0) {
        close(c->fd); c->fd = -1;
        errno = ESRCH;
        return -1;
    }
    struct pollfd pf = { .fd = c->fd, .events = POLLIN };
    int n;
    do { n = poll(&pf, 1, timeout_ms > 0 ? timeout_ms : -1); } while (n < 0 && errno == EINTR);
    if (n == 0) {
        close(c->fd); c->fd = -1;               /* réponse tardive abandonnée */
        errno = ETIMEDOUT;
        return -1;
    }
    int32_t status;
    uint32_t len;
    if (read_full(c->fd, &status, sizeof status) < 0 || read_full(c->fd, &len, sizeof len) < 0) {
        close(c->fd); c->fd = -1;
        errno = ESRCH;
        return -1;
    }
    size_t take = len < rlen ? len : rlen;
    if (take && read_full(c->fd, rbuf, take) < 0) { close(c->fd); c->fd = -1; errno = ESRCH; return -1; }
    for (size_t rest = len - take; rest > 0;) {
        char tmp[256];
        size_t k = rest < sizeof tmp ? rest : sizeof tmp;
        if (read_full(c->fd, tmp, k) < 0) break;
        rest -= k;
    }
    if (status < 0) { errno = -status; return -1; }
    return 0;
}
#endif
