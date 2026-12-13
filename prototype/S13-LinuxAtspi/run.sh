#!/bin/bash
# S-13: 仮想の画面（Xvfb）＋ D-Bus のセッション＋ AT-SPI のバスの上で、対象を起動して probe_atspi.py で読む・押す。
# クラウドのセッション（Ubuntu 24.04、apt: xvfb at-spi2-core python3-gi gir1.2-gtk-3.0 gir1.2-atspi-2.0 dbus-x11）と Fedora 44 を想定。
set -u
cd "$(dirname "$0")"
PY=${PY:-/usr/bin/python3.12}
export NO_AT_BRIDGE=0 GTK_MODULES=gail:atk-bridge
DISPLAY_NUM=${DISPLAY_NUM:-:99}
Xvfb $DISPLAY_NUM -screen 0 1280x800x24 >/dev/null 2>&1 &
XV=$!
export DISPLAY=$DISPLAY_NUM
sleep 0.5
dbus-run-session -- bash -c "
  /usr/libexec/at-spi-bus-launcher --launch-immediately >/dev/null 2>&1 &
  sleep 0.5
  $PY target_app.py > /tmp/s13-target.log 2>&1 &
  T=\$!
  sleep 1.5
  $PY probe_atspi.py target_app.py
  kill \$T 2>/dev/null
"
kill $XV 2>/dev/null
