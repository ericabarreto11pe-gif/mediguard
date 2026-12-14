/*
 * MediGuard - « L'IA propose, QNX décide ».
 * Validation déterministe de chaque proposition de l'IA.
 * Fonction pure (sans E/S) : testée unitairement dans tests/.
 */
#ifndef MG_VALIDATOR_H
#define MG_VALIDATOR_H

#include "mg_proto.h"

typedef struct {
    int64_t now_ms;
    int     ctrl_state;          /* MG_CS_* */
    int     monitor_ok, robot_ok;
    int     alert;               /* 0, 1, 2 */
    int64_t alert_change_ms;     /* dernier changement de niveau d'alerte */
    int64_t stable_ms;           /* durée de stabilité du patient */
    float   robot_x, robot_y;
    float   dose_in_window_ml;   /* déjà administré sur la fenêtre glissante */
    int     proposals_last_s;    /* débit de propositions */
    int     hold_needs_human;    /* HOLD posé par un humain ou à cause de l'IA */
} mg_vctx_t;

/* Renvoie 1 si acceptée, 0 si refusée ; v->rule et v->reason expliquent. */
int mg_validate(const mg_proposal_t *p, const mg_vctx_t *c, mg_verdict_t *v);

const char *mg_prop_cmd_name(int cmd);
int         mg_prop_cmd_parse(const char *s);

/* Le segment [a,b] traverse-t-il le rectangle interdit ? */
int mg_segment_hits_zone(float ax, float ay, float bx, float by);

#endif
