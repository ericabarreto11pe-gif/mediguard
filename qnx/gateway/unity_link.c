/*
 * MediGuard - lien Unity de la passerelle (port TCP 9090, NDJSON).
 *
 * Le simulateur Unity 6 se connecte ici (QnxNetworkClient.cs). Une ligne
 * JSON par message, protocole de protocol/PROTOCOL.md (sections 7 et 8).
 *
 * Ce thread tourne à la MÊME priorité basse que la passerelle (10) :
 * Unity ne peut jamais retarder le chemin critique
 * moniteur -> contrôleur -> robot (priorités 20-29).
 *
 * Toutes les 50 ms :
 *   - lit les lignes envoyées par Unity (télémétrie, demandes opérateur) ;
 *   - toutes les 100 ms, lit l'état du VRAI contrôleur QNX (MG_MSG_GET_STATE,
 *     comme /api/state) ;
 *   - envoie à Unity : heartbeat (20 Hz), controller_state (5 Hz + à chaque
 *     changement), patient_vitals (2 Hz), event (journal du contrôleur),
 *     robot_command (HOLD / RESUME / PAUSE / LOAD / MOVE_PATH / RELEASE ...),
 *     alert, mission_update, verdict.
 *
 * Correspondance des états (PROTOCOL.md section 3) :
 *   contrôleur STARTING -> STARTING ; HOLD -> SAFE_HOLD ; ACTIVE -> ACTIVE,
 *   WARNING (obstacle, colis instable, patient en avertissement) ou
 *   RECOVERY (3 s à 30 % après une reprise).
 *   Contrôleur injoignable -> SAFE_HOLD et PLUS DE HEARTBEAT : le chien de
 *   garde de Unity (400 ms) fige le robot de lui-même.
 *
 * Règles décidées ici, côté QNX (PROTOCOL.md section 4) :
 *   C1 (Unity muet > 500 ms), P1..P5 (colis), O1 (obstacle),
 *   OP1 / OP2 (arrêt opérateur / arrêt d'urgence), S1..S6 (reprise),
 *   M2 / M3 / M5 (mission). Les arrêts P2..P5, OP1 et OP2 sont aussi
 *   transmis au contrôleur (MG_INJ_HOLD) : le robot QNX et l'interface web
 *   passent en HOLD. Une reprise passe TOUJOURS par les règles du
 *   contrôleur (MG_INJ_RESUME) quand celui-ci est en HOLD.
 *
 * Un seul client Unity à la fois : une nouvelle connexion remplace l'ancienne.
 */
#include "mg_common.h"
#include "mg_ipc.h"
#include "mg_proto.h"
#include "gw.h"

#include <arpa/inet.h>
#include <errno.h>
#include <ifaddrs.h>
#include <net/if.h>
#include <math.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <poll.h>
#include <pthread.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <unistd.h>

#define U_TICK_MS        50
#define U_POLL_MS       100
#define U_HB_MS          50
#define U_STATE_MS      200
#define U_VITALS_MS     500
#define U_LINK_TIMEOUT  500     /* C1 */
#define U_LINK_HEALTHY 3000     /* S3 */
#define U_RECOVERY_MS  3000
#define U_LINE_MAX    16384

/* seuils colis (PROTOCOL.md section 4) */
#define P_TILT_DEG      12.0
#define P_GRIP_MIN_N    28.0
#define P_SLIP_MM       10.0
#define P_LOST_MS       1000
#define P_FROZEN_MS     1000

static int g_lport, g_uprio;

/* ------------------------------------------------------------------ */
/* État publié pour l'interface web (protégé par g_pub_mu)              */
/* ------------------------------------------------------------------ */
static pthread_mutex_t g_pub_mu = PTHREAD_MUTEX_INITIALIZER;
static struct {
    int   connected;
    char  state[16], rule[12], reason[96];
    char  mode[16], payload[12];
    float x, y;
    char  mission[16], mission_status[16];
} g_pub;

#define WEBQ 8
static struct { char op[20]; char fault[24]; int active; } g_webq[WEBQ];
static int g_webq_n;

/* ------------------------------------------------------------------ */
/* État de la session Unity (utilisé par le seul thread Unity)          */
/* ------------------------------------------------------------------ */
static int     u_fd = -1;
static int     u_coid = -1;
static char    u_in[U_LINE_MAX * 2];
static size_t  u_in_n;
static int64_t u_last_rx, u_link_since;
static int     u_cmd_id = 1, u_alert_id = 1, u_ev_seq = 100000;

static mg_state_reply_t u_st;
static int      u_ctrl_ok;
static uint32_t u_since;
static int      u_first_poll;

/* verrou de sécurité posé par la passerelle (règles Unity) */
static int  u_latched, u_estop;
static char u_rule[12], u_reason[96];

/* état transmis à Unity */
static char    u_state[16] = "STARTING", u_srule[12], u_sreason[96];
static float   u_speed;
static char    u_prev_state[16] = "STARTING";
static char    u_last_key[400];
static int64_t u_recovery_until;
static int64_t u_next_poll, u_next_hb, u_next_state, u_next_vitals;
static char    u_warn_rule[12];

/* colis */
static int     u_have_payload;
static double  p_seq = -1;
static int64_t p_seq_change, p_last_detected;
static int     p_present, p_attached, p_detected, p_on_ground;
static float   p_tilt, p_grip, p_slip;
static int     p_carrying;
static const char *p_status = "NONE", *p_sev = "NORMAL";

/* robot Unity */
static float u_rx, u_ry, u_rspeed;
static int   u_local_wd, u_have_robot;
static char  u_rmode[16] = "OFFLINE";
static int   u_obstacle, u_paused_obstacle;

/* mission de livraison (pilotée par QNX) */
enum { M_NONE, M_LOADING, M_TO_ROOM, M_RELEASING, M_RETURNING };
static int   m_step;
static int   m_seq = 200;
static char  m_id[16], m_status[16] = "", m_room[8] = "204", m_item[48] = "MedicalBox";
static float m_tx = 32.0f, m_ty = 16.5f, m_hx, m_hy;
static int64_t m_created;

static const char *lvl_name(int l)
{
    static const char *n[] = { "INFO", "WARNING", "CRITICAL", "SUCCESS" };
    return (l >= 0 && l <= 3) ? n[l] : "INFO";
}

static int is_held(const char *s)
{
    return !strcmp(s, "SAFE_HOLD") || !strcmp(s, "EMERGENCY_STOP");
}

static int is_locked(const char *s)
{
    return is_held(s) || !strcmp(s, "STARTING");
}

/* ------------------------------------------------------------------ */
/* Envoi vers Unity                                                     */
/* ------------------------------------------------------------------ */
static void u_close(const char *why)
{
    if (u_fd < 0) return;
    close(u_fd);
    u_fd = -1;
    mg_log("Unity disconnected (%s)", why);
    pthread_mutex_lock(&g_pub_mu);
    g_pub.connected = 0;
    pthread_mutex_unlock(&g_pub_mu);
}

/* Human-readable reason for a failed send to Unity (keeps errno details). */
static const char *send_err(void)
{
    static char b[128];
    int e = errno;
    if (e == EPIPE || e == ECONNRESET)
        snprintf(b, sizeof b, "Unity closed the connection (Play stopped?): %s", strerror(e));
    else if (e == EAGAIN || e == EWOULDBLOCK)
        snprintf(b, sizeof b, "Unity stopped reading for 200 ms (editor frozen?)");
    else
        snprintf(b, sizeof b, "send failed: %s", strerror(e));
    return b;
}

static void u_begin(sbuf_t *o, const char *type)
{
    o->n = 0;
    sb_add(o, "{\"v\":1,\"type\":\"%s\",\"src\":\"qnx\",\"t_ms\":%lld", type,
           (long long)(u_ctrl_ok ? u_st.now_ms : mg_now_ms()));
}

static void u_end(sbuf_t *o)
{
    sb_add(o, "}\n");
    if (u_fd >= 0 && send_all(u_fd, o->b, o->n) != 0) u_close(send_err());
}

static sbuf_t u_out;     /* tampon réutilisé (thread Unity seulement) */

static void u_event(int level, const char *src, const char *msg)
{
    u_begin(&u_out, "event");
    sb_add(&u_out, ",\"seq\":%d,\"level\":\"%s\",\"src\":", u_ev_seq++, lvl_name(level));
    sb_str(&u_out, src);
    sb_add(&u_out, ",\"msg\":");
    sb_str(&u_out, msg);
    u_end(&u_out);
    mg_log("[unity] %s", msg);
}

static void u_cmd(const char *command, const char *extra)
{
    u_begin(&u_out, "robot_command");
    sb_add(&u_out, ",\"id\":%d,\"command\":\"%s\"%s", u_cmd_id++, command, extra ? extra : "");
    u_end(&u_out);
}

static void u_alert(const char *sev, const char *code, const char *title, const char *msg)
{
    u_begin(&u_out, "alert");
    sb_add(&u_out, ",\"alert_id\":\"AL-%d\",\"severity\":\"%s\",\"code\":", u_alert_id++, sev);
    sb_str(&u_out, code);
    sb_add(&u_out, ",\"title\":");
    sb_str(&u_out, title);
    sb_add(&u_out, ",\"message\":");
    sb_str(&u_out, msg);
    sb_add(&u_out, ",\"active\":true,\"acked\":false,\"mission_id\":");
    sb_str(&u_out, m_step ? m_id : "");
    u_end(&u_out);
}

static void u_verdict(int id, const char *request, int ok, const char *rule, const char *reason,
                      const char *mission_id)
{
    u_begin(&u_out, "verdict");
    sb_add(&u_out, ",\"id\":%d,\"request\":", id);
    sb_str(&u_out, request);
    sb_add(&u_out, ",\"accepted\":%s,\"rule\":", ok ? "true" : "false");
    sb_str(&u_out, rule);
    sb_add(&u_out, ",\"reason\":");
    sb_str(&u_out, reason);
    if (mission_id) { sb_add(&u_out, ",\"mission_id\":"); sb_str(&u_out, mission_id); }
    u_end(&u_out);
    char m[200];
    snprintf(m, sizeof m, "%s %s [%s] %s", request, ok ? "accepted" : "refused", rule, reason);
    u_event(ok ? 3 : 1, "qnx", m);
}

static void u_mission(const char *status)
{
    snprintf(m_status, sizeof m_status, "%s", status);
    u_begin(&u_out, "mission_update");
    sb_add(&u_out, ",\"mission\":{\"mission_id\":");
    sb_str(&u_out, m_id);
    sb_add(&u_out, ",\"patient_id\":\"P-1004\",\"patient_name\":\"Patient chambre %s\",\"room\":", m_room);
    sb_str(&u_out, m_room);
    sb_add(&u_out, ",\"item\":");
    sb_str(&u_out, m_item);
    sb_add(&u_out, ",\"priority\":\"URGENT\",\"requested_by\":\"QNX\",\"notes\":\"\",\"status\":\"%s\","
                   "\"created_ms\":%lld,\"updated_ms\":%lld}",
           status, (long long)m_created, (long long)(u_ctrl_ok ? u_st.now_ms : mg_now_ms()));
    u_end(&u_out);
    char m[96];
    snprintf(m, sizeof m, "mission %s: %s", m_id, status);
    u_event(0, "mission", m);
}

static void u_path(float x, float y, const char *purpose)
{
    char extra[160];
    snprintf(extra, sizeof extra, ",\"path\":[[%.2f,%.2f]],\"purpose\":\"%s\"", x, y, purpose);
    u_cmd("MOVE_PATH", extra);
}

/* ------------------------------------------------------------------ */
/* Contrôleur                                                           */
/* ------------------------------------------------------------------ */
static void ctrl_poll(void)
{
    mg_get_state_msg_t m;
    memset(&m, 0, sizeof m);
    m.hdr.type = MG_MSG_GET_STATE;
    m.hdr.len = sizeof m;
    m.since_seq = u_since;
    if (ctrl_send_on(&u_coid, &m, sizeof m, &u_st, sizeof u_st) != 0) {
        if (u_ctrl_ok) u_event(2, "qnx", "QNX controller unreachable");
        u_ctrl_ok = 0;
        return;
    }
    u_st.hold_reason[sizeof u_st.hold_reason - 1] = 0;
    if (!u_ctrl_ok && !u_first_poll) u_event(3, "qnx", "QNX controller reachable again");
    u_ctrl_ok = 1;
    if (u_st.last_seq < u_since) u_since = 0;      /* contrôleur relancé */
    if (u_first_poll) {                             /* pas d'historique au branchement */
        u_first_poll = 0;
        u_since = u_st.last_seq;
        return;
    }
    for (int i = 0; i < u_st.n_events; i++) {
        mg_event_t *e = &u_st.events[i];
        if (e->seq <= u_since) continue;
        e->msg[MG_EV_MSG_LEN - 1] = 0;
        e->src[sizeof e->src - 1] = 0;
        u_begin(&u_out, "event");
        sb_add(&u_out, ",\"seq\":%u,\"level\":\"%s\",\"src\":", e->seq, lvl_name(e->level));
        sb_str(&u_out, e->src);
        sb_add(&u_out, ",\"msg\":");
        sb_str(&u_out, e->msg);
        u_end(&u_out);
    }
    u_since = u_st.last_seq;
}

static int ctrl_inject(int op, mg_verdict_t *v)
{
    mg_inject_msg_t m;
    memset(&m, 0, sizeof m);
    m.hdr.type = MG_MSG_INJECT;
    m.hdr.len = sizeof m;
    m.op = op;
    memset(v, 0, sizeof *v);
    if (ctrl_send_on(&u_coid, &m, sizeof m, v, sizeof *v) != 0) return -1;
    v->rule[sizeof v->rule - 1] = 0;
    v->reason[sizeof v->reason - 1] = 0;
    return 0;
}

/* Pose le verrou de la passerelle (premier motif conservé) et, si demandé,
 * met aussi le vrai contrôleur en HOLD. */
static void latch(const char *rule, const char *reason, int estop, int tell_ctrl)
{
    if (estop && !u_estop) {
        u_estop = 1;
        snprintf(u_rule, sizeof u_rule, "%s", rule);
        snprintf(u_reason, sizeof u_reason, "%s", reason);
    } else if (!u_latched && !u_estop) {
        snprintf(u_rule, sizeof u_rule, "%s", rule);
        snprintf(u_reason, sizeof u_reason, "%s", reason);
    }
    u_latched = 1;
    if (tell_ctrl && u_ctrl_ok && u_st.ctrl_state == MG_CS_ACTIVE) {
        mg_verdict_t v;
        ctrl_inject(MG_INJ_HOLD, &v);
    }
}

/* ------------------------------------------------------------------ */
/* Règles colis (P1..P5) et lien (C1)                                   */
/* ------------------------------------------------------------------ */
static int set_payload(const char *st, const char *sev)
{
    if (!strcmp(st, p_status)) return 0;
    p_status = st;
    p_sev = sev;
    char m[48];
    snprintf(m, sizeof m, "payload %s", st);
    u_event(!strcmp(sev, "CRITICAL") ? 2 : !strcmp(sev, "WARNING") ? 1 : 0, "payload", m);
    return 1;
}

/* Colis en danger alors que le robot est DÉJÀ arrêté (arrêt opérateur, perte
 * de lien...) : transitions() n'émet une alerte qu'au passage vers l'arrêt,
 * donc on signale ici la nouvelle cause, une seule fois par changement. */
static void payload_alert(int changed, const char *rule, const char *reason)
{
    if (changed && is_locked(u_state)) {
        u_alert("CRITICAL", rule, "SAFE_HOLD", reason);
        char m[160];
        snprintf(m, sizeof m, "SAFE_HOLD [%s] %s (robot already stopped)", rule, reason);
        u_event(2, "qnx", m);
    }
}

static void classify_payload(int64_t now)
{
    if (!u_have_payload) return;
    if (!p_present) p_carrying = 0;
    if (!p_carrying) { set_payload("NONE", "NORMAL"); return; }

    if (now - p_seq_change > P_FROZEN_MS)
        latch("P5", "Payload sensor frozen: unknown = dangerous", 0, 1);
    else if (!p_attached && p_on_ground) {
        payload_alert(set_payload("DROPPED", "CRITICAL"), "P3", "Payload dropped: human intervention required");
        latch("P3", "Payload dropped: human intervention required", 0, 1);
    } else if (!p_attached || now - p_last_detected > P_LOST_MS) {
        payload_alert(set_payload("LOST", "CRITICAL"), "P4", "Payload lost during the mission");
        latch("P4", "Payload lost during the mission", 0, 1);
    } else if (p_slip > P_SLIP_MM) {
        char r[96];
        snprintf(r, sizeof r, "Payload slipping (%.0f mm): stopping before it falls", p_slip);
        payload_alert(set_payload("SLIPPING", "CRITICAL"), "P2", r);
        latch("P2", r, 0, 1);
    } else if (p_tilt > P_TILT_DEG || p_grip < P_GRIP_MIN_N)
        set_payload("UNSTABLE", "WARNING");
    else
        set_payload("SECURED", "NORMAL");
}

/* ------------------------------------------------------------------ */
/* État envoyé à Unity                                                  */
/* ------------------------------------------------------------------ */
static void compute_state(int64_t now)
{
    const char *st, *rule = "", *reason = "";
    float speed = 0;
    if (!u_ctrl_ok) { st = "SAFE_HOLD"; rule = "C0"; reason = "QNX controller unreachable"; }
    else if (u_estop) { st = "EMERGENCY_STOP"; rule = u_rule; reason = u_reason; }
    else if (u_latched) { st = "SAFE_HOLD"; rule = u_rule; reason = u_reason; }
    else if (u_st.ctrl_state == MG_CS_STARTING) { st = "STARTING"; reason = "QNX controller starting"; }
    else if (u_st.ctrl_state == MG_CS_HOLD) { st = "SAFE_HOLD"; rule = "QNX"; reason = u_st.hold_reason; }
    else if (now < u_recovery_until) { st = "RECOVERY"; rule = "S1-S6"; reason = "Controlled recovery at 30 %"; speed = 0.3f; }
    else if (u_obstacle) { st = "WARNING"; rule = "O1"; reason = "Obstacle reported: robot paused"; }
    else if (!strcmp(p_status, "UNSTABLE")) { st = "WARNING"; rule = "P1"; reason = "Unstable payload: speed limited to 40 %"; speed = 0.4f; }
    else if (u_st.alert == 1) { st = "WARNING"; rule = "PT0"; reason = "Patient in warning: speed limited to 60 %"; speed = 0.6f; }
    else { st = "ACTIVE"; speed = 1.0f; }
    snprintf(u_state, sizeof u_state, "%s", st);
    snprintf(u_srule, sizeof u_srule, "%s", rule);
    snprintf(u_sreason, sizeof u_sreason, "%s", reason);
    u_speed = speed;
}

static void emit_state(void)
{
    u_begin(&u_out, "controller_state");
    sb_add(&u_out, ",\"ctrl_state\":\"%s\",\"hold_reason\":", u_state);
    sb_str(&u_out, u_sreason);
    sb_add(&u_out, ",\"hold_rule\":");
    sb_str(&u_out, u_srule);
    sb_add(&u_out, ",\"speed_limit\":%.2f,\"payload_status\":\"%s\",\"payload_severity\":\"%s\","
                   "\"active_mission_id\":",
           u_speed, p_status, p_sev);
    sb_str(&u_out, m_step ? m_id : "");
    sb_add(&u_out, ",\"qnx_state\":\"%s\"",
           !u_ctrl_ok ? "OFFLINE" : u_st.ctrl_state == MG_CS_ACTIVE ? "ACTIVE"
                                  : u_st.ctrl_state == MG_CS_HOLD ? "HOLD" : "STARTING");
    u_end(&u_out);
}

static void emit_vitals(void)
{
    if (!u_ctrl_ok) return;
    u_begin(&u_out, "patient_vitals");
    sb_add(&u_out, ",\"hr\":%.1f,\"spo2\":%.1f,\"sys\":%.0f,\"dia\":%.0f,\"temp_c\":36.8,\"alert\":%d,"
                   "\"ok\":%s,\"age_ms\":%lld,\"stable_ms\":%lld",
           u_st.hr, u_st.spo2, u_st.sys, u_st.dia, u_st.alert, u_st.monitor_ok ? "true" : "false",
           (long long)u_st.vitals_age_ms, (long long)u_st.stable_ms);
    u_end(&u_out);
}

/* Applique les transitions : HOLD / RESUME / PAUSE vers Unity. */
static void transitions(int64_t now)
{
    compute_state(now);
    int was_locked = is_locked(u_prev_state), locked = is_locked(u_state);

    if (!was_locked && locked) {
        u_cmd("HOLD", NULL);
        u_alert("CRITICAL", u_srule, u_state, u_sreason);
        char m[160];
        snprintf(m, sizeof m, "%s [%s] %s", u_state, u_srule, u_sreason);
        u_event(2, "qnx", m);
        u_warn_rule[0] = 0;
    } else if (was_locked && !locked) {
        if (is_held(u_prev_state) && u_recovery_until < now) {
            u_recovery_until = now + U_RECOVERY_MS;      /* reprise lente 3 s */
            compute_state(now);
        }
        emit_state();
        u_cmd("RESUME", NULL);
        u_paused_obstacle = 0;
        u_event(3, "qnx", "Unity robot allowed to resume (RESUME)");
    }

    if (!locked) {
        /* O1 : pause tant que l'obstacle est présent */
        if (u_obstacle && !u_paused_obstacle) { u_paused_obstacle = 1; u_cmd("PAUSE", NULL); }
        else if (!u_obstacle && u_paused_obstacle) { u_paused_obstacle = 0; u_cmd("RESUME", NULL); }
        if (!strcmp(u_state, "WARNING") && strcmp(u_warn_rule, u_srule)) {
            snprintf(u_warn_rule, sizeof u_warn_rule, "%s", u_srule);
            u_alert("WARNING", u_srule, "WARNING", u_sreason);
        } else if (strcmp(u_state, "WARNING")) {
            u_warn_rule[0] = 0;
        }
    }
    snprintf(u_prev_state, sizeof u_prev_state, "%s", u_state);
}

/* ------------------------------------------------------------------ */
/* Mission                                                              */
/* ------------------------------------------------------------------ */
static void mission_create(int id, const char *request, const char *body)
{
    int64_t now = mg_now_ms();
    int link_ok = u_fd >= 0 && u_last_rx && now - u_last_rx <= U_LINK_TIMEOUT;
    if (!u_ctrl_ok || strcmp(u_state, "ACTIVE")) {
        char r[120];
        snprintf(r, sizeof r, "Controller is %s: mission refused", u_ctrl_ok ? u_state : "unreachable");
        u_verdict(id, request, 0, "M2", r, NULL);
        return;
    }
    if (m_step != M_NONE) {
        char r[96];
        snprintf(r, sizeof r, "Robot already busy with %s", m_id);
        u_verdict(id, request, 0, "M3", r, NULL);
        return;
    }
    if (!link_ok || !u_have_robot) { u_verdict(id, request, 0, "M5", "Unity link not ready", NULL); return; }

    m_tx = 32.0f; m_ty = 16.5f;
    if (body && json_find(body, "target_x")) {
        m_tx = (float)json_num(body, "target_x", m_tx);
        m_ty = (float)json_num(body, "target_y", m_ty);
    }
    m_hx = u_rx; m_hy = u_ry;
    if (body && json_find(body, "home_x")) {
        m_hx = (float)json_num(body, "home_x", m_hx);
        m_hy = (float)json_num(body, "home_y", m_hy);
    }
    char room[8] = "", item[48] = "";
    if (body) { json_str(body, "room", room, sizeof room); json_str(body, "item", item, sizeof item); }
    snprintf(m_room, sizeof m_room, "%s", room[0] ? room : "204");
    snprintf(m_item, sizeof m_item, "%s", item[0] ? item : "MedicalBox");
    snprintf(m_id, sizeof m_id, "MSN-%d", ++m_seq);
    m_created = u_st.now_ms;
    char r[160];
    snprintf(r, sizeof r, "%s accepted: %s to room %s (%.1f, %.1f)", m_id, m_item, m_room, m_tx, m_ty);
    u_verdict(id, request, 1, "M1-M5", r, m_id);
    u_mission("VALIDATED");
    m_step = M_LOADING;
    u_mission("LOADING");
    u_cmd("LOAD", NULL);
}

static void on_action_done(const char *a)
{
    switch (m_step) {
    case M_LOADING:
        if (!strcmp(a, "LOAD")) { m_step = M_TO_ROOM; u_mission("IN_TRANSIT"); u_path(m_tx, m_ty, "DELIVERY"); }
        break;
    case M_TO_ROOM:
        if (!strcmp(a, "ARRIVED")) { m_step = M_RELEASING; u_mission("ARRIVED"); u_cmd("RELEASE", NULL); }
        break;
    case M_RELEASING:
        if (!strcmp(a, "RELEASE")) { m_step = M_RETURNING; u_mission("DELIVERED"); u_path(m_hx, m_hy, "RETURN"); }
        break;
    case M_RETURNING:
        if (!strcmp(a, "ARRIVED_HOME")) { m_step = M_NONE; u_mission("COMPLETED"); }
        break;
    }
}

/* ------------------------------------------------------------------ */
/* Demandes opérateur                                                   */
/* ------------------------------------------------------------------ */
static void recovery_request(int id, const char *request, const char *decision_in, int confirmed,
                             const char *oper)
{
    int64_t now = mg_now_ms();
    int abort_ret = !strcmp(decision_in, "ABORT_RETURN");

    if (!u_ctrl_ok) { u_verdict(id, request, 0, "C0", "QNX controller unreachable", NULL); return; }

    if (!is_held(u_state)) {
        if (!strcmp(u_state, "STARTING")) {
            u_verdict(id, request, 0, "M2", "QNX controller starting", NULL);
            return;
        }
        /* QNX ne bloque pas : Unity s'est figé seul (courte coupure). */
        char r[120];
        snprintf(r, sizeof r, "Controller %s: RESUME sent to release the robot local freeze", u_state);
        u_verdict(id, request, 1, "S0", r, NULL);
        u_cmd("RESUME", NULL);
        return;
    }

    /* S2 : aucune panne active */
    if (u_have_payload && p_carrying && now - p_seq_change > P_FROZEN_MS) {
        u_verdict(id, request, 0, "S2", "Active fault: payload sensor frozen", NULL);
        return;
    }
    if (u_obstacle) { u_verdict(id, request, 0, "S2", "Active fault: obstacle still reported", NULL); return; }
    /* S3 : lien Unity sain depuis 3 s */
    if (u_fd < 0 || !u_last_rx || now - u_last_rx > U_LINK_TIMEOUT || now - u_link_since < U_LINK_HEALTHY) {
        u_verdict(id, request, 0, "S3", "Unity link must be healthy for 3 s", NULL);
        return;
    }
    /* S4 : robot à l'arrêt */
    if (u_rspeed > 0.05f) { u_verdict(id, request, 0, "S4", "Robot is not stopped", NULL); return; }
    /* S5 : colis sécurisé, ou abandon avec retour */
    int payload_ok = !p_carrying || !strcmp(p_status, "SECURED") || !strcmp(p_status, "UNSTABLE");
    if (!payload_ok && !abort_ret) {
        char r[120];
        snprintf(r, sizeof r, "Payload %s: re-secure it (key G) or abort (key B)", p_status);
        u_verdict(id, request, 0, "S5", r, NULL);
        return;
    }
    /* S6 : opérateur nommé, liste confirmée (S1 : la demande confirmée vaut acquittement) */
    if (!confirmed || !oper[0]) {
        u_verdict(id, request, 0, "S6", "Operator name and confirmation required", NULL);
        return;
    }
    /* Le contrôleur QNX applique ses propres règles de reprise. */
    if (u_st.ctrl_state == MG_CS_HOLD) {
        mg_verdict_t v;
        if (ctrl_inject(MG_INJ_RESUME, &v) != 0) {
            u_verdict(id, request, 0, "C0", "QNX controller unreachable", NULL);
            return;
        }
        if (!v.accepted) {
            char r[160];
            snprintf(r, sizeof r, "Refused by the QNX controller: %s", v.reason);
            u_verdict(id, request, 0, v.rule[0] ? v.rule : "QNX", r, NULL);
            return;
        }
        u_st.ctrl_state = MG_CS_ACTIVE;   /* confirmé au prochain GET_STATE */
    }

    u_latched = u_estop = 0;
    u_rule[0] = u_reason[0] = 0;
    u_recovery_until = now + U_RECOVERY_MS;
    u_verdict(id, request, 1, "S1-S6",
              abort_ret ? "Recovery: abort mission and return" : "Recovery: resume mission at reduced speed",
              NULL);

    if (abort_ret) {
        if (!payload_ok) { u_cmd("CLEAR_PAYLOAD", NULL); p_carrying = 0; }
        if (m_step != M_NONE) u_mission("ABORTED");
        m_step = M_RETURNING;
        if (!m_id[0]) snprintf(m_id, sizeof m_id, "MSN-%d", ++m_seq);
        u_path(m_hx || m_hy ? m_hx : u_rx, m_hx || m_hy ? m_hy : u_ry, "RETURN");
    }
    transitions(now);    /* envoie controller_state RECOVERY puis RESUME */
}

static void resecure(void)
{
    if (!p_carrying) { u_event(0, "qnx", "re-secure ignored: no payload carried"); return; }
    u_cmd("REGRIP", NULL);
    u_event(0, "qnx", "staff re-secured the payload (REGRIP)");
}

/* ------------------------------------------------------------------ */
/* Lignes reçues de Unity                                               */
/* ------------------------------------------------------------------ */
static int jbool(const char *js, const char *key)
{
    const char *p = json_find(js, key);
    return p && !strncmp(p, "true", 4);
}

static void fault_request(int id, const char *type, const char *js);

static void handle_line(const char *js)
{
    int64_t now = mg_now_ms();
    if (!u_last_rx || now - u_last_rx > U_LINK_TIMEOUT) u_link_since = now;
    u_last_rx = now;

    char type[32], oper[48];
    json_str(js, "type", type, sizeof type);
    json_str(js, "operator", oper, sizeof oper);
    int id = (int)json_num(js, "id", -1);

    if (!strcmp(type, "heartbeat") || !strcmp(type, "ack")) {
        return;
    } else if (!strcmp(type, "hello")) {
        int restarted = jbool(js, "restarted");
        u_event(restarted ? 1 : 0, "unity", restarted ? "Unity simulator restarted" : "Unity simulator connected");
        /* Nouvelle session Unity sans mission : on oublie une ancienne perte de lien. */
        if (!restarted && u_latched && !u_estop && !strcmp(u_rule, "C1") && m_step == M_NONE) {
            u_latched = 0;
            u_rule[0] = u_reason[0] = 0;
        }
    } else if (!strcmp(type, "robot_telemetry")) {
        u_have_robot = 1;
        u_rx = (float)json_num(js, "x", u_rx);
        u_ry = (float)json_num(js, "y", u_ry);
        u_rspeed = (float)fabs(json_num(js, "speed_mps", 0));
        u_local_wd = jbool(js, "local_watchdog");
        json_str(js, "mode", u_rmode, sizeof u_rmode);
        char a[24];
        json_str(js, "last_action_done", a, sizeof a);
        if (a[0]) on_action_done(a);
    } else if (!strcmp(type, "payload_telemetry")) {
        double seq = json_num(js, "sensor_seq", -1);
        if (!u_have_payload || seq != p_seq) { p_seq = seq; p_seq_change = now; }
        u_have_payload = 1;
        p_present = jbool(js, "present");
        p_attached = jbool(js, "attached");
        p_detected = jbool(js, "detected");
        p_on_ground = jbool(js, "on_ground");
        p_tilt = (float)json_num(js, "tilt_deg", 0);
        p_grip = (float)json_num(js, "grip_force_n", 100);
        p_slip = (float)json_num(js, "slip_mm", 0);
        if (p_detected) p_last_detected = now;
        if (p_attached) p_carrying = 1;
    } else if (!strcmp(type, "obstacle")) {
        u_obstacle = jbool(js, "present");
    } else if (!strcmp(type, "emergency_stop")) {
        char r[96];
        snprintf(r, sizeof r, "Emergency stop by %s", oper[0] ? oper : "the operator");
        latch("OP2", r, 1, 1);
        transitions(now);
        u_verdict(id, type, 1, "OP2", "Emergency stop applied", NULL);
    } else if (!strcmp(type, "operator_hold")) {
        char r[96];
        snprintf(r, sizeof r, "Operator stop by %s", oper[0] ? oper : "the operator");
        latch("OP1", r, 0, 1);
        transitions(now);
        u_verdict(id, type, 1, "OP1", "Stop applied", NULL);
    } else if (!strcmp(type, "recovery_request")) {
        char dec[24];
        json_str(js, "decision", dec, sizeof dec);
        for (char *c = dec; *c; c++) if (*c >= 'a' && *c <= 'z') *c -= 32;
        recovery_request(id, type, dec[0] ? dec : "RESUME", jbool(js, "confirmed"), oper);
    } else if (!strcmp(type, "mission_create")) {
        mission_create(id, type, js);
    } else if (!strcmp(type, "recovery_action")) {
        resecure();
        u_verdict(id, type, 1, "OK", "Payload re-secure requested", NULL);
    } else if (!strcmp(type, "safety_event")) {
        /* Contrôle d'identité raté côté robot (bracelet, étiquette) : QNX décide l'arrêt.
         * I1 : mauvais patient ; I2 : mauvais médicament / boîte introuvable. */
        char code[24], detail[96], r[160];
        json_str(js, "code", code, sizeof code);
        json_str(js, "detail", detail, sizeof detail);
        const char *rule = !strcmp(code, "WRONG_PATIENT") ? "I1"
                         : !strcmp(code, "VERIFY_FAILED") || !strcmp(code, "BOX_NOT_FOUND") ? "I2" : NULL;
        if (!rule) {
            u_verdict(id, type, 0, "R0", "Unknown safety event", NULL);
        } else {
            snprintf(r, sizeof r, "%s: %s", !strcmp(rule, "I1") ? "Wrong patient, handover refused"
                                                               : "Medication check failed", detail);
            int was_locked = is_locked(u_state);
            latch(rule, r, 0, 1);
            transitions(now);
            if (was_locked) u_alert("CRITICAL", rule, "SAFE_HOLD", r);   /* déjà arrêté : alerter quand même */
            u_verdict(id, type, 1, rule, "SAFE_HOLD applied", NULL);
        }
    } else if (!strcmp(type, "fault_inject") || !strcmp(type, "fault_clear")) {
        fault_request(id, type, js);
    } else if (type[0] && id >= 0) {
        u_verdict(id, type, 0, "R0", "Unknown message type", NULL);
    }
}

static void read_unity(void)
{
    for (;;) {
        if (u_in_n >= sizeof u_in - 1) { u_close("line too long"); u_in_n = 0; return; }
        ssize_t k = recv(u_fd, u_in + u_in_n, sizeof u_in - 1 - u_in_n, MSG_DONTWAIT);
        if (k == 0) { u_close("closed by Unity: Play stopped or Unity closed"); return; }
        if (k < 0) {
            if (errno == EAGAIN || errno == EWOULDBLOCK || errno == EINTR) break;
            u_close(strerror(errno));
            return;
        }
        u_in_n += (size_t)k;
    }
    u_in[u_in_n] = 0;
    char *start = u_in, *nl;
    while ((nl = memchr(start, '\n', u_in_n - (size_t)(start - u_in))) != NULL) {
        *nl = 0;
        if (nl > start && nl[-1] == '\r') nl[-1] = 0;
        if (*start) handle_line(start);
        if (u_fd < 0) { u_in_n = 0; return; }
        start = nl + 1;
    }
    size_t rest = u_in_n - (size_t)(start - u_in);
    memmove(u_in, start, rest);
    u_in_n = rest;
}

/* ------------------------------------------------------------------ */
/* Pannes de laboratoire (PROTOCOL.md : fault_inject / fault_clear)    */
/* ------------------------------------------------------------------ */
static const char *const LAB_FAULTS[] = {
    "PACKAGE_UNSTABLE", "PACKAGE_DROP", "PACKAGE_LOST", "SENSOR_FREEZE", "OBSTACLE", "UNITY_CRASH"
};
#define N_LAB_FAULTS (int)(sizeof LAB_FAULTS / sizeof LAB_FAULTS[0])
static int u_fault_on[N_LAB_FAULTS];

static int lab_fault_index(const char *f)
{
    for (int i = 0; i < N_LAB_FAULTS; i++) if (!strcmp(f, LAB_FAULTS[i])) return i;
    return -1;
}

/* Ordonne à Unity de rendre la panne physique ; QNX la voit ensuite dans la
 * télémétrie et applique ses règles (P1..P5, O1). */
static void fault_apply(const char *fault, int active)
{
    int k = lab_fault_index(fault);
    if (k >= 0) u_fault_on[k] = active;
    u_begin(&u_out, "fault_apply");
    sb_add(&u_out, ",\"fault\":");
    sb_str(&u_out, fault);
    sb_add(&u_out, ",\"active\":%s", active ? "true" : "false");
    u_end(&u_out);
    char m[64];
    snprintf(m, sizeof m, "Unity fault %s %s", fault, active ? "on" : "off");
    u_event(1, "panne", m);
}

/* Demande venue du jumeau Unity (barre FAULT INJECTION). */
static void fault_request(int id, const char *type, const char *js)
{
    char f[24];
    json_str(js, "fault", f, sizeof f);
    if (!strcmp(type, "fault_inject")) {
        if (!strcmp(f, "COMM_LOSS") || !strcmp(f, "NETWORK_DELAY")) {
            /* Panne réseau : appliquée par Unity lui-même, QNX la journalise. */
            u_verdict(id, type, 1, "LAB", "Network fault logged", NULL);
            char m[64];
            snprintf(m, sizeof m, "Unity fault %s on", f);
            u_event(1, "panne", m);
        } else if (lab_fault_index(f) < 0) {
            u_verdict(id, type, 0, "R0", "Unknown fault", NULL);
        } else {
            u_verdict(id, type, 1, "LAB", "Fault injected", NULL);
            fault_apply(f, 1);
        }
    } else {                                    /* fault_clear */
        int all = !f[0] || !strcmp(f, "ALL");
        if (!all && lab_fault_index(f) < 0) { u_verdict(id, type, 0, "R0", "Unknown fault", NULL); return; }
        u_verdict(id, type, 1, "LAB", "Fault cleared", NULL);
        for (int k = 0; k < N_LAB_FAULTS; k++)
            if (u_fault_on[k] && (all || !strcmp(f, LAB_FAULTS[k]))) fault_apply(LAB_FAULTS[k], 0);
    }
}

/* ------------------------------------------------------------------ */
/* Demandes de l'interface web (POST /api/unity)                        */
/* ------------------------------------------------------------------ */
static void process_web(void)
{
    char op[WEBQ][20], fault[WEBQ][24];
    int act[WEBQ], n;
    pthread_mutex_lock(&g_pub_mu);
    n = g_webq_n;
    for (int i = 0; i < n; i++) {
        memcpy(op[i], g_webq[i].op, sizeof op[i]);
        memcpy(fault[i], g_webq[i].fault, sizeof fault[i]);
        act[i] = g_webq[i].active;
    }
    g_webq_n = 0;
    pthread_mutex_unlock(&g_pub_mu);

    for (int i = 0; i < n; i++) {
        if (u_fd < 0) { mg_log("[unity] web request %s ignored: Unity not connected", op[i]); continue; }
        if (!strcmp(op[i], "MISSION")) mission_create(-1, "mission_create", NULL);
        else if (!strcmp(op[i], "RESECURE")) resecure();
        else if (!strcmp(op[i], "RESUME")) recovery_request(-1, "recovery_request", "RESUME", 1, "web");
        else if (!strcmp(op[i], "ABORT_RETURN")) recovery_request(-1, "recovery_request", "ABORT_RETURN", 1, "web");
        else if (!strcmp(op[i], "HOLD")) { latch("OP1", "Operator stop (web UI)", 0, 1); transitions(mg_now_ms()); }
        else if (!strcmp(op[i], "FAULT")) fault_apply(fault[i], act[i]);
    }
}

void unity_web_request(sbuf_t *o, const char *body)
{
    char op[20], fault[24];
    json_str(body, "op", op, sizeof op);
    json_str(body, "fault", fault, sizeof fault);
    static const char *ok_ops[] = { "MISSION", "RESECURE", "RESUME", "ABORT_RETURN", "HOLD", "FAULT" };
    int known = 0;
    for (size_t i = 0; i < sizeof ok_ops / sizeof ok_ops[0]; i++) if (!strcmp(op, ok_ops[i])) known = 1;
    if (!known) { sb_add(o, "{\"accepted\":false,\"reason\":\"unknown op\"}"); return; }
    pthread_mutex_lock(&g_pub_mu);
    int connected = g_pub.connected, queued = 0;
    if (connected && g_webq_n < WEBQ) {
        snprintf(g_webq[g_webq_n].op, sizeof g_webq[0].op, "%s", op);
        snprintf(g_webq[g_webq_n].fault, sizeof g_webq[0].fault, "%s", fault);
        const char *a = json_find(body, "active");
        g_webq[g_webq_n].active = !(a && !strncmp(a, "false", 5));
        g_webq_n++;
        queued = 1;
    }
    pthread_mutex_unlock(&g_pub_mu);
    if (!connected) sb_add(o, "{\"accepted\":false,\"reason\":\"Unity is not connected to port %d\"}", g_lport);
    else if (!queued) sb_add(o, "{\"accepted\":false,\"reason\":\"too many requests\"}");
    else sb_add(o, "{\"accepted\":true,\"reason\":\"request forwarded to the Unity robot\"}");
}

void unity_state_json(sbuf_t *o)
{
    pthread_mutex_lock(&g_pub_mu);
    sb_add(o, "\"unity\":{\"port\":%d,\"connected\":%s,\"state\":", g_lport, g_pub.connected ? "true" : "false");
    sb_str(o, g_pub.state);
    sb_add(o, ",\"rule\":");
    sb_str(o, g_pub.rule);
    sb_add(o, ",\"reason\":");
    sb_str(o, g_pub.reason);
    sb_add(o, ",\"mode\":");
    sb_str(o, g_pub.mode);
    sb_add(o, ",\"payload\":");
    sb_str(o, g_pub.payload);
    sb_add(o, ",\"x\":%.2f,\"y\":%.2f,\"mission\":", g_pub.x, g_pub.y);
    sb_str(o, g_pub.mission);
    sb_add(o, ",\"mission_status\":");
    sb_str(o, g_pub.mission_status);
    sb_add(o, "}");
    pthread_mutex_unlock(&g_pub_mu);
}

static void publish(void)
{
    pthread_mutex_lock(&g_pub_mu);
    g_pub.connected = u_fd >= 0;
    snprintf(g_pub.state, sizeof g_pub.state, "%s", u_state);
    snprintf(g_pub.rule, sizeof g_pub.rule, "%s", u_srule);
    snprintf(g_pub.reason, sizeof g_pub.reason, "%s", u_sreason);
    snprintf(g_pub.mode, sizeof g_pub.mode, "%s", u_rmode);
    snprintf(g_pub.payload, sizeof g_pub.payload, "%s", p_status);
    g_pub.x = u_rx;
    g_pub.y = u_ry;
    snprintf(g_pub.mission, sizeof g_pub.mission, "%s", m_id);
    snprintf(g_pub.mission_status, sizeof g_pub.mission_status, "%s", m_status);
    pthread_mutex_unlock(&g_pub_mu);
}

/* ------------------------------------------------------------------ */
/* Boucle du thread                                                     */
/* ------------------------------------------------------------------ */
static void new_session(int fd)
{
    if (u_fd >= 0) u_close("replaced by a new connection");
    u_fd = fd;
    int one = 1;
    setsockopt(fd, IPPROTO_TCP, TCP_NODELAY, &one, sizeof one);
    struct timeval tv = { 0, 200000 };     /* Unity qui ne lit plus : on lâche au bout de 200 ms */
    setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &tv, sizeof tv);
    u_in_n = 0;
    u_last_rx = 0;
    u_link_since = 0;
    u_have_robot = 0;
    u_have_payload = 0;
    memset(u_fault_on, 0, sizeof u_fault_on);
    u_obstacle = u_paused_obstacle = 0;
    u_first_poll = 1;
    snprintf(u_prev_state, sizeof u_prev_state, "STARTING");   /* RESUME dès le premier état libre */
    u_last_key[0] = 0;
    u_next_hb = u_next_state = u_next_vitals = u_next_poll = 0;
    mg_log("Unity connected");
    ctrl_poll();
    compute_state(mg_now_ms());
    emit_state();
}

static void *unity_thread(void *arg)
{
    (void)arg;
    mg_set_priority(g_uprio);
    u_out.cap = 4096;
    u_out.b = malloc(u_out.cap);

    int ls = socket(AF_INET, SOCK_STREAM, 0);
    int one = 1;
    setsockopt(ls, SOL_SOCKET, SO_REUSEADDR, &one, sizeof one);
    struct sockaddr_in a;
    memset(&a, 0, sizeof a);
    a.sin_family = AF_INET;
    a.sin_port = htons((uint16_t)g_lport);
    a.sin_addr.s_addr = htonl(INADDR_ANY);
    if (bind(ls, (struct sockaddr *)&a, sizeof a) < 0 || listen(ls, 4) < 0) {
        mg_log("Unity link: port %d: %s", g_lport, strerror(errno));
        return NULL;
    }
    mg_log("Unity link: listening on TCP port %d (NDJSON, priority %d)", g_lport, g_uprio);
    mg_log("Unity link: Unity is the client. In Unity, set QnxNetworkClient Host to one of:");
    {
        struct ifaddrs *ifs = NULL, *i;
        if (getifaddrs(&ifs) == 0) {
            for (i = ifs; i; i = i->ifa_next) {
                if (!i->ifa_addr || i->ifa_addr->sa_family != AF_INET) continue;
                if (i->ifa_flags & IFF_LOOPBACK) continue;
                char ip[INET_ADDRSTRLEN];
                inet_ntop(AF_INET, &((struct sockaddr_in *)i->ifa_addr)->sin_addr, ip, sizeof ip);
                mg_log("Unity link:   %s  (interface %s), Port %d", ip, i->ifa_name, g_lport);
            }
            freeifaddrs(ifs);
        }
    }

    for (;;) {
        struct pollfd pf[2] = { { .fd = ls, .events = POLLIN }, { .fd = u_fd, .events = POLLIN } };
        poll(pf, u_fd >= 0 ? 2 : 1, U_TICK_MS);

        if (pf[0].revents & POLLIN) {
            struct sockaddr_in peer;
            socklen_t pl = sizeof peer;
            int c = accept(ls, (struct sockaddr *)&peer, &pl);
            if (c >= 0) {
                char ip[32];
                inet_ntop(AF_INET, &peer.sin_addr, ip, sizeof ip);
                mg_log("Unity connection from %s", ip);
                new_session(c);
            }
        }
        if (u_fd >= 0 && (pf[1].revents & (POLLIN | POLLHUP | POLLERR))) read_unity();

        int64_t now = mg_now_ms();
        if (u_fd < 0) {
            /* Pas de Unity : on garde un œil sur le contrôleur pour l'interface web. */
            if (now >= u_next_poll) { u_next_poll = now + 500; ctrl_poll(); compute_state(now); publish(); }
            process_web();
            continue;
        }

        if (now >= u_next_poll) { u_next_poll = now + U_POLL_MS; ctrl_poll(); }
        if (u_fd < 0) continue;
        process_web();

        /* C1 : Unity muet plus de 500 ms (on ne sait plus où est le robot) */
        if (u_last_rx && now - u_last_rx > U_LINK_TIMEOUT && !(u_latched && !strcmp(u_rule, "C1")))
            latch("C1", "No Unity telemetry for more than 500 ms", 0, 0);

        if (u_ctrl_ok && u_st.ctrl_state != MG_CS_STARTING) classify_payload(now);
        transitions(now);
        if (u_fd < 0) continue;

        /* Pas de heartbeat si le contrôleur est muet : Unity se fige seul. */
        if (u_ctrl_ok && now >= u_next_hb) {
            u_next_hb = now + U_HB_MS;
            u_begin(&u_out, "heartbeat");
            u_end(&u_out);
        }
        char key[400];
        snprintf(key, sizeof key, "%s|%s|%s|%s|%.2f|%s", u_state, u_srule, u_sreason, p_status, u_speed,
                 m_step ? m_id : "");
        if (now >= u_next_state || strcmp(key, u_last_key)) {
            u_next_state = now + U_STATE_MS;
            snprintf(u_last_key, sizeof u_last_key, "%s", key);
            emit_state();
        }
        if (now >= u_next_vitals) { u_next_vitals = now + U_VITALS_MS; emit_vitals(); }
        publish();
    }
    return NULL;
}

void unity_link_start(int port, int prio)
{
    g_lport = port;
    g_uprio = prio;
    snprintf(g_pub.state, sizeof g_pub.state, "STARTING");
    pthread_t t;
    if (pthread_create(&t, NULL, unity_thread, NULL) != 0)
        mg_log("Unity link: cannot start thread");
    else
        pthread_detach(t);
}
