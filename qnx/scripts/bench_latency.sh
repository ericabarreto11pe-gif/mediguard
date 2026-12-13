#!/bin/sh
# MediGuard - mesure comparative de la latence alerte -> robot en HOLD.
# Déclenche N désaturations (≈ 16 s chacune) puis affiche les statistiques.
#   GW=http://192.168.56.101:8080 N=10 ./scripts/bench_latency.sh
# Pour comparer : relancer avec le moniteur en priorité basse
# (--monitor-cmd ".../mg_monitor --prio 5") et une charge CPU
# (mg_gateway --cpu-load 4) : les chiffres sont comparatifs, pas des garanties.
GW=${GW:-http://localhost:8080}
N=${N:-5}
i=1
while [ $i -le $N ]; do
    echo "désaturation $i/$N"
    curl -s -XPOST "$GW/api/inject" -d '{"op":"DESAT"}' >/dev/null
    sleep 16
    curl -s -XPOST "$GW/api/inject" -d '{"op":"RESUME"}' >/dev/null
    i=$((i + 1))
done
curl -s "$GW/api/state" | python3 -c '
import json, sys
L = json.load(sys.stdin)["latency"]
print(f"n={L[\"n\"]}  min={L[\"min_us\"]} us  moy={L[\"avg_us\"]} us  max={L[\"max_us\"]} us")'
