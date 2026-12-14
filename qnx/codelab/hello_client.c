/*
 * Codelab - step 4: a client that can never be blocked by a frozen server.
 *
 *   ./hello_client          one PING every 200 ms, 30 ms budget each
 *
 * QNX calls behind the mg_* helpers (qnx/common/mg_ipc_qnx.c):
 *   mg_connect -> name_open
 *   mg_send    -> TimerTimeout(_NTO_TIMEOUT_SEND | _NTO_TIMEOUT_REPLY) + MsgSend
 */
#include "hello_proto.h"
#include "mg_common.h"
#include "mg_ipc.h"

#include <errno.h>
#include <string.h>
#include <unistd.h>

int main(void)
{
    mg_log_init("client");
    mg_set_priority(30);

    int coid;
    while ((coid = mg_connect(HELLO_NAME)) < 0) {         /* 1. find the server by name */
        mg_log("server not found, retrying");
        sleep(1);
    }

    int timeouts = 0;
    for (int seq = 1; ; seq++) {
        hello_ping_t ping;
        memset(&ping, 0, sizeof ping);
        ping.hdr.type = HELLO_MSG_PING;
        ping.hdr.len = sizeof ping;
        ping.seq = seq;
        hello_pong_t pong;

        int64_t t0 = mg_now_ns();
        int rc = mg_send(coid, &ping, sizeof ping, &pong, sizeof pong, 30);   /* 2. 30 ms max */
        int64_t us = (mg_now_ns() - t0) / 1000;

        if (rc == 0) {
            timeouts = 0;
            mg_log("PING %d -> PONG (server ticks %d) in %lld us", seq, pong.ticks, (long long)us);
        } else if (errno == ETIMEDOUT) {
            mg_log("PING %d -> TIMEOUT after %lld us: robot would go to HOLD", seq, (long long)us);
            if (++timeouts == 3) {
                mg_log("3 timeouts in a row: the server is hung -> kill and restart it");
                return 1;
            }
        } else {
            mg_log("PING %d -> error: %s (server gone?)", seq, strerror(errno));
            return 1;
        }
        usleep(200 * 1000);
    }
}
