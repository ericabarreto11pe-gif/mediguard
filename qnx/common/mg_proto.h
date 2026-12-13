/*
 * MediGuard - protocole de messages partagé par les 4 programmes.
 *
 * Sens des envois (hiérarchie d'envoi QNX, évite tout interblocage) :
 *
 *     moniteur  --VITALS-->  contrôleur  --ROBOT_CMD-->  robot
 *     passerelle --GET_STATE / PROPOSAL / INJECT-->  contrôleur
 *
 * Aucun serveur n'envoie jamais de message "vers le haut" : le robot ne
 * fait que répondre, le contrôleur ne fait que répondre au moniteur et à
 * la passerelle. Les notifications asynchrones passent par des pulses.
 */
#ifndef MG_PROTO_H
#define MG_PROTO_H

#include <stdint.h>
#include <sys/types.h>

#define MG_NAME_CONTROLLER "mediguard_ctrl"
#define MG_NAME_ROBOT      "mediguard_robot"

/* Les types de message commencent au-dessus de _IO_MAX (0x1FF) pour ne
 * jamais être confondus avec les messages système de QNX. */
enum mg_msg_type {
    MG_MSG_BASE = 0x1000,
    MG_MSG_VITALS,        /* moniteur  -> contrôleur */
    MG_MSG_GET_STATE,     /* passerelle -> contrôleur */
    MG_MSG_PROPOSAL,      /* passerelle -> contrôleur (proposition IA) */
    MG_MSG_INJECT,        /* passerelle -> contrôleur (pannes, opérateur) */
    MG_MSG_ROBOT_CMD      /* contrôleur -> robot */
};

/* Codes de pulse internes */
enum mg_pulse_code {
    MG_PULSE_TICK = 1,          /* timer périodique */
    MG_PULSE_HAM_DEATH = 2,     /* HAM : une entité supervisée est morte */
    MG_PULSE_TIMEOUT = 3        /* expiration de l'attente (simulation) */
};

typedef struct {
    uint16_t type;
    uint16_t subtype;
    int32_t  len;               /* taille totale du message */
} mg_hdr_t;

/* ---------------- Constantes de sécurité ---------------- */
#define MG_WS_XMIN      0.0     /* espace de travail du robot (mm) */
#define MG_WS_XMAX    400.0
#define MG_WS_YMIN      0.0
#define MG_WS_YMAX    300.0
/* Zone interdite : visage du patient */
#define MG_FZ_XMIN    270.0
#define MG_FZ_XMAX    400.0
#define MG_FZ_YMIN    190.0
#define MG_FZ_YMAX    300.0
/* Poste de perfusion (seul endroit où DISPENSE est autorisé) */
#define MG_STATION_X  100.0
#define MG_STATION_Y  220.0
#define MG_STATION_TOL 12.0
#define MG_HOME_X      60.0
#define MG_HOME_Y      60.0

#define MG_SPEED_MAX        120.0   /* mm/s */
#define MG_DOSE_MAX_ML        2.0   /* par commande */
#define MG_DOSE_WINDOW_ML     6.0   /* cumul sur la fenêtre */
#define MG_DOSE_WINDOW_MS  600000   /* 10 minutes */
#define MG_STALE_MS          4000   /* une proposition fondée sur un état plus vieux est refusée */
#define MG_RESUME_STABLE_MS  3000   /* patient stable avant reprise */
#define MG_AI_SILENCE_MS    10000   /* IA muette -> HOLD */
#define MG_MONITOR_TIMEOUT_MS 500   /* moniteur muet -> HOLD */
#define MG_ROBOT_WATCHDOG_MS  250   /* robot sans nouvelles du contrôleur -> HOLD */
#define MG_REJECT_STREAK      3     /* refus consécutifs ... */
#define MG_REJECT_WINDOW_MS 10000   /* ... dans cette fenêtre -> HOLD */

/* ---------------- Moniteur -> contrôleur ---------------- */
typedef struct {
    mg_hdr_t hdr;
    int32_t  pid;
    uint32_t seq;
    int64_t  t_sample_ns;       /* CLOCK_MONOTONIC au moment de la mesure */
    float    hr;                /* battements / min */
    float    spo2;              /* % */
    float    sys, dia;          /* mmHg */
    int32_t  scenario;          /* 0 normal, 1 désaturation en cours */
} mg_vitals_msg_t;

enum mg_monitor_order { MG_MON_OK = 0, MG_MON_DESAT = 1, MG_MON_CRASH = 2, MG_MON_HANG = 3 };

typedef struct {
    int32_t status;
    int32_t order;              /* ordre renvoyé au moniteur dans la réponse */
} mg_vitals_reply_t;

/* ---------------- Contrôleur -> robot ---------------- */
enum mg_robot_op {
    MG_ROP_PING = 0,            /* battement de coeur + lecture d'état */
    MG_ROP_MOVE,
    MG_ROP_DISPENSE,
    MG_ROP_HOLD,
    MG_ROP_RESUME,
    MG_ROP_CRASH,               /* injection de panne */
    MG_ROP_HANG
};

enum mg_robot_mode { MG_RM_IDLE = 0, MG_RM_MOVING, MG_RM_DISPENSING, MG_RM_HOLD };

typedef struct {
    mg_hdr_t hdr;
    int32_t  op;
    float    x, y, speed;
    float    dose_ml;
} mg_robot_cmd_t;

typedef struct {
    int32_t status;             /* 0 ok, <0 refus du robot */
    int32_t pid;
    int32_t mode;
    int32_t hold_cause;         /* 0 contrôleur, 1 watchdog robot, 2 démarrage */
    float   x, y, tx, ty;
    float   dispensed_ml;
    int64_t uptime_ms;
} mg_robot_status_t;

/* ---------------- Passerelle -> contrôleur ---------------- */
enum mg_prop_cmd {
    MG_P_WAIT = 0, MG_P_MOVE, MG_P_DISPENSE, MG_P_HOLD, MG_P_RESUME, MG_P_UNKNOWN
};

typedef struct {
    int32_t cmd;
    float   x, y, speed, dose_ml;
    int64_t basis_ms;           /* now_ms du contrôleur dans l'état utilisé par l'IA */
    char    source[16];         /* "ia", "manuel" ... */
    char    rationale[160];
} mg_proposal_t;

typedef struct {
    mg_hdr_t      hdr;
    mg_proposal_t p;
} mg_proposal_msg_t;

typedef struct {
    int32_t accepted;
    char    rule[8];
    char    reason[120];
} mg_verdict_t;

enum mg_inject_op {
    MG_INJ_DESAT = 1, MG_INJ_CRASH_ROBOT, MG_INJ_HANG_ROBOT,
    MG_INJ_CRASH_MONITOR, MG_INJ_HANG_MONITOR, MG_INJ_RESUME, MG_INJ_HOLD,
    MG_INJ_AI_CHAOS_ON, MG_INJ_AI_CHAOS_OFF
};

typedef struct {
    mg_hdr_t hdr;
    int32_t  op;
} mg_inject_msg_t;

typedef struct {
    mg_hdr_t hdr;
    uint32_t since_seq;         /* événements déjà connus du client */
} mg_get_state_msg_t;

#define MG_EV_MSG_LEN 100
typedef struct {
    uint32_t seq;
    int32_t  level;             /* 0 info, 1 avertissement, 2 critique, 3 succès */
    int64_t  t_ms;
    char     src[12];
    char     msg[MG_EV_MSG_LEN];
} mg_event_t;

typedef struct {
    int64_t       t_ms;
    mg_proposal_t p;
    mg_verdict_t  v;
} mg_prop_log_t;

#define MG_STATE_EVENTS 40
#define MG_STATE_PROPS  10

enum mg_ctrl_state { MG_CS_STARTING = 0, MG_CS_ACTIVE, MG_CS_HOLD };

typedef struct {
    int64_t now_ms;
    int64_t uptime_ms;
    int32_t ctrl_state;
    char    hold_reason[96];
    int32_t supervision;        /* 0 interne (repli), 1 HAM */

    /* patient */
    int32_t monitor_ok;
    int32_t monitor_pid;
    int32_t monitor_restarts;
    int64_t vitals_age_ms;
    float   hr, spo2, sys, dia;
    int32_t alert;              /* 0 ok, 1 avertissement, 2 critique */
    int64_t stable_ms;          /* depuis combien de temps le patient est stable */

    /* robot */
    int32_t           robot_ok;
    int32_t           robot_restarts;
    int64_t           last_recovery_ms;
    mg_robot_status_t robot;

    /* IA */
    int32_t ai_active;
    int32_t ai_chaos;
    int64_t ai_last_ms;
    int32_t ai_accepted, ai_rejected;

    /* latence alerte -> robot en HOLD (microsecondes) */
    int32_t lat_n;
    int32_t lat_last_us, lat_min_us, lat_avg_us, lat_max_us;

    uint32_t   last_seq;
    int32_t    n_events;
    mg_event_t events[MG_STATE_EVENTS];
    int32_t    n_props;
    mg_prop_log_t props[MG_STATE_PROPS];
} mg_state_reply_t;

#endif
