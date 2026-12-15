/*
 * MediGuard - "The AI proposes, QNX decides".
 * Deterministic validation of every AI proposal.
 * Pure function (no I/O): unit-tested in tests/.
 */
#ifndef MG_VALIDATOR_H
#define MG_VALIDATOR_H

#include "mg_proto.h"

typedef struct {
    int64_t now_ms;
    int     ctrl_state;          /* MG_CS_* */
    int     monitor_ok, robot_ok;
    int     alert;               /* 0, 1, 2 */
    int64_t alert_change_ms;     /* last change of alert level */
    int64_t stable_ms;           /* how long the patient has been stable */
    float   robot_x, robot_y;
    float   dose_in_window_ml;   /* already given over the sliding window */
    int     proposals_last_s;    /* proposal rate */
    int     hold_needs_human;    /* HOLD set by a human or caused by the AI */
} mg_vctx_t;

/* Returns 1 if accepted, 0 if refused; v->rule and v->reason explain why. */
int mg_validate(const mg_proposal_t *p, const mg_vctx_t *c, mg_verdict_t *v);

const char *mg_prop_cmd_name(int cmd);
int         mg_prop_cmd_parse(const char *s);

/* Does the segment [a,b] cross the forbidden rectangle? */
int mg_segment_hits_zone(float ax, float ay, float bx, float by);

#endif
