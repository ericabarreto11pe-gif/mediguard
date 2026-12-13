# Connecter Unity (PC Windows) a MediGuard (VM QNX)

Important : c'est **Unity qui se connecte a QNX**, pas l'inverse.
La passerelle QNX ecoute sur le port TCP 9090 ; Unity (QnxNetworkClient) s'y connecte.
Donc dans Unity il faut mettre l'IP de la **VM QNX** (192.168.56.101), pas celle du PC.

## 1. Sur QNX : lancer MediGuard
    cd /data/home/root/mediguard
    ./run_qnx.sh
Au demarrage, la passerelle affiche l'IP a mettre dans Unity :
    gateway Unity link:   192.168.56.101  (interface ...), Port 9090

## 2. Sur Windows : verifier que le port est joignable (PowerShell)
    ping 192.168.56.101
    Test-NetConnection 192.168.56.101 -Port 9090
Il faut voir `TcpTestSucceeded : True`. Sinon : la VM n'est pas sur l'adaptateur
VirtualBox "Host-Only", ou mg_gateway n'est pas lance.
Pas de regle de pare-feu Windows a ajouter : la connexion part du PC (sortante).

## 3. Dans Unity
- Objet avec **MessageDispatcher** : Mode = **Qnx**
- Composant **QnxNetworkClient** : Host = **192.168.56.101**, Port = **9090**
- Edit > Project Settings > Player > Resolution and Presentation :
  cocher **Run In Background** (sinon Unity se fige quand on clique dans la VM,
  et QNX passe en SAFE_HOLD regle C1).
- Appuyer sur **Play**. La console Unity doit afficher
  `[MediGuard] Connected to QNX gateway 192.168.56.101:9090`.
  Cote QNX : `Unity connection from 192.168.56.1` puis `Unity connected`.

Option sans toucher la scene : variable d'environnement Windows
`MEDIGUARD_QNX_HOST=192.168.56.101` (relancer Unity Hub apres l'avoir definie),
ou pour un build : `MediGuard.exe -qnxHost 192.168.56.101 -qnxPort 9090`.

## Messages de deconnexion
- `Unity disconnected (closed by Unity: Play stopped or Unity closed)` :
  normal quand on arrete Play.
- `Unity disconnected (Unity closed the connection (Play stopped?) ...)` : idem.
- `Unity disconnected (Unity stopped reading for 200 ms ...)` : Unity fige
  (editeur en pause, Run In Background decoche).
Unity se reconnecte tout seul des que Play est relance.
