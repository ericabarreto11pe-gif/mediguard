#!/bin/sh
F=/system/etc/startup/post_startup.sh
if grep -q mediguard $F; then echo DEJA_PRESENT; exit 0; fi
[ -f $F.orig ] || cp -p $F $F.orig
awk '/^exit 0/ {
  print "# MediGuard : demarrage automatique (controleur + passerelle Unity :9090)"
  print "if [ -x /data/home/root/mediguard/run_qnx.sh ]; then"
  print "    /data/home/root/mediguard/run_qnx.sh --no-ham > /tmp/mediguard.log 2>&1 < /dev/null &"
  print "fi"
  print ""
} { print }' $F.orig > /tmp/ps.new && cp /tmp/ps.new $F && chmod 555 $F
echo ----; tail -8 $F