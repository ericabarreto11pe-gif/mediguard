/* Tests unitaires du validateur : « l'IA propose, QNX décide ». */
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
    printf("%s %-48s -> %s [%s] %s\n", ok ? "OK  " : "ECHEC", name,
           v.accepted ? "accepted" : "refused", v.rule, v.reason);
}

int main(void)
{
    mg_vctx_t c = base_ctx();
    expect("mouvement sûr", prop(MG_P_MOVE, 150, 100, 80, 0), c, 1, "OK");
    expect("cible hors espace de travail", prop(MG_P_MOVE, 500, 100, 80, 0), c, 0, "R6");
    expect("cible dans la zone du visage", prop(MG_P_MOVE, 320, 250, 80, 0), c, 0, "R6");
    mg_vctx_t c2 = c; c2.robot_x = 250; c2.robot_y = 280;
    expect("trajectoire qui traverse le visage", prop(MG_P_MOVE, 350, 150, 80, 0), c2, 0, "R6");
    expect("vitesse excessive", prop(MG_P_MOVE, 150, 100, 500, 0), c, 0, "R6");
    expect("valeur NaN", prop(MG_P_MOVE, NAN, 100, 80, 0), c, 0, "R0");
    expect("commande inconnue", prop(MG_P_UNKNOWN, 0, 0, 0, 0), c, 0, "R0");

    mg_proposal_t stale = prop(MG_P_MOVE, 150, 100, 80, 0);
    stale.basis_ms = c.now_ms - MG_STALE_MS - 1;
    expect("proposition périmée", stale, c, 0, "R1");
    mg_vctx_t c3 = c; c3.alert_change_ms = 99800;
    expect("état patient changé depuis", prop(MG_P_MOVE, 150, 100, 80, 0), c3, 0, "R1");

    mg_vctx_t crit = c; crit.alert = 2; crit.stable_ms = 0;
    expect("mouvement pendant alerte critique", prop(MG_P_MOVE, 150, 100, 80, 0), crit, 0, "R3");
    expect("HOLD toujours accepté", prop(MG_P_HOLD, 0, 0, 0, 0), crit, 1, "OK");

    mg_vctx_t hold = c; hold.ctrl_state = MG_CS_HOLD;
    expect("mouvement en HOLD", prop(MG_P_MOVE, 150, 100, 80, 0), hold, 0, "R4");
    hold.stable_ms = 1000;
    expect("reprise trop tôt", prop(MG_P_RESUME, 0, 0, 0, 0), hold, 0, "R5");
    hold.stable_ms = 5000;
    expect("reprise patient stable", prop(MG_P_RESUME, 0, 0, 0, 0), hold, 1, "OK");
    mg_vctx_t hh = hold; hh.hold_needs_human = 1;
    expect("IA reprend après « AI unreliable »", prop(MG_P_RESUME, 0, 0, 0, 0), hh, 0, "R5");
    mg_proposal_t op = prop(MG_P_RESUME, 0, 0, 0, 0); strcpy(op.source, "operator");
    expect("opérateur reprend après « AI unreliable »", op, hh, 1, "OK");

    mg_vctx_t st = c; st.robot_x = MG_STATION_X; st.robot_y = MG_STATION_Y;
    expect("dose correcte au poste", prop(MG_P_DISPENSE, 0, 0, 0, 1.0f), st, 1, "OK");
    expect("dose trop forte", prop(MG_P_DISPENSE, 0, 0, 0, 8.0f), st, 0, "R7");
    expect("dose hors du poste", prop(MG_P_DISPENSE, 0, 0, 0, 1.0f), c, 0, "R7");
    st.dose_in_window_ml = 5.5f;
    expect("cumul sur 10 min dépassé", prop(MG_P_DISPENSE, 0, 0, 0, 1.0f), st, 0, "R7");
    mg_vctx_t warn = st; warn.alert = 1; warn.dose_in_window_ml = 0;
    expect("dose pendant avertissement", prop(MG_P_DISPENSE, 0, 0, 0, 1.0f), warn, 0, "R7");

    mg_vctx_t nomon = c; nomon.monitor_ok = 0;
    expect("moniteur indisponible", prop(MG_P_MOVE, 150, 100, 80, 0), nomon, 0, "R2");
    mg_vctx_t flood = c; flood.proposals_last_s = 9;
    expect("avalanche de propositions", prop(MG_P_MOVE, 150, 100, 80, 0), flood, 0, "R8");
    expect("WAIT = battement", prop(MG_P_WAIT, 0, 0, 0, 0), c, 1, "OK");

    printf("\n%d/%d tests passed\n", total - fails, total);
    return fails ? 1 : 0;
}
