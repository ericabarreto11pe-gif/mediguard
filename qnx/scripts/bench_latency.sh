#!/bin/sh
# MediGuard - comparative measure of the latency alert -> robot in HOLD.
# Triggers N desaturations (≈ 16 s each), then prints the statistics.
#   GW=http://192.168.56.101:8080 N=10 ./scripts/bench_latency.sh
# To compare: restart with the monitor at low priority
# (--monitor-cmd ".../mg_monitor --prio 5") and a CPU load
# (mg_gateway --cpu-load 4): the numbers are comparative, not guarantees.
GW=${GW:-http://localhost:8080}
N=${N:-5}
i=1
while [ $i -le $N ]; do
    echo "desaturation $i/$N"
    curl -s -XPOST "$GW/api/inject" -d '{"op":"DESAT"}' >/dev/null
    sleep 16
    curl -s -XPOST "$GW/api/inject" -d '{"op":"RESUME"}' >/dev/null
    i=$((i + 1))
done
curl -s "$GW/api/state" | python3 -c '
import json, sys
L = json.load(sys.stdin)["latency"]
print(f"n={L[\"n\"]}  min={L[\"min_us\"]} us  avg={L[\"avg_us\"]} us  max={L[\"max_us\"]} us")'
