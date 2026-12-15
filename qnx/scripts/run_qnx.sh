#!/bin/sh
# MediGuard - start on the QNX 8.0 target (run ON the target, as root).
#   ./run_qnx.sh            HAM supervision if available
#   ./run_qnx.sh --no-ham   forces the internal fallback
# The files are expected in this script's folder (see deploy_qnx.sh).
D=$(cd "$(dirname "$0")" && pwd)
cd "$D" || exit 1

# 1. HAM: start it if it is installed but not running
if [ "$1" != "--no-ham" ]; then
    if pidin -f a | grep -q '[h]am'; then
        echo "HAM already running"
    elif command -v ham >/dev/null 2>&1; then
        echo "Starting HAM"; ham; sleep 1
    else
        echo "HAM not found on this image: using internal supervision"
    fi
fi

# 2. Controller (priority 29): starts and supervises the robot and the monitor
./mg_controller $1 \
    --robot-cmd "$D/mg_robot" \
    --monitor-cmd "$D/mg_monitor" &
sleep 1

# 3. Gateway (low priority 10): web :8080 + Unity link :9090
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
