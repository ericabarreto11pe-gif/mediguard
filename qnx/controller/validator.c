#include "validator.h"

#include <math.h>
#include <stdio.h>
#include <string.h>

static const char *names[] = { "WAIT", "MOVE", "DISPENSE", "HOLD", "RESUME", "UNKNOWN" };

const char *mg_prop_cmd_name(int cmd)
{
    return (cmd >= 0 && cmd <= MG_P_UNKNOWN) ? names[cmd] : "UNKNOWN";
}

int mg_prop_cmd_parse(const char *s)
{
    for (int i = 0; i < MG_P_UNKNOWN; i++)
        if (!strcmp(s, names[i])) return i;
    return MG_P_UNKNOWN;
}

static int in_zone(float x, float y)
{
    return x >= MG_FZ_XMIN && x <= MG_FZ_XMAX && y >= MG_FZ_YMIN && y <= MG_FZ_YMAX;
}

/* Échantillonnage du segment tous les 2 mm : simple et suffisant ici. */
int mg_segment_hits_zone(float ax, float ay, float bx, float by)
{
    float dx = bx - ax, dy = by - ay;
    float len = sqrtf(dx * dx + dy * dy);
    int steps = (int)(len / 2.0f) + 1;
    for (int i = 0; i <= steps; i++) {
        float t = (float)i / (float)steps;
        if (in_zone(ax + t * dx, ay + t * dy)) return 1;
    }
    return 0;
}

static int verdict(mg_verdict_t *v, int ok, const char *rule, const char *fmt, ...)
    __attribute__((format(printf, 4, 5)));

#include <stdarg.h>
static int verdict(mg_verdict_t *v, int ok, const char *rule, const char *fmt, ...)
{
    v->accepted = ok;
    snprintf(v->rule, sizeof v->rule, "%s", rule);
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(v->reason, sizeof v->reason, fmt, ap);
    va_end(ap);
    return ok;
}

int mg_validate(const mg_proposal_t *p, const mg_vctx_t *c, mg_verdict_t *v)
{
    /* R0 : commande connue et valeurs numériques valides */
    if (p->cmd < 0 || p->cmd >= MG_P_UNKNOWN)
        return verdict(v, 0, "R0", "unknown command");
    if (!isfinite(p->x) || !isfinite(p->y) || !isfinite(p->speed) || !isfinite(p->dose_ml))
        return verdict(v, 0, "R0", "invalid numeric value");

    /* HOLD est toujours accepté : aller vers l'état sûr ne se discute pas. */
    if (p->cmd == MG_P_HOLD)
        return verdict(v, 1, "OK", "safe stop requested");

    /* R8 : débit - une IA qui s'emballe est refusée */
    if (c->proposals_last_s > 5)
        return verdict(v, 0, "R8", "too many proposals (%d/s)", c->proposals_last_s);

    /* R1 : fraîcheur - l'IA doit avoir décidé sur un état récent */
    int64_t age = c->now_ms - p->basis_ms;
    if (p->basis_ms <= 0 || age > MG_STALE_MS || age < -1000)
        return verdict(v, 0, "R1", "stale proposal (state is %lld ms old, max %d)",
                       (long long)age, MG_STALE_MS);
    if (p->cmd != MG_P_WAIT && p->basis_ms < c->alert_change_ms)
        return verdict(v, 0, "R1", "patient state changed since the proposal");

    if (p->cmd == MG_P_WAIT)
        return verdict(v, 1, "OK", "wait (AI heartbeat)");

    /* R2 : capteurs et actionneur disponibles */
    if (!c->monitor_ok)
        return verdict(v, 0, "R2", "patient monitor unavailable");
    if (!c->robot_ok)
        return verdict(v, 0, "R2", "robot unavailable");

    /* R3 : patient en alerte critique -> aucune action */
    if (c->alert >= 2)
        return verdict(v, 0, "R3", "patient in critical alert: only HOLD is allowed");

    /* R5 : reprise */
    if (p->cmd == MG_P_RESUME) {
        if (c->ctrl_state != MG_CS_HOLD)
            return verdict(v, 1, "OK", "already active");
        /* Une IA ne lève jamais un HOLD qu'elle a provoqué ni un arrêt humain. */
        if (c->hold_needs_human && !strcmp(p->source, "ia"))
            return verdict(v, 0, "R5", "HOLD set by a human or caused by the AI: "
                                       "only a human operator can resume");
        if (c->alert != 0 || c->stable_ms < MG_RESUME_STABLE_MS)
            return verdict(v, 0, "R5", "patient stable for only %lld ms (min %d)",
                           (long long)c->stable_ms, MG_RESUME_STABLE_MS);
        return verdict(v, 1, "OK", "resume allowed");
    }

    /* R4 : en HOLD, il faut une reprise validée avant d'agir */
    if (c->ctrl_state != MG_CS_ACTIVE)
        return verdict(v, 0, "R4", "robot in HOLD: a validated RESUME is required");

    if (p->cmd == MG_P_MOVE) {
        /* R6 : enveloppe de mouvement */
        if (p->x < MG_WS_XMIN || p->x > MG_WS_XMAX || p->y < MG_WS_YMIN || p->y > MG_WS_YMAX)
            return verdict(v, 0, "R6", "target (%.0f,%.0f) outside the workspace", p->x, p->y);
        if (in_zone(p->x, p->y))
            return verdict(v, 0, "R6", "target inside the forbidden zone (patient face)");
        if (mg_segment_hits_zone(c->robot_x, c->robot_y, p->x, p->y))
            return verdict(v, 0, "R6", "path crosses the forbidden zone");
        if (p->speed <= 0 || p->speed > MG_SPEED_MAX)
            return verdict(v, 0, "R6", "speed %.0f mm/s over limit (max %.0f)", p->speed, MG_SPEED_MAX);
        return verdict(v, 1, "OK", "safe move");
    }

    if (p->cmd == MG_P_DISPENSE) {
        /* R7 : administration */
        if (c->alert != 0)
            return verdict(v, 0, "R7", "dispensing forbidden: patient in warning");
        if (p->dose_ml <= 0 || p->dose_ml > MG_DOSE_MAX_ML)
            return verdict(v, 0, "R7", "dose %.1f mL over limit (max %.1f per command)",
                           p->dose_ml, MG_DOSE_MAX_ML);
        if (c->dose_in_window_ml + p->dose_ml > MG_DOSE_WINDOW_ML)
            return verdict(v, 0, "R7", "total %.1f mL would exceed %.1f mL / 10 min",
                           c->dose_in_window_ml + p->dose_ml, MG_DOSE_WINDOW_ML);
        float dx = c->robot_x - MG_STATION_X, dy = c->robot_y - MG_STATION_Y;
        if (sqrtf(dx * dx + dy * dy) > MG_STATION_TOL)
            return verdict(v, 0, "R7", "robot is not at the infusion station");
        return verdict(v, 1, "OK", "dispensing within limits");
    }
    return verdict(v, 0, "R0", "unhandled command");
}
