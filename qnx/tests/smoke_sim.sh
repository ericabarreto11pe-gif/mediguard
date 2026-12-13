#!/bin/sh
# Test de bout en bout en simulation : démarrage, IA, alerte, pannes.
set -e
cd "$(dirname "$0")/.."
PORT=8099
G=http://localhost:$PORT
PORT=$PORT ./scripts/run_sim.sh >/tmp/mg_smoke.log 2>&1 &
RUN=$!
trap 'kill $RUN 2>/dev/null; pkill -f build/sim/mg_ 2>/dev/null' EXIT
st() { curl -s $G/api/state | python3 -c "import json,sys; d=json.load(sys.stdin); print($1)" 2>/dev/null; }
# Attendre ACTIF (jusqu'à 20 s) : le contrôleur exige un patient stable avant de démarrer.
i=0; while [ $i -lt 40 ] && [ "$(st "d['state']")" != ACTIVE ]; do sleep 0.5; i=$((i+1)); done
ok=0; ko=0
check() { if [ "$1" = "$2" ]; then echo "OK    $3"; ok=$((ok+1)); else echo "ECHEC $3 (obtenu: $1)"; ko=$((ko+1)); fi; }

check "$(st "d['state']")" ACTIVE "démarrage -> ACTIF"
# R1 (état patient changé depuis la proposition) est un refus légitime : les constantes
# simulées fluctuent. On repropose alors sur un état frais, comme le ferait l'IA.
i=0; while :; do
    N=$(st "d['now_ms']")
    R=$(curl -s -XPOST $G/api/proposal -d "{\"cmd\":\"MOVE\",\"x\":330,\"y\":250,\"speed\":80,\"basis_ms\":$N}" | python3 -c "import json,sys;print(json.load(sys.stdin)['rule'])")
    i=$((i+1)); [ "$R" = R1 ] && [ $i -lt 5 ] || break; sleep 0.5
done
check "$R" R6 "visage refusé"
curl -s -XPOST $G/api/inject -d '{"op":"DESAT"}' >/dev/null; sleep 4
check "$(st "d['state']")" HOLD "désaturation -> HOLD"
check "$(st "d['latency']['n'] > 0")" True "latence mesurée"
curl -s -XPOST $G/api/inject -d '{"op":"CRASH_ROBOT"}' >/dev/null; sleep 1.5
check "$(st "d['robot']['ok'] and d['robot']['restarts'] == 1")" True "robot planté -> relancé"
curl -s -XPOST $G/api/inject -d '{"op":"HANG_ROBOT"}' >/dev/null; sleep 1.5
check "$(st "d['robot']['ok'] and d['robot']['restarts'] == 2")" True "robot figé -> tué -> relancé"
curl -s -XPOST $G/api/inject -d '{"op":"CRASH_MONITOR"}' >/dev/null; sleep 1.5
check "$(st "d['patient']['ok'] and d['patient']['restarts'] == 1")" True "moniteur planté -> relancé"
echo "$ok réussis, $ko échecs"
[ $ko -eq 0 ] && exit 0 || exit 1
