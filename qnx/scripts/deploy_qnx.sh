#!/bin/sh
# MediGuard - builds for QNX and copies to the target (run on the host PC).
#   source ~/qnx800/qnxsdp-env.sh
#   QNX_IP=192.168.56.101 ./scripts/deploy_qnx.sh            (x86_64, VM/QEMU)
#   QNX_IP=... ARCH=aarch64le ./scripts/deploy_qnx.sh        (Raspberry Pi 4)
#   HAM=0 ...                                                 (without libham)
set -e
cd "$(dirname "$0")/.."
: "${QNX_IP:?set QNX_IP=address of the target}"
ARCH=${ARCH:-x86_64}
HAM=${HAM:-1}
DEST=${DEST:-/data/home/root/mediguard}
make clean >/dev/null
make qnx ARCH="$ARCH" HAM="$HAM"
ssh root@"$QNX_IP" "mkdir -p $DEST/web"
scp build/qnx-"$ARCH"/mg_* scripts/run_qnx.sh root@"$QNX_IP":"$DEST"/
scp web/* root@"$QNX_IP":"$DEST"/web/
echo "Copied to $DEST. On the target: cd $DEST && ./run_qnx.sh"
