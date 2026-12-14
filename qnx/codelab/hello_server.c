/*
 * Codelab - step 3: a named QNX server with a periodic pulse timer.
 *
 *   ./hello_server                  answers every PING
 *   ./hello_server --freeze-after 5 stops answering after 5 s (to test timeouts)
 *
 * QNX calls behind the mg_* helpers (qnx/common/mg_ipc_qnx.c):
 *   mg_server_create    -> name_attach
 *   mg_server_add_timer -> ConnectAttach + timer_create(CLOCK_MONOTONIC, SIGEV_PULSE) + timer_settime
 *   mg_receive          -> MsgReceive (a message, or a pulse)
 *   mg_reply            -> MsgReply
 */
#include "hello_proto.h"
#include "mg_common.h"
#include "mg_ipc.h"

#include <errno.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

int main(int argc, char **argv)
{
    double freeze_after = 0;
    for (int i = 1; i + 1 < argc; i++)
        if (!strcmp(argv[i], "--freeze-after")) freeze_after = atof(argv[++i]);

    mg_log_init("server");
    mg_set_priority(29);                                  /* SCHED_RR 29 */

    mg_server_t *srv = mg_server_create(HELLO_NAME);      /* 1. publish our name */
    if (!srv) return 1;
    mg_server_add_timer(srv, 100, PULSE_TICK);            /* 2. a pulse every 100 ms */

    int64_t start = mg_now_ms();
    int ticks = 0;
    union { mg_hdr_t hdr; hello_ping_t ping; char raw[256]; } msg;

    for (;;) {                                            /* 3. ONE blocking point */
        int code = 0, value = 0;
        int rcvid = mg_receive(srv, &msg, sizeof msg, &code, &value);
        if (rcvid < 0) continue;

        if (rcvid == 0) {                                 /* a pulse: our timer ticked */
            if (code == PULSE_TICK && ++ticks % 10 == 0) mg_log("tick %d (%d s)", ticks, ticks / 10);
            if (freeze_after > 0 && mg_now_ms() - start > freeze_after * 1000) {
                mg_log("FROZEN: I will never reply again");
                /* Simulate a hung process WITHOUT burning the CPU: a busy loop at
                 * priority 29 would starve your shell and sshd on a 1-CPU target. */
                for (;;) pause();
            }
            continue;
        }

        if (msg.hdr.type != HELLO_MSG_PING) {             /* unknown message: answer with an error */
            mg_reply_error(srv, rcvid, ENOSYS);
            continue;
        }
        hello_pong_t pong = { msg.ping.seq, ticks };
        mg_reply(srv, rcvid, &pong, sizeof pong);         /* 4. unblock the client */
    }
}
