# MediGuard → Unity 6 — Étape 1 : analyse de l'existant et proposition de migration

> Statut : **proposition, aucun script C# écrit**. À valider avant l'étape 2.
> Sources analysées : `web/index.html`, `web/app.js`, `web/style.css`, `gateway/gateway.c`,
> `common/mg_proto.h`, `controller/controller.c`, `controller/validator.c`, `robot/robot.c`.

---

## 1. Ce que fait l'interface web aujourd'hui (inventaire complet)

L'interface est **purement passive côté sécurité** : elle n'a aucune logique de décision. Elle interroge la
passerelle 5 fois/s (`GET /api/state?since=N`) et envoie deux types d'ordres (`/api/inject`, `/api/proposal`).
Toute décision (HOLD, reprise, validation) est prise par `mg_controller` sous QNX. **Ce principe est conservé.**

| # | Bloc web | Fonctionnalité | Données utilisées |
|---|---|---|---|
| F1 | Bandeau d'état (header) | État global ACTIF / HOLD / DÉMARRAGE + **raison du HOLD**, couleur | `state`, `hold_reason` |
| F2 | Bandeau d'état | « CONTRÔLEUR INJOIGNABLE » si la passerelle ne répond pas (le robot passe en HOLD seul via son chien de garde 250 ms) | échec HTTP |
| F3 | Uptime | Temps de fonctionnement du contrôleur ; détection d'un **redémarrage** du contrôleur (uptime qui recule → on vide l'historique) | `uptime_ms` |
| F4 | Voyants (5 LED) | Moniteur (pid, âge des données en ms), Contrôleur QNX (état), Robot (pid, mode), IA (active / malveillante / dernière proposition), Supervision (QNX HAM ou repli interne). Couleurs ok / warn / crit / off | `patient.ok/pid/age_ms/alert`, `robot.ok/pid/mode`, `ai.*`, `supervision` |
| F5 | Patient | FC, SpO₂, PA sys/dia, coloration seuil (FC >140/<40 alarme, >110/<50 warn ; SpO₂ <90 alarme, <94 warn) | `patient.hr/spo2/sys/dia` |
| F6 | Patient | **Mini-courbes** FC et SpO₂ (150 derniers points ≈ 30 s) | historique local |
| F7 | Patient | Ligne d'alerte : stable depuis N s / avertissement / **ALERTE CRITIQUE : toute action interdite** | `patient.alert` (0/1/2), `stable_ms` |
| F8 | Mesures | Latence alerte → robot en HOLD (dernière, min/moy/max, n), temps de récupération du robot, nb de relances robot/moniteur, propositions IA acceptées/refusées, volume administré | `latency.*`, `robot.last_recovery_ms/restarts/dispensed_ml`, `patient.restarts`, `ai.accepted/rejected` |
| F9 | Vue robot 2D | Espace de travail 400 × 300 mm, lit + patient, **zone interdite (visage)** hachurée, poste de perfusion, position de repos | `limits.*` |
| F10 | Vue robot 2D | Bras 2 segments (IK côté client), couleur selon mode (IDLE bleu, MOVING vert, DISPENSING orange, HOLD rouge), trace du parcours, ligne vers la cible | `robot.x/y/tx/ty/mode` |
| F11 | Vue robot 2D | Anneau rouge pulsant « HOLD », texte « administration… », voile « ROBOT HORS LIGNE — relance en cours » / « CONTRÔLEUR HORS LIGNE » | `robot.ok`, état de connexion |
| F12 | Vue robot 2D | Marques des propositions MOVE récentes : cercle vert (acceptée) ou croix rouge + règle (refusée), fondu 3,5 s | `proposals[]` |
| F13 | Vue robot 2D | **Clic = choisir une cible** pour une proposition manuelle | — |
| F14 | Scénarios / pannes | Boutons : Désaturation, Planter/Figer le robot, Planter/Figer le moniteur, IA malveillante on/off, **Arrêt opérateur**, **Reprise opérateur** | `POST /api/inject {op}` |
| F15 | Proposition manuelle | Formulaire MOVE/DISPENSE/HOLD/RESUME/WAIT + x, y, vitesse, dose → verdict affiché (✔ / ✘ règle + raison) | `POST /api/proposal` |
| F16 | Frise 2 min | Bande d'état (vert ACTIF / rouge HOLD / gris) + événements par niveau (critique, avertissement, récupération) | `events[]`, historique d'état |
| F17 | Journal | 80 derniers événements du contrôleur (t, source, message, niveau 0..3), cumulés via `since=last_seq` | `events[]`, `last_seq` |
| F18 | Propositions et décisions | 10 dernières propositions : t, source (ia/manuel/opérateur), commande, décision, **règle** (R0–R9), raison, justification de l'IA | `proposals[]` |
| F19 | Pied de page | Adresse de la passerelle (paramètre `?gw=`) | — |

### Règles métier côté QNX (inchangées, à afficher fidèlement)
R0 commande valide · R1 fraîcheur (< 4 s, patient inchangé) · R2 moniteur + robot disponibles · R3 alerte critique → seul HOLD ·
R4 en HOLD, RESUME validé d'abord · R5 RESUME si patient stable ≥ 3 s · R6 enveloppe (espace, zone visage, trajectoire, vitesse ≤ 120 mm/s) ·
R7 dose ≤ 2 mL, ≤ 6 mL/10 min, au poste, patient stable · R8 ≤ 5 propositions/s · R9 refus par le robot lui-même.
Contrôleur : 3 refus en 10 s → HOLD ; IA muette 10 s → HOLD ; moniteur muet 500 ms → HOLD ; robot sans nouvelles 250 ms → HOLD.

---

## 2. Protocole actuel (passerelle HTTP, port 8080)

| Requête | Contenu |
|---|---|
| `GET /api/state?since=N` | `{controller, now_ms, uptime_ms, state:"STARTING|ACTIVE|HOLD", hold_reason, supervision:"HAM|interne", patient:{ok,pid,restarts,age_ms,hr,spo2,sys,dia,alert,stable_ms}, robot:{ok,pid,restarts,last_recovery_ms,mode:"IDLE|MOVING|DISPENSING|HOLD",hold_cause,x,y,tx,ty,dispensed_ml,uptime_ms}, ai:{active,chaos,last_ms,accepted,rejected}, latency:{n,last_us,min_us,avg_us,max_us}, limits:{ws,forbidden,station,home,speed_max,dose_max,dose_window,stale_ms}, last_seq, events:[{seq,t_ms,level,src,msg}], proposals:[{t_ms,cmd,x,y,speed,dose_ml,source,rationale,verdict:{accepted,rule,reason}}]}` |
| `POST /api/proposal` | `{cmd,x,y,speed,dose_ml,basis_ms,source,rationale}` → `{accepted,rule,reason}` |
| `POST /api/inject` | `{op: DESAT|CRASH_ROBOT|HANG_ROBOT|CRASH_MONITOR|HANG_MONITOR|RESUME|HOLD|AI_CHAOS_ON|AI_CHAOS_OFF}` → verdict |

Limite : c'est du **sondage HTTP** avec une connexion par requête. Pour Unity on veut un flux poussé, sur une connexion
persistante, ce qui permet aussi de détecter une perte de communication côté Unity.

---

## 3. Architecture cible

```
QNX (cerveau + sécurité, inchangé)          TCP/IP, JSON (1 message par ligne)        Unity 6 (visualisation)
mg_monitor → mg_controller → mg_robot       ┌──────────────────────────────┐          QnxNetworkClient (thread)
              ▲  validateur, HAM           │ mg_gateway                   │  ──────▶   ConcurrentQueue
              │                             │  :8080 HTTP (web, IA, inchangé)│          → MessageDispatcher (Update)
              └──── MsgSend ────────────────│  :9090 TCP NDJSON (nouveau)   │  ◀──────   → SafetyManager → RobotController
                                            └──────────────────────────────┘                     → UI
```

Principe conservé : **« l'IA propose, QNX décide »**, et Unity ne décide rien de plus permissif que QNX.
Unity ajoute seulement une **sécurité locale plus stricte** (son propre chien de garde) : en cas de doute, Unity se met en SAFE_HOLD
même si QNX n'a rien dit. Jamais l'inverse.

### 3.1 Arborescence proposée (adaptée de la vôtre)

```
Assets/Scripts/
  Robot/
    RobotMovement.cs        (EXISTANT, réutilisé tel quel ou presque)
    RobotArm.cs             (EXISTANT)
    RobotGripper.cs         (EXISTANT)
    IRobotActuators.cs      interfaces IDrive / IArm / IGripper (Stop, SetLocked, …)
    RobotAdapters.cs        adaptateurs qui enveloppent vos 3 scripts sans les réécrire
    RobotController.cs      orchestre : état robot, cibles QNX, verrouillage sécurité
    WorkspaceMapper.cs      conversion mm QNX (400×300) ↔ coordonnées monde Unity
  Communication/
    QnxMessage.cs           classes JSON [Serializable] (enveloppe + chaque type)
    IQnxLink.cs             interface commune réseau / simulation
    QnxNetworkClient.cs     client TCP, thread de réception, reconnexion, file thread-safe
    SimulationMode.cs       QNX simulé dans Unity (moniteur, contrôleur, règles principales)
    MessageDispatcher.cs    vide la file dans Update() et publie des événements C#
  Safety/
    SafetyManager.cs        machine d'états, PRIORITÉ ABSOLUE, autorisation de reprise
    WatchdogMonitor.cs      délai sans message, données trop vieilles, voyants processus
    EmergencyStop.cs        bouton + touche (Échap) d'arrêt d'urgence local
  UI/
    DashboardManager.cs     voyants, uptime, mesures, adresse QNX
    PatientVitalsUI.cs      FC, SpO₂, PA, seuils, mini-courbes (petit Graphic UI maison, sans paquet externe)
    AlertManager.cs         bandeau rouge plein écran SAFE_HOLD / E-STOP + raison
    RobotStatusUI.cs        état robot, mode, position, pince
    EventLogUI.cs           journal (80 lignes) + frise 2 min
    ProposalsUI.cs          tableau propositions/décisions + formulaire de proposition manuelle
    FaultInjectionUI.cs     boutons de scénarios et pannes, arrêt / reprise opérateur
  Environment/
    MedicalBox.cs           objet saisissable (déjà détecté par RobotGripper ? à confirmer)
    HospitalZones.cs        zone interdite, poste de perfusion, repos (gizmos + visuel)
```

`QnxNetworkClient` et `SimulationMode` implémentent la **même interface `IQnxLink`** : le reste du code ne sait pas s'il parle à QNX ou
au simulateur. Un simple choix dans l'Inspector (`Mode : Simulation | QNX`) bascule de l'un à l'autre.

### 3.2 États du robot côté Unity et correspondance avec QNX

| État Unity | Origine | Règle |
|---|---|---|
| `IDLE` | QNX `ACTIVE` + robot `IDLE` | commandes autorisées |
| `MOVING` | robot `MOVING` (ordre QNX) **ou** déplacement clavier | |
| `ARM_ACTIVE` | bras en mouvement (E/A) | local Unity |
| `GRIPPING` | pince fermée sur un objet | local Unity |
| `DELIVERING` | robot `DISPENSING` (QNX) **ou** transport de MedicalBox | |
| `WARNING` | `patient.alert == 1`, ou données vieilles > 300 ms | mouvement autorisé, **manipulation (pince) interdite** |
| `SAFE_HOLD` | QNX `HOLD` (raison = `hold_reason`) **ou** chien de garde Unity (perte TCP, données > 500 ms, processus QNX `ok:false`, alerte critique) | tout gelé, reprise explicite requise |
| `EMERGENCY_STOP` | bouton/touche d'arrêt local ou « Arrêt opérateur » | idem SAFE_HOLD, reprise opérateur uniquement |

Priorité stricte (du plus fort au plus faible) : **EMERGENCY_STOP > SAFE_HOLD > WARNING > commandes réseau > commandes clavier**.
Implémentation : `SafetyManager` est le seul à pouvoir déverrouiller `RobotController` ; il s'exécute en premier
(`[DefaultExecutionOrder(-100)]`), et l'entrée en SAFE_HOLD se fait dans la même frame que la détection :
1) `IDrive.Stop()` + vitesses à 0, 2) `IArm.Freeze()`, 3) `IGripper.SetLocked(true)` (la pince garde l'objet, n'en prend pas d'autre),
4) état `SAFE_HOLD`, 5) bandeau rouge, 6) raison affichée, 7) reprise uniquement par le bouton « Reprise » qui envoie
`RESUME` à QNX (soumis aux règles R4/R5) ; en mode simulation, mêmes règles reproduites localement.

### 3.3 Correspondance web → Unity

| Fonction web | Script Unity | Composant UI |
|---|---|---|
| F1, F2 | `AlertManager`, `SafetyManager` | Panel bandeau haut (TMP), panel rouge plein écran |
| F3, F4, F8, F19 | `DashboardManager` | 5 `Image` LED + TMP, tableau TMP |
| F5, F6, F7 | `PatientVitalsUI` | TMP + courbe (UI `Graphic` personnalisé) |
| F9 | `HospitalZones`, `WorkspaceMapper` | sprites de la scène (lit, visage, perfusion, repos) |
| F10, F11 | `RobotController` + vos scripts, `RobotStatusUI` | le vrai robot animé, `SpriteRenderer` teinté selon l'état, halo HOLD pulsant |
| F12, F13 | `ProposalsUI` + `WorkspaceMapper` | marqueurs dans la scène, clic souris → x,y mm |
| F14 | `FaultInjectionUI` | Buttons |
| F15, F18 | `ProposalsUI` | TMP_Dropdown, TMP_InputField, ScrollView |
| F16, F17 | `EventLogUI` | ScrollView + frise (RawImage/Texture2D) |

Rien n'est supprimé : les 19 fonctions ont une destination.

---

## 4. Protocole TCP/JSON proposé (Unity ↔ passerelle QNX)

- Port **9090**, TCP, **une ligne JSON par message** (NDJSON, `\n`). Simple à lire en C et en C#.
- Chaque message a `"type"` et `"t_ms"` (horloge contrôleur).
- QNX → Unity, poussé à **10 Hz** (+ immédiatement sur changement d'état) :

```json
{"type":"heartbeat","t_ms":123456,"seq":812}
{"type":"robot_state","state":"SAFE_HOLD","reason":"Communication timeout","qnx_state":"HOLD","mode":"HOLD","x":120.0,"y":80.0,"tx":200,"ty":120,"ok":true,"pid":4101,"restarts":1,"dispensed_ml":1.0}
{"type":"patient_vitals","hr":72,"spo2":97,"sys":120,"dia":80,"alert":0,"age_ms":40,"stable_ms":15000,"ok":true,"pid":4099}
{"type":"safety_alert","severity":"CRITICAL","message":"Patient monitoring data unavailable","rule":"R2"}
{"type":"robot_command","command":"MOVE","x":200,"y":120,"speed":80}
{"type":"system_status","supervision":"HAM","uptime_ms":...,"ai":{...},"latency":{...},"limits":{...}}
{"type":"event","seq":57,"level":2,"src":"ctrl","msg":"HOLD : ..."}
{"type":"proposal_log","cmd":"MOVE","source":"ia","accepted":false,"rule":"R6","reason":"...","rationale":"..."}
```

- Unity → QNX :

```json
{"type":"hello","client":"unity","version":1}
{"type":"heartbeat","t_ms":...}
{"type":"operator_command","op":"HOLD|RESUME|DESAT|CRASH_ROBOT|...","id":17}
{"type":"proposal","id":18,"cmd":"MOVE","x":200,"y":120,"speed":80,"dose_ml":0,"source":"unity"}
```
réponse : `{"type":"verdict","id":18,"accepted":true,"rule":"OK","reason":"..."}`

### Modification côté QNX (gateway.c uniquement)
- Ajout d'un second socket d'écoute `--unity-port 9090` dans `mg_gateway`, **à la même priorité basse (10)** : Unity ne peut pas retarder
  le chemin critique moniteur → contrôleur → robot.
- Un thread par client Unity : toutes les 100 ms il appelle le même `MG_MSG_GET_STATE` que `/api/state`, découpe la réponse en messages
  typés ci-dessus, émet `safety_alert` sur transition (ACTIVE→HOLD, `monitor_ok`/`robot_ok` à false, `alert` 2) et lit les lignes entrantes
  (`operator_command` → `MG_MSG_INJECT`, `proposal` → `MG_MSG_PROPOSAL`).
- **Aucun changement** dans `mg_proto.h`, le contrôleur, le robot, le moniteur ni le validateur. L'interface web et `ai_service.py`
  continuent de fonctionner en parallèle sur le port 8080 (utile pour la démo et comme repli).

---

## 5. Points à trancher avant d'écrire le code

1. **Qui possède la position du robot ?** QNX simule un **bras 2D fixe** dans un espace 400 × 300 mm ; votre robot Unity est **mobile** (roues)
   avec bras et pince. Proposition : *jumeau numérique*. Quand QNX envoie un MOVE validé, Unity conduit le robot vers le point (mm → monde via
   `WorkspaceMapper`) ; le clavier (ZQSD, E/A, Espace) reste disponible **uniquement** quand l'état est IDLE/MOVING/ARM_ACTIVE et que QNX est ACTIVE.
   `DISPENSE` au poste de perfusion = « livrer la MedicalBox au poste ». Plus tard on pourra ajouter `GRIP`/`RELEASE` comme commandes validées par QNX.
2. **Vos scripts existants** : je n'y ai pas accès. Pour les envelopper proprement, j'ai besoin de `RobotMovement.cs`, `RobotArm.cs`,
   `RobotGripper.cs` (noms des champs vitesse/angle, méthodes d'ouverture/fermeture, comment l'objet est attaché). Sans eux, l'adaptateur les
   verrouille en désactivant le composant (`enabled = false`) et en remettant le `Rigidbody2D` à zéro, ce qui marche mais est moins fin.
3. **Vue 2D** : la rotation Q/D suggère une **vue de dessus**. C'est bien ça (et pas une vue de côté) ? Ça change le mapping des coordonnées.
4. **Versions** : TextMeshPro (inclus dans Unity 6 via `com.unity.ugui`) et l'**Input System** ou l'ancien `Input.GetKey` ? Je suppose l'ancien
   `Input` si vos scripts utilisent `Input.GetKey`.

---

## 6. Plan de livraison progressif (après votre accord)

1. **Étape 2** — `Communication/` + `Safety/` + `SimulationMode` + `RobotController`/adaptateurs → robot qui se met en SAFE_HOLD en simulation.
2. **Étape 3** — `UI/` (tableau de bord, alertes, journal, propositions, pannes) + guide Inspector détaillé.
3. **Étape 4** — modification `gateway.c` (port 9090) + test bout en bout avec `run_sim.sh` puis QNX.

Chaque étape est livrée dans `/mnt/project-files/mediguard/unity/` avec un guide « où attacher quel script, quelles références relier ».

*Démonstration logicielle, pas un dispositif médical certifié.*
