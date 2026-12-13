#!/bin/sh
# MediGuard - compile pour QNX et copie sur la cible (à exécuter sur le PC hôte).
#   source ~/qnx800/qnxsdp-env.sh
#   QNX_IP=192.168.56.101 ./scripts/deploy_qnx.sh            (x86_64, VM/QEMU)
#   QNX_IP=... ARCH=aarch64le ./scripts/deploy_qnx.sh        (Raspberry Pi 4)
#   HAM=0 ...                                                 (sans libham)
set -e
cd "$(dirname "$0")/.."
: "${QNX_IP:?définir QNX_IP=adresse de la cible}"
ARCH=${ARCH:-x86_64}
HAM=${HAM:-1}
DEST=${DEST:-/data/home/root/mediguard}
make clean >/dev/null
make qnx ARCH="$ARCH" HAM="$HAM"
ssh root@"$QNX_IP" "mkdir -p $DEST/web"
scp build/qnx-"$ARCH"/mg_* scripts/run_qnx.sh root@"$QNX_IP":"$DEST"/
scp web/* root@"$QNX_IP":"$DEST"/web/
echo "Copié dans $DEST. Sur la cible : cd $DEST && ./run_qnx.sh"
