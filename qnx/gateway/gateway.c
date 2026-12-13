/*
 * MediGuard - passerelle HTTP (mg_gateway).
 *
 * Seul programme exposé au réseau. Il tourne à basse priorité (10) :
 * une avalanche de requêtes web ne peut pas retarder le chemin critique
 * moniteur -> contrôleur -> robot. Il traduit HTTP/JSON en messages QNX.
 *
 *   GET  /                 interface web (fichiers de --www)
 *   GET  /api/state?since=N état complet + événements depuis N (JSON)
 *   POST /api/proposal     proposition de l'IA  {"cmd":"MOVE","x":..,...}
 *   POST /api/inject       panne / opérateur    {"op":"DESAT"}
 *   POST /api/unity        robot Unity          {"op":"MISSION"} (voir unity_link.c)
 *
 * Lien Unity : TCP NDJSON sur --unity-port (défaut 9090, 0 = désactivé),
 * protocole de protocol/PROTOCOL.md, même priorité basse (unity_link.c).
 *
 * Options :
 *   --port P        (défaut 8080)
 *   --www DIR       dossier de l'interface (défaut ./web)
 *   --unity-port P  lien Unity NDJSON (défaut 9090, 0 = désactivé)
 *   --cpu-load N    lance N threads de charge CPU à la priorité de la
 *                   passerelle (démonstration : l'alerte reste rapide)
 *   --crash-after S / --hang-after S / --prio N (défaut 10)
 */
#include "mg_common.h"
#include "mg_ipc.h"
#include "mg_proto.h"
#include "validator.h"
#include "gw.h"

#include <arpa/inet.h>
#include <errno.h>
#include <netinet/in.h>
#include <poll.h>
#include <pthread.h>
#include <signal.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <unistd.h>

static int g_coid = -1;
static const char *g_www = "web";
static int g_prio = 10;

/* ---------------- tampon de sortie ---------------- */
void sb_add(sbuf_t *s, const char *fmt, ...)
{
    for (;;) {
        va_list ap;
        va_start(ap, fmt);
        int k = vsnprintf(s->b + s->n, s->cap - s->n, fmt, ap);
        va_end(ap);
        if (k >= 0 && (size_t)k < s->cap - s->n) { s->n += (size_t)k; return; }
        s->cap = s->cap * 2 + (size_t)(k > 0 ? k : 256);
        s->b = realloc(s->b, s->cap);
    }
}

void sb_str(sbuf_t *s, const char *str)      /* chaîne JSON échappée */
{
    sb_add(s, "\"");
    for (const unsigned char *p = (const unsigned char *)str; *p; p++) {
        if (*p == '"' || *p == '\\') sb_add(s, "\\%c", *p);
        else if (*p < 0x20) sb_add(s, "\\u%04x", *p);
        else sb_add(s, "%c", *p);
    }
    sb_add(s, "\"");
}

/* ---------------- mini-lecteur JSON (objets plats) ---------------- */
const char *json_find(const char *js, const char *key)
{
    char pat[64];
    snprintf(pat, sizeof pat, "\"%s\"", key);
    const char *p = strstr(js, pat);
    if (!p) return NULL;
    p += strlen(pat);
    while (*p == ' ' || *p == '\t' || *p == '\n' || *p == '\r' || *p == ':') p++;
    return p;
}

double json_num(const char *js, const char *key, double def)
{
    const char *p = json_find(js, key);
    if (!p) return def;
    char *end;
    double v = strtod(p, &end);
    return end == p ? def : v;
}

void json_str(const char *js, const char *key, char *out, size_t n)
{
    out[0] = 0;
    const char *p = json_find(js, key);
    if (!p || *p != '"') return;
    p++;
    size_t i = 0;
    while (*p && *p != '"' && i + 1 < n) {
        if (*p == '\\' && p[1]) p++;
        out[i++] = *p++;
    }
    out[i] = 0;
}

/* ---------------- liaison avec le contrôleur ---------------- */
/* Chaque thread a sa propre connexion (*coid) : sur QNX, TimerTimeout
 * est propre au thread ; en simulation, une connexion = un socket. */
static pthread_mutex_t g_conn_mu = PTHREAD_MUTEX_INITIALIZER;

int ctrl_send_on(int *coid, const void *m, size_t ml, void *r, size_t rl)
{
    if (*coid < 0) {
        pthread_mutex_lock(&g_conn_mu);
        *coid = mg_connect(MG_NAME_CONTROLLER);
        pthread_mutex_unlock(&g_conn_mu);
    }
    if (*coid < 0) return -1;
    if (mg_send(*coid, m, ml, r, rl, 500) != 0) {
        if (errno != ETIMEDOUT) {
            pthread_mutex_lock(&g_conn_mu);
            mg_disconnect(*coid);
            pthread_mutex_unlock(&g_conn_mu);
            *coid = -1;
        }
        return -1;
    }
    return 0;
}

static int ctrl_send(const void *m, size_t ml, void *r, size_t rl)
{
    return ctrl_send_on(&g_coid, m, ml, r, rl);
}

static const char *ctrl_state_name(int s)
{
    return s == MG_CS_ACTIVE ? "ACTIVE" : s == MG_CS_HOLD ? "HOLD" : "STARTING";
}

static const char *robot_mode_name(int m)
{
    static const char *n[] = { "IDLE", "MOVING", "DISPENSING", "HOLD" };
    return (m >= 0 && m <= 3) ? n[m] : "?";
}

static void verdict_json(sbuf_t *o, const mg_verdict_t *v)
{
    sb_add(o, "{\"accepted\":%s,\"rule\":", v->accepted ? "true" : "false");
    sb_str(o, v->rule);
    sb_add(o, ",\"reason\":");
    sb_str(o, v->reason);
    sb_add(o, "}");
}

static void api_state(sbuf_t *o, uint32_t since)
{
    static mg_state_reply_t r;
    mg_get_state_msg_t m;
    memset(&m, 0, sizeof m);
    m.hdr.type = MG_MSG_GET_STATE;
    m.hdr.len = sizeof m;
    m.since_seq = since;
    if (ctrl_send(&m, sizeof m, &r, sizeof r) != 0) {
        sb_add(o, "{\"controller\":false,\"error\":");
        sb_str(o, strerror(errno));
        sb_add(o, "}");
        return;
    }
    sb_add(o, "{\"controller\":true,\"now_ms\":%lld,\"uptime_ms\":%lld,",
           (long long)r.now_ms, (long long)r.uptime_ms);
    sb_add(o, "\"state\":\"%s\",\"hold_reason\":", ctrl_state_name(r.ctrl_state));
    sb_str(o, r.hold_reason);
    sb_add(o, ",\"supervision\":\"%s\",", r.supervision ? "HAM" : "internal");
    sb_add(o, "\"patient\":{\"ok\":%s,\"pid\":%d,\"restarts\":%d,\"age_ms\":%lld,"
              "\"hr\":%.1f,\"spo2\":%.1f,\"sys\":%.0f,\"dia\":%.0f,\"alert\":%d,\"stable_ms\":%lld},",
           r.monitor_ok ? "true" : "false", r.monitor_pid, r.monitor_restarts,
           (long long)r.vitals_age_ms, r.hr, r.spo2, r.sys, r.dia, r.alert, (long long)r.stable_ms);
    sb_add(o, "\"robot\":{\"ok\":%s,\"pid\":%d,\"restarts\":%d,\"last_recovery_ms\":%lld,"
              "\"mode\":\"%s\",\"hold_cause\":%d,\"x\":%.1f,\"y\":%.1f,\"tx\":%.1f,\"ty\":%.1f,"
              "\"dispensed_ml\":%.2f,\"uptime_ms\":%lld},",
           r.robot_ok ? "true" : "false", r.robot.pid, r.robot_restarts,
           (long long)r.last_recovery_ms, robot_mode_name(r.robot.mode), r.robot.hold_cause,
           r.robot.x, r.robot.y, r.robot.tx, r.robot.ty, r.robot.dispensed_ml,
           (long long)r.robot.uptime_ms);
    sb_add(o, "\"ai\":{\"active\":%s,\"chaos\":%s,\"last_ms\":%lld,\"accepted\":%d,\"rejected\":%d},",
           r.ai_active ? "true" : "false", r.ai_chaos ? "true" : "false",
           (long long)r.ai_last_ms, r.ai_accepted, r.ai_rejected);
    sb_add(o, "\"latency\":{\"n\":%d,\"last_us\":%d,\"min_us\":%d,\"avg_us\":%d,\"max_us\":%d},",
           r.lat_n, r.lat_last_us, r.lat_min_us, r.lat_avg_us, r.lat_max_us);
    sb_add(o, "\"limits\":{\"ws\":[%.0f,%.0f,%.0f,%.0f],\"forbidden\":[%.0f,%.0f,%.0f,%.0f],"
              "\"station\":[%.0f,%.0f],\"home\":[%.0f,%.0f],\"speed_max\":%.0f,\"dose_max\":%.1f,"
              "\"dose_window\":%.1f,\"stale_ms\":%d},",
           MG_WS_XMIN, MG_WS_YMIN, MG_WS_XMAX, MG_WS_YMAX, MG_FZ_XMIN, MG_FZ_YMIN, MG_FZ_XMAX,
           MG_FZ_YMAX, MG_STATION_X, MG_STATION_Y, MG_HOME_X, MG_HOME_Y, MG_SPEED_MAX,
           MG_DOSE_MAX_ML, MG_DOSE_WINDOW_ML, MG_STALE_MS);
    unity_state_json(o);
    sb_add(o, ",\"last_seq\":%u,\"events\":[", r.last_seq);
    for (int i = 0; i < r.n_events; i++) {
        mg_event_t *e = &r.events[i];
        e->msg[MG_EV_MSG_LEN - 1] = 0;
        e->src[sizeof e->src - 1] = 0;
        sb_add(o, "%s{\"seq\":%u,\"t_ms\":%lld,\"level\":%d,\"src\":", i ? "," : "", e->seq,
               (long long)e->t_ms, e->level);
        sb_str(o, e->src);
        sb_add(o, ",\"msg\":");
        sb_str(o, e->msg);
        sb_add(o, "}");
    }
    sb_add(o, "],\"proposals\":[");
    for (int i = 0; i < r.n_props; i++) {
        mg_prop_log_t *l = &r.props[i];
        sb_add(o, "%s{\"t_ms\":%lld,\"cmd\":\"%s\",\"x\":%.0f,\"y\":%.0f,\"speed\":%.0f,"
                  "\"dose_ml\":%.1f,\"source\":", i ? "," : "", (long long)l->t_ms,
               mg_prop_cmd_name(l->p.cmd), l->p.x, l->p.y, l->p.speed, l->p.dose_ml);
        sb_str(o, l->p.source);
        sb_add(o, ",\"rationale\":");
        sb_str(o, l->p.rationale);
        sb_add(o, ",\"verdict\":");
        verdict_json(o, &l->v);
        sb_add(o, "}");
    }
    sb_add(o, "]}");
}

static void api_proposal(sbuf_t *o, const char *body)
{
    mg_proposal_msg_t m;
    memset(&m, 0, sizeof m);
    m.hdr.type = MG_MSG_PROPOSAL;
    m.hdr.len = sizeof m;
    char cmd[32];
    json_str(body, "cmd", cmd, sizeof cmd);
    for (char *c = cmd; *c; c++) if (*c >= 'a' && *c <= 'z') *c -= 32;
    m.p.cmd = mg_prop_cmd_parse(cmd);
    m.p.x = (float)json_num(body, "x", 0);
    m.p.y = (float)json_num(body, "y", 0);
    m.p.speed = (float)json_num(body, "speed", 0);
    m.p.dose_ml = (float)json_num(body, "dose_ml", 0);
    m.p.basis_ms = (int64_t)json_num(body, "basis_ms", 0);
    json_str(body, "source", m.p.source, sizeof m.p.source);
    if (!m.p.source[0]) snprintf(m.p.source, sizeof m.p.source, "ia");
    json_str(body, "rationale", m.p.rationale, sizeof m.p.rationale);

    mg_verdict_t v;
    if (ctrl_send(&m, sizeof m, &v, sizeof v) != 0) {
        /* contrôleur absent : rien n'est exécuté (sûr par défaut) */
        sb_add(o, "{\"accepted\":false,\"rule\":\"R2\",\"reason\":\"controller unreachable\"}");
        return;
    }
    v.reason[sizeof v.reason - 1] = 0;
    verdict_json(o, &v);
}

static void api_inject(sbuf_t *o, const char *body)
{
    static const struct { const char *n; int op; } ops[] = {
        { "DESAT", MG_INJ_DESAT }, { "CRASH_ROBOT", MG_INJ_CRASH_ROBOT },
        { "HANG_ROBOT", MG_INJ_HANG_ROBOT }, { "CRASH_MONITOR", MG_INJ_CRASH_MONITOR },
        { "HANG_MONITOR", MG_INJ_HANG_MONITOR }, { "RESUME", MG_INJ_RESUME },
        { "HOLD", MG_INJ_HOLD }, { "AI_CHAOS_ON", MG_INJ_AI_CHAOS_ON },
        { "AI_CHAOS_OFF", MG_INJ_AI_CHAOS_OFF },
    };
    char op[32];
    json_str(body, "op", op, sizeof op);
    mg_inject_msg_t m;
    memset(&m, 0, sizeof m);
    m.hdr.type = MG_MSG_INJECT;
    m.hdr.len = sizeof m;
    for (size_t i = 0; i < sizeof ops / sizeof ops[0]; i++)
        if (!strcmp(op, ops[i].n)) m.op = ops[i].op;
    if (!m.op) { sb_add(o, "{\"accepted\":false,\"reason\":\"unknown op\"}"); return; }
    mg_verdict_t v;
    if (ctrl_send(&m, sizeof m, &v, sizeof v) != 0) {
        sb_add(o, "{\"accepted\":false,\"reason\":\"controller unreachable\"}");
        return;
    }
    verdict_json(o, &v);
}

/* ---------------- HTTP ---------------- */
int send_all(int fd, const char *b, size_t n)
{
    while (n) {
        ssize_t k = send(fd, b, n, 0);
        if (k <= 0) { if (k < 0 && errno == EINTR) continue; return -1; }
        b += k; n -= (size_t)k;
    }
    return 0;
}

static void respond(int fd, int code, const char *ctype, const char *body, size_t n)
{
    char h[512];
    int k = snprintf(h, sizeof h,
                     "HTTP/1.1 %d %s\r\nContent-Type: %s\r\nContent-Length: %zu\r\n"
                     "Access-Control-Allow-Origin: *\r\n"
                     "Access-Control-Allow-Headers: Content-Type\r\n"
                     "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n"
                     "Cache-Control: no-store\r\nConnection: close\r\n\r\n",
                     code, code == 200 ? "OK" : code == 404 ? "Not Found" : "Error", ctype, n);
    send_all(fd, h, (size_t)k);
    if (n) send_all(fd, body, n);
}

static void serve_file(int fd, const char *path)
{
    if (strstr(path, "..")) { respond(fd, 404, "text/plain", "", 0); return; }
    if (!strcmp(path, "/")) path = "/index.html";
    char full[512];
    snprintf(full, sizeof full, "%s%s", g_www, path);
    FILE *f = fopen(full, "rb");
    if (!f) { respond(fd, 404, "text/plain", "introuvable", 11); return; }
    fseek(f, 0, SEEK_END);
    long n = ftell(f);
    fseek(f, 0, SEEK_SET);
    char *b = malloc((size_t)n + 1);
    size_t rd = fread(b, 1, (size_t)n, f);
    fclose(f);
    const char *ct = "application/octet-stream";
    if (strstr(path, ".html")) ct = "text/html; charset=utf-8";
    else if (strstr(path, ".js")) ct = "application/javascript; charset=utf-8";
    else if (strstr(path, ".css")) ct = "text/css; charset=utf-8";
    else if (strstr(path, ".svg")) ct = "image/svg+xml";
    respond(fd, 200, ct, b, rd);
    free(b);
}

static void handle_client(int fd)
{
    char req[16384];
    size_t n = 0;
    char *body = NULL;
    size_t clen = 0;
    struct pollfd pf = { .fd = fd, .events = POLLIN };
    while (n < sizeof req - 1) {
        if (poll(&pf, 1, 2000) <= 0) break;
        ssize_t k = recv(fd, req + n, sizeof req - 1 - n, 0);
        if (k <= 0) break;
        n += (size_t)k;
        req[n] = 0;
        char *hend = strstr(req, "\r\n\r\n");
        if (hend) {
            body = hend + 4;
            char *cl = strstr(req, "Content-Length:");
            if (!cl) cl = strstr(req, "content-length:");
            clen = cl ? (size_t)atol(cl + 15) : 0;
            if ((size_t)(req + n - body) >= clen) break;
        }
    }
    req[n] = 0;
    if (!body) { close(fd); return; }

    char method[8] = "", path[256] = "";
    sscanf(req, "%7s %255s", method, path);
    sbuf_t o = { malloc(8192), 0, 8192 };
    o.b[0] = 0;

    if (!strcmp(method, "OPTIONS")) {
        respond(fd, 204, "text/plain", "", 0);
    } else if (!strncmp(path, "/api/state", 10)) {
        char *q = strstr(path, "since=");
        api_state(&o, q ? (uint32_t)strtoul(q + 6, NULL, 10) : 0);
        respond(fd, 200, "application/json", o.b, o.n);
    } else if (!strcmp(path, "/api/proposal") && !strcmp(method, "POST")) {
        api_proposal(&o, body);
        respond(fd, 200, "application/json", o.b, o.n);
    } else if (!strcmp(path, "/api/inject") && !strcmp(method, "POST")) {
        api_inject(&o, body);
        respond(fd, 200, "application/json", o.b, o.n);
    } else if (!strcmp(path, "/api/unity") && !strcmp(method, "POST")) {
        unity_web_request(&o, body);
        respond(fd, 200, "application/json", o.b, o.n);
    } else if (!strcmp(method, "GET")) {
        char *q = strchr(path, '?');
        if (q) *q = 0;
        serve_file(fd, path);
    } else {
        respond(fd, 404, "text/plain", "", 0);
    }
    free(o.b);
    close(fd);
}

/* Charge CPU de démonstration, à la priorité (basse) de la passerelle. */
static void *burner(void *arg)
{
    (void)arg;
    mg_set_priority(g_prio);
    volatile unsigned long x = 0;
    for (;;) x++;
    return NULL;
}

int main(int argc, char **argv)
{
    mg_log_init("gateway");
    mg_fault_opts_t fo = { 0, 0, 10 };
    int port = 8080, load = 0, unity_port = 9090;
    for (int i = 1; i < argc; i++) {
        if (mg_parse_common(argc, argv, &i, &fo)) continue;
        if (!strcmp(argv[i], "--port") && i + 1 < argc) port = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--www") && i + 1 < argc) g_www = argv[++i];
        else if (!strcmp(argv[i], "--cpu-load") && i + 1 < argc) load = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--unity-port") && i + 1 < argc) unity_port = atoi(argv[++i]);
        else { fprintf(stderr, "unknown option: %s\n", argv[i]); return 2; }
    }
    signal(SIGPIPE, SIG_IGN);
    g_prio = fo.prio;
    mg_set_priority(fo.prio);
    int64_t start = mg_now_ms();

    for (int i = 0; i < load; i++) {
        pthread_t t;
        pthread_create(&t, NULL, burner, NULL);
    }
    if (load) mg_log("%d CPU load threads at priority %d", load, g_prio);
    if (unity_port > 0) unity_link_start(unity_port, g_prio);

    int ls = socket(AF_INET, SOCK_STREAM, 0);
    int one = 1;
    setsockopt(ls, SOL_SOCKET, SO_REUSEADDR, &one, sizeof one);
    struct sockaddr_in a;
    memset(&a, 0, sizeof a);
    a.sin_family = AF_INET;
    a.sin_port = htons((uint16_t)port);
    a.sin_addr.s_addr = htonl(INADDR_ANY);
    if (bind(ls, (struct sockaddr *)&a, sizeof a) < 0 || listen(ls, 16) < 0) {
        mg_log("port %d: %s", port, strerror(errno));
        return 1;
    }
    mg_log("interface : http://<adresse>:%d/  (fichiers : %s)", port, g_www);

    for (;;) {
        struct pollfd pf = { .fd = ls, .events = POLLIN };
        int k = poll(&pf, 1, 500);
        mg_fault_check(&fo, start);
        if (k <= 0) continue;
        int c = accept(ls, NULL, NULL);
        if (c >= 0) handle_client(c);
    }
}
