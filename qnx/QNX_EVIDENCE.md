# QNX_EVIDENCE — ce que MediGuard utilise de QNX

Ce document relie chaque fonction QNX à l'endroit précis du code et à la preuve à montrer au jury.
Les captures et mesures sont à compléter sur la vraie cible (cases « Preuve »).

## 1. Messagerie native du micro-noyau

| Appel | Où | Pourquoi |
|---|---|---|
| `name_attach()` | `common/mg_ipc_qnx.c` `mg_server_create` | publie `mediguard_ctrl` et `mediguard_robot` sous `/dev/name/local/` |
| `MsgReceive()` | `mg_receive` | boucle serveur unique du contrôleur et du robot |
| `MsgReply()` / `MsgError()` | `mg_reply`, `mg_reply_error` | réponse synchrone, erreurs explicites |
| `name_open()` / `MsgSend()` | `mg_connect`, `mg_send` | moniteur → contrôleur, contrôleur → robot, passerelle → contrôleur |
| `TimerTimeout(_NTO_TIMEOUT_SEND \| _NTO_TIMEOUT_REPLY)` | `mg_send` | aucun appelant ne reste bloqué par un serveur planté ou figé (30 ms vers le robot) |
| gestion `_IO_CONNECT`, `_PULSE_CODE_DISCONNECT` | `mg_receive` | protocole propre de `name_attach` |

Conception : les envois vont toujours dans le même sens (**hiérarchie d'envoi**), donc aucun interblocage n'est possible. Le robot ne fait que répondre.

Preuve : `ls /dev/name/local/` et `pidin -f anp` (états SEND/REPLY/RECEIVE) pendant la démo.

## 2. Timers et pulses

| Appel | Où |
|---|---|
| `ConnectAttach(..., _NTO_SIDE_CHANNEL)` + `SIGEV_PULSE_INIT` + `timer_create(CLOCK_MONOTONIC)` + `timer_settime` | `mg_server_add_timer` |

Moniteur 50 ms, contrôleur 20 ms, robot 10 ms. Le pulse est livré à la priorité du thread qui a créé le timer. Pas de `sleep()` dans les boucles temps réel.

## 3. Priorités et héritage de priorité

| Processus | Priorité (SCHED_RR) |
|---|---|
| `mg_monitor` | 30 |
| `mg_controller` | 29 |
| `mg_robot` | 29 |
| `mg_gateway` | 10 (et ses threads de charge `--cpu-load`) |

`mg_set_priority()` (`common/mg_common.c`) utilise `pthread_setschedparam`. Quand le moniteur (30) envoie une alerte, le contrôleur reçoit le message **à la priorité 30** (héritage de priorité de QNX), puis l'envoi au robot se fait aussi à 30. Le chemin critique n'est donc jamais retardé par la passerelle web.

`mlockall()` évite les défauts de page pendant une alerte.

Preuve : `pidin -f anp | grep mg_` ; mesure comparative ci-dessous.

## 4. HAM (High Availability Manager)

`controller/supervisor.c`, compilé avec `-DMG_HAVE_HAM`, lié à `-lham` :

- `ham_connect()` ; si échec → repli interne automatique ;
- pour le robot et le moniteur : `ham_attach(nom, 0, pid, ligne_de_commande, 0)` ;
- `ham_condition(e, CONDDEATH, "mort", HREARMAFTERRESTART)` ;
- `ham_action_restart(c, "relance", ligne, HREARMAFTERRESTART)` → HAM relance le processus ;
- `ham_action_notify_pulse(c, "prevenir", ND_LOCAL_NODE, getpid(), chid, MG_PULSE_HAM_DEATH, index, HREARMAFTERRESTART)` → HAM prévient le contrôleur, qui passe en HOLD et chronomètre la récupération ;
- `ham_detach_name()` au démarrage (reste d'une exécution précédente) et à l'arrêt.

Récupération en plusieurs étapes : un robot **figé** ne meurt pas tout seul. Le contrôleur détecte 3 délais dépassés (≈ 90 ms), passe en HOLD, envoie `SIGKILL`, puis HAM relance. Le robot redémarre en HOLD (démarrage sûr) et le contrôleur reste en HOLD jusqu'à une reprise validée par les règles.

Repli sans HAM : `waitpid(WNOHANG)` + `posix_spawn()` après 150 ms, même chemin pour le reste. Voyant « Supervision : repli interne » dans l'interface. Alternative certifiée à étudier : QPLMS.

À vérifier le premier jour : présence du binaire `ham`, de `<ha/ham.h>` et de `libham` dans le SDP 8.0. Sinon `make qnx HAM=0`.

Preuve : bouton « Planter le robot » → journal « pulse HAM : robot mort » puis « robot de retour (pid …) : récupération en … ms ».

## 5. Isolation des pannes (micro-noyau)

- Plantage réel (`SIGSEGV`, `--crash-after`) du robot ou du moniteur : les autres processus continuent ; `dumper` peut produire un core.
- Le robot a son propre chien de garde (250 ms) : si le **contrôleur** meurt, le robot passe en HOLD seul.
- Le contrôleur a un chien de garde sur le moniteur (500 ms → HOLD, 1 s → `SIGKILL` + relance).
- L'IA est hors de la cible QNX : elle ne peut que proposer, par la passerelle.

## 6. Mesures (à remplir sur la cible)

Latence mesurée = instant de la mesure (horodatage `CLOCK_MONOTONIC` dans le moniteur) → réponse du robot confirmant le HOLD.
Ce sont des **mesures comparatives** dans une machine virtuelle, pas une garantie temps réel.

```sh
GW=http://<ip>:8080 N=10 ./scripts/bench_latency.sh
```

| Configuration | n | min | moy | max |
|---|---|---|---|---|
| Simulation Linux (référence, sans valeur temps réel) | 1 | 239 µs | 239 µs | 239 µs |
| QNX VM, moniteur prio 30, sans charge | | | | |
| QNX VM, moniteur prio 30, passerelle `--cpu-load 4` (prio 10) | | | | |
| QNX VM, moniteur `--prio 5`, passerelle `--cpu-load 4` (prio 10) | | | | |
| Raspberry Pi 4 (si disponible) | | | | |

Temps de récupération du robot :

| Panne | Supervision | Récupération |
|---|---|---|
| plantage (simulation Linux, repli interne) | interne | ≈ 180 ms |
| blocage (simulation Linux, repli interne) | interne | ≈ 240 ms |
| plantage (QNX) | HAM | |
| blocage (QNX) | HAM | |
