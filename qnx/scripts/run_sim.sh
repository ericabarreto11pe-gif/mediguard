#!/bin/sh
# MediGuard - starts the whole chain in simulation (Linux/macOS, without QNX).
#   ./scripts/run_sim.sh            then open http://localhost:8080
#   PORT=9000 ./scripts/run_sim.sh
# The controller itself starts and supervises the robot and the monitor.
set -e
cd "$(dirname "$0")/.."
make -s sim
B=build/sim
PORT=${PORT:-8080}
mkdir -p /tmp/mediguard
rm -f /tmp/mediguard/*.sock

cleanup() {
    kill $GW $CTRL 2>/dev/null || true
    sleep 0.3
    pkill -f "$B/mg_robot" 2>/dev/null || true
    pkill -f "$B/mg_monitor" 2>/dev/null || true
}
trap cleanup INT TERM EXIT

"$B/mg_controller" \
    --robot-cmd "$PWD/$B/mg_robot" \
    --monitor-cmd "$PWD/$B/mg_monitor" &
CTRL=$!
sleep 0.5
"$B/mg_gateway" --port "$PORT" --www web &
GW=$!

echo ""
echo "  MediGuard (simulation): http://localhost:$PORT"
echo "  AI: python3 ai/ai_service.py --gateway http://localhost:$PORT"
echo "  Ctrl+C to stop everything."
echo ""
wait $CTRL
