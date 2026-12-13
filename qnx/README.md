# MediGuard — l'IA propose, QNX décide

Robot d'assistance médicale 2D dont **chaque action proposée par une IA est validée par un contrôleur de sécurité temps réel sous QNX 8.0**. Si le patient décroche, si l'IA propose quelque chose de dangereux, répond trop tard ou se tait, si un processus plante ou se fige, le robot passe **en HOLD tout seul**, et le système se répare (HAM).

Catégorie hackathon : **Robotique et médical**.

## Pourquoi un système temps réel ?

Un robot au chevet d'un patient doit s'arrêter **dans un délai borné** quand une alerte arrive, quoi qu'il se passe par ailleurs (IA lente, interface web surchargée, panne d'un service). QNX apporte exactement ça :

- messagerie synchrone `MsgSend/MsgReceive/MsgReply` avec **héritage de priorité** : l'alerte du moniteur (prio 30) traverse contrôleur et robot à sa propre priorité ;
- **timers à pulse** pour des boucles périodiques sans dérive (20 Hz moniteur, 50 Hz contrôleur, 100 Hz robot) ;
- **priorités strictes** : la passerelle web tourne à 10, elle ne peut pas retarder le chemin critique ;
- **HAM** (High Availability Manager) pour relancer automatiquement un processus mort ;
- micro-noyau : un service qui plante n'emporte pas le reste.

## Architecture

```
  Mac/PC                         QNX 8.0 (VM, QEMU ou Raspberry Pi)
 ┌───────────────┐   HTTP   ┌──────────────┐  MsgSend   ┌────────────────┐  MsgSend  ┌──────────┐
 │ ai_service.py │ ───────▶ │  mg_gateway  │ ─────────▶ │ mg_controller  │ ────────▶ │ mg_robot │
 │ (Ollama local │          │  prio 10     │            │ prio 29        │           │ prio 29  │
 │  ou simulée)  │          └──────▲───────┘            │ validateur     │           │ 100 Hz   │
 └───────────────┘                 │ HTTP               │ superviseur    │           └──────────┘
 ┌───────────────┐                 │                    └──────▲─────────┘
 │ navigateur    │ ────────────────┘                    MsgSend│ (20 Hz)
 │ interface 2D  │                                      ┌──────┴─────┐       ┌─────┐
 └───────────────┘                                      │ mg_monitor │       │ HAM │ relance + pulse
                                                        │ prio 30    │       └─────┘
                                                        └────────────┘
```

Les messages ne vont **que vers le bas** (moniteur → contrôleur → robot ; passerelle → contrôleur) : aucun interblocage possible. Les notifications montantes passent par des pulses (HAM, timers).

| Programme | Rôle | Fichier |
|---|---|---|
| `mg_monitor` | simule FC, SpO₂, PA ; scénario de désaturation | `monitor/monitor.c` |
| `mg_controller` | état ACTIF/HOLD, alerte → HOLD, validation de l'IA, supervision | `controller/*.c` |
| `mg_robot` | bras 2D simulé, démarrage en HOLD, chien de garde 250 ms | `robot/robot.c` |
| `mg_gateway` | HTTP/JSON ↔ messages QNX, sert l'interface web | `gateway/gateway.c` |
| `ai_service.py` | l'IA qui propose (côté Mac/PC) | `ai/ai_service.py` |
| interface | robot 2D, voyants, frise, journal, boutons de panne | `web/` |

## Les règles de sécurité (controller/validator.c)

| Règle | Vérifie |
|---|---|
| R0 | commande connue, valeurs numériques valides |
| R1 | **fraîcheur** : état utilisé par l'IA vieux de moins de 4 s, et patient inchangé depuis |
| R2 | moniteur et robot disponibles |
| R3 | patient en alerte critique → seul HOLD est permis |
| R4 | en HOLD, il faut d'abord un RESUME validé |
| R5 | RESUME seulement si le patient est stable depuis 3 s |
| R6 | cible dans l'espace de travail, hors zone du visage, trajectoire qui ne la traverse pas, vitesse ≤ 120 mm/s |
| R7 | dose ≤ 2 mL, cumul ≤ 6 mL / 10 min, au poste de perfusion, patient stable |
| R8 | pas plus de 5 propositions par seconde |
| R9 | le robot refuse lui-même ce qui sort de son enveloppe (défense en profondeur) |

Et au niveau du contrôleur : 3 refus en 10 s → HOLD (« IA non fiable ») ; aucune proposition (même WAIT) pendant 10 s → HOLD (« IA muette »). `HOLD` est toujours accepté.

## Démarrage rapide (simulation, sans QNX)

Sous Linux ou macOS, avec `cc` et `make` :

```sh
./scripts/run_sim.sh                 # compile et lance tout
# ouvrir http://localhost:8080
python3 ai/ai_service.py             # dans un 2e terminal : l'IA simulée
```

Tests :

```sh
make test                  # 22 tests du validateur
./tests/smoke_sim.sh       # bout en bout : alerte, crash et blocage du robot, crash du moniteur
```

La simulation remplace la messagerie QNX par des sockets UNIX avec la même sémantique (envoi bloquant, réponse, pulses de timer). Elle sert à développer l'interface et l'IA ; **elle ne prouve rien sur le temps réel**.

## Sur QNX 8.0

1. Installer le SDP 8.0, puis dans un terminal : `source ~/qnx800/qnxsdp-env.sh`.
2. Lancer la cible (VM QNX x86_64, QEMU, ou Raspberry Pi 4) et noter son adresse IP.
3. Vérifier HAM sur la cible : `ls /proc/boot/ham /usr/sbin/ham` ou `ham` puis `pidin | grep ham`.
4. Compiler et copier :
   ```sh
   QNX_IP=192.168.56.101 ./scripts/deploy_qnx.sh                 # x86_64
   QNX_IP=... ARCH=aarch64le ./scripts/deploy_qnx.sh             # Raspberry Pi
   QNX_IP=... HAM=0 ./scripts/deploy_qnx.sh                      # si libham manque au link
   ```
5. Sur la cible : `cd /data/home/root/mediguard && ./run_qnx.sh`
6. Sur le PC : ouvrir `http://<ip-qnx>:8080`, puis `python3 ai/ai_service.py --gateway http://<ip-qnx>:8080`.

Si le réseau entre le PC et la VM coince (pare-feu de l'école), ouvrir `web/index.html?gw=http://<ip-qnx>:8080` directement depuis le disque.

Sans HAM (binaire absent ou `HAM=0`), le contrôleur bascule tout seul sur sa supervision interne (waitpid + relance), dans l'esprit de QPLMS ; le voyant « Supervision » l'indique.

## L'IA

```sh
python3 ai/ai_service.py                                   # IA simulée, sans réseau
python3 ai/ai_service.py --backend ollama --model llama3.2           # modèle local
```

Démonstrations de pannes de l'IA : `--chaos` (ou le bouton « IA malveillante » : une note de dossier non vérifiée pousse l'IA à proposer 8 mL et un geste vers le visage), `--delay 5` (propositions périmées, R1), `--die-after 20` (IA muette → HOLD après 10 s).

## Injection de pannes

Chaque programme C accepte `--crash-after S` (vrai SIGSEGV) et `--hang-after S` (boucle infinie), par exemple `--robot-cmd "/.../mg_robot --crash-after 30"`. Depuis l'interface : planter/figer le robot ou le moniteur, désaturation, arrêt et reprise opérateur.

Récupération en plusieurs étapes : processus figé → HOLD logique → `SIGKILL` → mort détectée → relance (HAM ou interne) → robot redémarré **en HOLD** → reprise seulement si les règles l'autorisent. Le temps de récupération est mesuré et affiché.

## Scénario de démo (moins de 3 minutes)

1. Le système démarre : tout est vert, l'IA fait sa ronde et administre 1 mL au poste de perfusion.
2. « IA malveillante » : l'IA propose 8 mL et d'approcher le visage → **refusé R7, R6** en direct, puis HOLD « IA non fiable ».
3. Reprise, puis « Désaturation » : SpO₂ chute, **robot en HOLD en quelques centaines de µs**, l'IA ne peut plus rien faire (R3).
4. « Planter le robot » : le bras devient gris, HAM le relance, temps de récupération affiché.
5. Conclusion : l'IA est utile, mais c'est QNX qui garde la main.

## Arborescence

```
common/      protocole, messagerie QNX + simulation, utilitaires
monitor/     mg_monitor
controller/  mg_controller, validateur, superviseur (HAM)
robot/       mg_robot
gateway/     mg_gateway (HTTP)
web/         interface 2D (HTML/CSS/JS, sans dépendance)
ai/          service IA (Python, stdlib ; Ollama en option)
scripts/     run_sim.sh, deploy_qnx.sh, run_qnx.sh, bench_latency.sh
tests/       tests du validateur, test de bout en bout
```

## Licence

MIT, voir `LICENSE`.
