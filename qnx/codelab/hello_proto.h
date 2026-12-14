/* Codelab - the two messages exchanged by hello_server and hello_client. */
#ifndef HELLO_PROTO_H
#define HELLO_PROTO_H
#include "mg_proto.h"                 /* mg_hdr_t: type, subtype, len */

#define HELLO_NAME     "codelab_robot" /* published as /dev/name/local/codelab_robot */
#define HELLO_MSG_PING 0x2001          /* above the _IO_* range used by the system */
#define PULSE_TICK     1               /* code of our periodic timer pulse */

typedef struct {
    mg_hdr_t hdr;                     /* hdr.type = HELLO_MSG_PING */
    int32_t  seq;
} hello_ping_t;

typedef struct {
    int32_t seq;                      /* echo of the request */
    int32_t ticks;                    /* how many timer pulses the server has received */
} hello_pong_t;
#endif
