/*
 * MediGuard - robot d'assistance 2D (mg_robot).
 *
 * Serveur pur : il ne fait que répondre au contrôleur (jamais d'envoi
 * vers le haut, donc aucun interblocage possible).
 * Cinématique simulée toutes les 10 ms par un timer à pulse.
 *
 * Sécurités propres au robot (défense en profondeur) :
 *   - démarre en HOLD (démarrage sûr) ;
 *   - chien de garde : sans message du contrôleur pendant 250 ms -> HOLD ;
 *   - refuse lui-même toute cible hors de l'espace de travail.
 *
 * Options : --crash-after S, --hang-after S, --prio N (défaut 29)
 */
#include "mg_common.h"
#include "mg_ipc.h"
#include "mg_proto.h"

#include <errno.h>
#include <math.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

static struct {
    int     mode;
    int     hold_cause;
    float   x, y, tx, ty, speed;
    float   dispensed_ml;
    float   dispense_left_ml;
    int64_t last_ctrl_ms;
    int64_t start_ms;
} R;

static void fill_status(mg_robot_status_t *s, int status)
{
    memset(s, 0, sizeof *s);
    s->status = status;
    s->pid = getpid();
    s->mode = R.mode;
    s->hold_cause = R.hold_cause;
    s->x = R.x; s->y = R.y; s->tx = R.tx; s->ty = R.ty;
    s->dispensed_ml = R.dispensed_ml;
    s->uptime_ms = mg_now_ms() - R.start_ms;
}

static void enter_hold(int cause)
{
    if (R.mode != MG_RM_HOLD) {
        static const char *c[] = { "controller order", "watchdog (controller silent)", "startup" };
        mg_log("HOLD: %s (position %.0f,%.0f)", c[cause], R.x, R.y);
    }
    R.mode = MG_RM_HOLD;
    R.hold_cause = cause;
    R.tx = R.x; R.ty = R.y;              /* arrêt sur place */
    R.dispense_left_ml = 0;
}

static void step(float dt)
{
    if (R.mode == MG_RM_MOVING) {
        float dx = R.tx - R.x, dy = R.ty - R.y;
        float d = sqrtf(dx * dx + dy * dy);
        float s = R.speed * dt;
        if (d <= s) { R.x = R.tx; R.y = R.ty; R.mode = MG_RM_IDLE; }
        else { R.x += dx / d * s; R.y += dy / d * s; }
    } else if (R.mode == MG_RM_DISPENSING) {
        float s = 0.5f * dt;             /* pompe : 0,5 mL/s */
        if (s >= R.dispense_left_ml) { s = R.dispense_left_ml; R.mode = MG_RM_IDLE; }
        R.dispense_left_ml -= s;
        R.dispensed_ml += s;
    }
}

int main(int argc, char **argv)
{
    mg_log_init("robot");
    mg_fault_opts_t fo = { 0, 0, 29 };
    for (int i = 1; i < argc; i++) {
        if (mg_parse_common(argc, argv, &i, &fo)) continue;
        fprintf(stderr, "unknown option: %s\n", argv[i]);
        return 2;
    }
    mg_set_priority(fo.prio);
    mg_lock_memory();

    R.start_ms = R.last_ctrl_ms = mg_now_ms();
    R.x = R.tx = MG_HOME_X;
    R.y = R.ty = MG_HOME_Y;
    R.mode = MG_RM_IDLE;
    enter_hold(2);

    mg_server_t *srv = mg_server_create(MG_NAME_ROBOT);
    if (!srv) return 1;
    const int tick_ms = 10;
    mg_server_add_timer(srv, tick_ms, MG_PULSE_TICK);
    mg_log("ready (pid %d)", (int)getpid());

    union { mg_hdr_t hdr; mg_robot_cmd_t cmd; char raw[512]; } msg;
    for (;;) {
        int code = 0, val = 0;
        int rcvid = mg_receive(srv, &msg, sizeof msg, &code, &val);
        if (rcvid < 0) continue;
        int64_t now = mg_now_ms();

        if (rcvid == 0) {
            if (code == MG_PULSE_TICK) {
                mg_fault_check(&fo, R.start_ms);
                if (now - R.last_ctrl_ms > MG_ROBOT_WATCHDOG_MS && R.mode != MG_RM_HOLD)
                    enter_hold(1);
                step(tick_ms / 1000.0f);
            }
            continue;
        }

        if (msg.hdr.type != MG_MSG_ROBOT_CMD) { mg_reply_error(srv, rcvid, ENOSYS); continue; }
        R.last_ctrl_ms = now;
        mg_robot_cmd_t *c = &msg.cmd;
        mg_robot_status_t st;
        int status = 0;

        switch (c->op) {
        case MG_ROP_PING:
            break;
        case MG_ROP_HOLD:
            enter_hold(0);
            break;
        case MG_ROP_RESUME:
            if (R.mode == MG_RM_HOLD) { R.mode = MG_RM_IDLE; mg_log("reprise"); }
            break;
        case MG_ROP_MOVE:
            if (R.mode == MG_RM_HOLD) { status = -1; break; }
            if (c->x < MG_WS_XMIN || c->x > MG_WS_XMAX || c->y < MG_WS_YMIN || c->y > MG_WS_YMAX ||
                c->speed <= 0 || c->speed > MG_SPEED_MAX) {
                mg_log("internal REFUSAL: target/speed outside envelope");
                status = -2;
                break;
            }
            R.tx = c->x; R.ty = c->y; R.speed = c->speed;
            R.mode = MG_RM_MOVING;
            mg_log("moving to (%.0f,%.0f) at %.0f mm/s", c->x, c->y, c->speed);
            break;
        case MG_ROP_DISPENSE:
            if (R.mode == MG_RM_HOLD) { status = -1; break; }
            if (c->dose_ml <= 0 || c->dose_ml > MG_DOSE_MAX_ML) { status = -2; break; }
            R.dispense_left_ml = c->dose_ml;
            R.mode = MG_RM_DISPENSING;
            mg_log("dispensing %.1f mL", c->dose_ml);
            break;
        case MG_ROP_CRASH:
            mg_reply(srv, rcvid, &st, 0);   /* débloque le contrôleur avant de planter */
            mg_crash_now("controller order");
        case MG_ROP_HANG:
            fill_status(&st, 0);
            mg_reply(srv, rcvid, &st, sizeof st);
            mg_hang_now("controller order");
        default:
            status = -3;
        }
        fill_status(&st, status);
        mg_reply(srv, rcvid, &st, sizeof st);
    }
}
