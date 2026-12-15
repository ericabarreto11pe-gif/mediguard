/* MediGuard - shared gateway helpers (gateway.c, unity_link.c). */
#ifndef MG_GW_H
#define MG_GW_H

#include <stddef.h>

/* growable output buffer */
typedef struct { char *b; size_t n, cap; } sbuf_t;
void sb_add(sbuf_t *s, const char *fmt, ...) __attribute__((format(printf, 2, 3)));
void sb_str(sbuf_t *s, const char *str);          /* escaped JSON string */

/* mini-lecteur JSON (objets plats) */
const char *json_find(const char *js, const char *key);
double      json_num(const char *js, const char *key, double def);
void        json_str(const char *js, const char *key, char *out, size_t n);

/* send everything on a socket: 0 ok, -1 error */
int send_all(int fd, const char *b, size_t n);

/* message to the controller on connection *coid (one per thread) */
int ctrl_send_on(int *coid, const void *m, size_t ml, void *r, size_t rl);

/* lien Unity (unity_link.c) */
void unity_link_start(int port, int prio);
void unity_state_json(sbuf_t *o);                 /* "unity":{...} for /api/state */
void unity_web_request(sbuf_t *o, const char *body);

#endif
