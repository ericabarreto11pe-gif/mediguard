/*
 * MediGuard - couche de messagerie.
 *
 * Sur QNX (MG_QNX) : implémentation native, mince, au-dessus de
 *   name_attach / name_open / MsgSend / MsgReceive / MsgReply,
 *   timers POSIX qui livrent des pulses (timer_create + SIGEV_PULSE),
 *   TimerTimeout pour borner chaque envoi.
 *
 * Ailleurs (simulation Linux/macOS) : émulation par sockets UNIX dans
 *   /tmp/mediguard, avec la même sémantique envoi/réception/réponse
 *   bloquante. La simulation sert à développer sans QNX ; elle ne
 *   prétend à aucune garantie temps réel.
 */
#ifndef MG_IPC_H
#define MG_IPC_H

#include <stddef.h>
#include <stdint.h>

typedef struct mg_server mg_server_t;

/* Crée un serveur nommé (QNX : /dev/name/local/<name>). */
mg_server_t *mg_server_create(const char *name);
void         mg_server_destroy(mg_server_t *s);

/* Ajoute un timer périodique qui livre un pulse <code> au serveur. */
int mg_server_add_timer(mg_server_t *s, int period_ms, int code);

/* Attend un message ou un pulse.
 *   > 0 : message reçu, la valeur est le rcvid à passer à mg_reply()
 *   = 0 : pulse reçu, *pulse_code / *pulse_value renseignés
 *   < 0 : erreur */
int mg_receive(mg_server_t *s, void *buf, size_t len, int *pulse_code, int *pulse_value);
int mg_reply(mg_server_t *s, int rcvid, const void *buf, size_t len);
int mg_reply_error(mg_server_t *s, int rcvid, int err);

/* Pour HAM : canal du serveur (QNX uniquement, -1 sinon). */
int mg_server_chid(mg_server_t *s);

/* Côté client. Renvoie un identifiant de connexion >= 0, ou -1. */
int  mg_connect(const char *name);
void mg_disconnect(int coid);
/* Envoi bloquant avec délai maximal (ms). 0 = ok, -1 = erreur (errno). */
int  mg_send(int coid, const void *sbuf, size_t slen, void *rbuf, size_t rlen, int timeout_ms);

#endif
