/*
 * MediGuard - messaging layer.
 *
 * On QNX (MG_QNX): thin native implementation on top of
 *   name_attach / name_open / MsgSend / MsgReceive / MsgReply,
 *   POSIX timers that deliver pulses (timer_create + SIGEV_PULSE),
 *   TimerTimeout to bound every send.
 *
 * Elsewhere (Linux/macOS simulation): emulated with UNIX sockets in
 *   /tmp/mediguard, with the same blocking send/receive/reply
 *   semantics. The simulation is for developing without QNX; it makes
 *   no real-time claim.
 */
#ifndef MG_IPC_H
#define MG_IPC_H

#include <stddef.h>
#include <stdint.h>

typedef struct mg_server mg_server_t;

/* Creates a named server (QNX: /dev/name/local/<name>). */
mg_server_t *mg_server_create(const char *name);
void         mg_server_destroy(mg_server_t *s);

/* Adds a periodic timer that delivers pulse <code> to the server. */
int mg_server_add_timer(mg_server_t *s, int period_ms, int code);

/* Waits for a message or a pulse.
 *   > 0: message received, the value is the rcvid to pass to mg_reply()
 *   = 0: pulse received, *pulse_code / *pulse_value are set
 *   < 0: error */
int mg_receive(mg_server_t *s, void *buf, size_t len, int *pulse_code, int *pulse_value);
int mg_reply(mg_server_t *s, int rcvid, const void *buf, size_t len);
int mg_reply_error(mg_server_t *s, int rcvid, int err);

/* For HAM: the server channel (QNX only, -1 otherwise). */
int mg_server_chid(mg_server_t *s);

/* Client side. Returns a connection id >= 0, or -1. */
int  mg_connect(const char *name);
void mg_disconnect(int coid);
/* Blocking send with a maximum delay (ms). 0 = ok, -1 = error (errno). */
int  mg_send(int coid, const void *sbuf, size_t slen, void *rbuf, size_t rlen, int timeout_ms);

#endif
