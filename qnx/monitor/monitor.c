/*
 * MediGuard - moniteur patient (mg_monitor).
 *
 * Simule les signes vitaux (FC, SpO2, PA) et les envoie au contrôleur à
 * 20 Hz par MsgSend. Le rythme est donné par un timer QNX qui livre un
 * pulse : pas de sleep(), pas de dérive.
 *
 * Options :
 *   --period MS        période d'échantillonnage (défaut 50)
 *   --desat-at S       déclenche une désaturation après S secondes
 *   --crash-after S    plante après S secondes (injection de panne)
 *   --hang-after S     se fige après S secondes
 *   --prio N           priorité temps réel (défaut 30)
 */
#include "mg_common.h"
#include "mg_ipc.h"
#include "mg_proto.h"

#include <errno.h>
#include <math.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

typedef struct {
    int     active;
    int64_t t0_ms;
} desat_t;

static float noise(float amp) { return amp * ((float)rand() / (float)RAND_MAX * 2.0f - 1.0f); }

/* Profil de désaturation : chute 3 s, plateau 6 s, récupération 4 s. */
static float desat_spo2(desat_t *d, int64_t now)
{
    if (!d->active) return 97.5f;
    float t = (float)(now - d->t0_ms) / 1000.0f;
    if (t < 3.0f) return 97.5f - (97.5f - 84.0f) * t / 3.0f;
    if (t < 9.0f) return 84.0f;
    if (t < 13.0f) return 84.0f + (97.5f - 84.0f) * (t - 9.0f) / 4.0f;
    d->active = 0;
    return 97.5f;
}

int main(int argc, char **argv)
{
    mg_log_init("monitor");
    mg_fault_opts_t fo = { 0, 0, 30 };
    int period_ms = 50;
    double desat_at = -1;

    for (int i = 1; i < argc; i++) {
        if (mg_parse_common(argc, argv, &i, &fo)) continue;
        if (!strcmp(argv[i], "--period") && i + 1 < argc) period_ms = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--desat-at") && i + 1 < argc) desat_at = atof(argv[++i]);
        else { fprintf(stderr, "unknown option: %s\n", argv[i]); return 2; }
    }

    mg_set_priority(fo.prio);
    mg_lock_memory();
    srand((unsigned)getpid());

    /* Le moniteur a son propre canal uniquement pour recevoir son timer. */
    char myname[32];
    snprintf(myname, sizeof myname, "mediguard_mon_%d", (int)getpid());
    mg_server_t *self = mg_server_create(myname);
    if (!self) return 1;
    mg_server_add_timer(self, period_ms, MG_PULSE_TICK);

    int coid = -1;
    int64_t start = mg_now_ms(), last_err_log = 0;
    uint32_t seq = 0;
    desat_t desat = { 0, 0 };
    float hr_drift = 0;

    mg_log("started (pid %d, %d Hz)", (int)getpid(), 1000 / period_ms);

    union { struct { int code; } p; char raw[256]; } buf;
    for (;;) {
        int code = 0, val = 0;
        if (mg_receive(self, &buf, sizeof buf, &code, &val) != 0 || code != MG_PULSE_TICK)
            continue;
        int64_t now = mg_now_ms();
        mg_fault_check(&fo, start);
        if (desat_at >= 0 && now - start >= (int64_t)(desat_at * 1000)) {
            desat.active = 1; desat.t0_ms = now; desat_at = -1;
            mg_log("scenario: desaturation triggered");
        }

        if (coid < 0) {
            coid = mg_connect(MG_NAME_CONTROLLER);
            if (coid < 0) {
                if (now - last_err_log > 2000) { mg_log("controller not found, retrying"); last_err_log = now; }
                continue;
            }
            mg_log("connected to controller");
        }

        mg_vitals_msg_t m;
        memset(&m, 0, sizeof m);
        m.hdr.type = MG_MSG_VITALS;
        m.hdr.len = sizeof m;
        m.pid = getpid();
        m.seq = ++seq;
        float spo2 = desat_spo2(&desat, now);
        hr_drift += noise(0.3f);
        if (hr_drift > 4) hr_drift = 4;
        if (hr_drift < -4) hr_drift = -4;
        /* tachycardie réflexe pendant la désaturation */
        float hr_boost = desat.active ? (97.5f - spo2) * 2.2f : 0.0f;
        m.hr = 74.0f + hr_drift + hr_boost + noise(1.0f);
        m.spo2 = spo2 + noise(0.4f);
        m.sys = 121.0f + noise(2.0f) - (desat.active ? 10.0f : 0.0f);
        m.dia = 79.0f + noise(1.5f);
        m.scenario = desat.active;
        m.t_sample_ns = mg_now_ns();       /* horodatage de la mesure */

        mg_vitals_reply_t r;
        if (mg_send(coid, &m, sizeof m, &r, sizeof r, 100) != 0) {
            if (now - last_err_log > 2000) {
                mg_log("send to controller: %s", strerror(errno));
                last_err_log = now;
            }
            if (errno != ETIMEDOUT) { mg_disconnect(coid); coid = -1; }
            continue;
        }
        switch (r.order) {
        case MG_MON_DESAT:
            if (!desat.active) { desat.active = 1; desat.t0_ms = now; mg_log("order: simulated desaturation"); }
            break;
        case MG_MON_CRASH: mg_crash_now("controller order");
        case MG_MON_HANG:  mg_hang_now("controller order");
        default: break;
        }
    }
}
