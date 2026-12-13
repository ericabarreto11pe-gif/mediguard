#!/bin/sh
# MediGuard - lancement sur la cible QNX 8.0 (à exécuter SUR la cible, en root).
#   ./run_qnx.sh            supervision par HAM si disponible
#   ./run_qnx.sh --no-ham   force le repli interne
# Les fichiers sont attendus dans le dossier de ce script (voir deploy_qnx.sh).
D=$(cd "$(dirname "$0")" && pwd)
cd "$D" || exit 1

# 1. HAM : le démarrer s'il est présent mais pas lancé
if [ "$1" != "--no-ham" ]; then
    if pidin -f a | grep -q '[h]am'; then
        echo "HAM already running"
    elif command -v ham >/dev/null 2>&1; then
        echo "Starting HAM"; ham; sleep 1
    else
        echo "HAM not found on this image: using internal supervision"
    fi
fi

# 2. Contrôleur (priorité 29) : lance et supervise robot et moniteur
./mg_controller $1 \
    --robot-cmd "$D/mg_robot" \
    --monitor-cmd "$D/mg_monitor" &
sleep 1

# 3. Passerelle (priorité basse 10) : web :8080 + lien Unity :9090
./mg_gateway --port 8080 --unity-port 9090 --www "$D/web" &
sleep 1

echo ""
echo "Priorities (prio column):"
pidin -f anp | grep mg_
echo ""
echo "Published servers:"
ls /dev/name/local/ | grep mediguard
echo ""
echo "Web UI : http://<target-ip>:8080   (ifconfig shows the IP)"
echo "Unity  : set QnxNetworkClient Host = <target-ip>, Port = 9090 (Unity connects to QNX)"
wait
