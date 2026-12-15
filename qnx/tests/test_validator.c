/* Unit tests of the validator: "the AI proposes, QNX decides". */
#include "validator.h"

#include <math.h>
#include <stdio.h>
#include <string.h>

static int fails, total;

static mg_vctx_t base_ctx(void)
{
    mg_vctx_t c;
    memset(&c, 0, sizeof c);
    c.now_ms = 100000;
    c.ctrl_state = MG_CS_ACTIVE;
    c.monitor_ok = c.robot_ok = 1;
    c.stable_ms = 60000;
    c.robot_x = MG_HOME_X;
    c.robot_y = MG_HOME_Y;
    return c;
}

static mg_proposal_t prop(int cmd, float x, float y, float speed, float dose)
{
    mg_proposal_t p;
    memset(&p, 0, sizeof p);
    p.cmd = cmd; p.x = x; p.y = y; p.speed = speed; p.dose_ml = dose;
    p.basis_ms = 99500;
    strcpy(p.source, "ia");
    return p;
}

static void expect(const char *name, mg_proposal_t p, mg_vctx_t c, int accepted, const char *rule)
{
    mg_verdict_t v;
    mg_validate(&p, &c, &v);
    total++;
    int ok = v.accepted == accepted && (!rule || !strcmp(v.rule, rule));
    if (!ok) fails++;
    printf("%s %-48s -> %s [%s] %s\n", ok ? "OK  " : "FAIL", name,
           v.accepted ? "accepted" : "refused", v.rule, v.reason);
}

int main(void)
{
    mg_vctx_t c = base_ctx();
    expect("safe move", prop(MG_P_MOVE, 150, 100, 80, 0), c, 1, "OK");
    expect("target outside the workspace", prop(MG_P_MOVE, 500, 100, 80, 0), c, 0, "R6");
    expect("target inside the face zone", prop(MG_P_MOVE, 320, 250, 80, 0), c, 0, "R6");
    mg_vctx_t c2 = c; c2.robot_x = 250; c2.robot_y = 280;
    expect("path crossing the face zone", prop(MG_P_MOVE, 350, 150, 80, 0), c2, 0, "R6");
    expect("speed too high", prop(MG_P_MOVE, 150, 100, 500, 0), c, 0, "R6");
    expect("NaN value", prop(MG_P_MOVE, NAN, 100, 80, 0), c, 0, "R0");
    expect("unknown command", prop(MG_P_UNKNOWN, 0, 0, 0, 0), c, 0, "R0");

    mg_proposal_t stale = prop(MG_P_MOVE, 150, 100, 80, 0);
    stale.basis_ms = c.now_ms - MG_STALE_MS - 1;
    expect("stale proposal", stale, c, 0, "R1");
    mg_vctx_t c3 = c; c3.alert_change_ms = 99800;
    expect("patient state changed since", prop(MG_P_MOVE, 150, 100, 80, 0), c3, 0, "R1");

    mg_vctx_t crit = c; crit.alert = 2; crit.stable_ms = 0;
    expect("move during a critical alert", prop(MG_P_MOVE, 150, 100, 80, 0), crit, 0, "R3");
    expect("HOLD always accepted", prop(MG_P_HOLD, 0, 0, 0, 0), crit, 1, "OK");

    mg_vctx_t hold = c; hold.ctrl_state = MG_CS_HOLD;
    expect("move while in HOLD", prop(MG_P_MOVE, 150, 100, 80, 0), hold, 0, "R4");
    hold.stable_ms = 1000;
    expect("resume too early", prop(MG_P_RESUME, 0, 0, 0, 0), hold, 0, "R5");
    hold.stable_ms = 5000;
    expect("resume, patient stable", prop(MG_P_RESUME, 0, 0, 0, 0), hold, 1, "OK");
    mg_vctx_t hh = hold; hh.hold_needs_human = 1;
    expect("AI resumes after \"AI unreliable\"", prop(MG_P_RESUME, 0, 0, 0, 0), hh, 0, "R5");
    mg_proposal_t op = prop(MG_P_RESUME, 0, 0, 0, 0); strcpy(op.source, "operator");
    expect("operator resumes after \"AI unreliable\"", op, hh, 1, "OK");

    mg_vctx_t st = c; st.robot_x = MG_STATION_X; st.robot_y = MG_STATION_Y;
    expect("correct dose at the station", prop(MG_P_DISPENSE, 0, 0, 0, 1.0f), st, 1, "OK");
    expect("dose too high", prop(MG_P_DISPENSE, 0, 0, 0, 8.0f), st, 0, "R7");
    expect("dose away from the station", prop(MG_P_DISPENSE, 0, 0, 0, 1.0f), c, 0, "R7");
    st.dose_in_window_ml = 5.5f;
    expect("10 min total exceeded", prop(MG_P_DISPENSE, 0, 0, 0, 1.0f), st, 0, "R7");
    mg_vctx_t warn = st; warn.alert = 1; warn.dose_in_window_ml = 0;
    expect("dose during a warning", prop(MG_P_DISPENSE, 0, 0, 0, 1.0f), warn, 0, "R7");

    mg_vctx_t nomon = c; nomon.monitor_ok = 0;
    expect("monitor unavailable", prop(MG_P_MOVE, 150, 100, 80, 0), nomon, 0, "R2");
    mg_vctx_t flood = c; flood.proposals_last_s = 9;
    expect("proposal flood", prop(MG_P_MOVE, 150, 100, 80, 0), flood, 0, "R8");
    expect("WAIT = heartbeat", prop(MG_P_WAIT, 0, 0, 0, 0), c, 1, "OK");

    printf("\n%d/%d tests passed\n", total - fails, total);
    return fails ? 1 : 0;
}
