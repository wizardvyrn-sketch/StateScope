#!/bin/bash
# S-13（C#）: run.sh と同じ環境で、dotnet の確かめ（dotnet/）を流す
set -u
cd "$(dirname "$0")"
PY=${PY:-/usr/bin/python3.12}
export NO_AT_BRIDGE=0 GTK_MODULES=gail:atk-bridge
Xvfb :98 -screen 0 1280x800x24 >/dev/null 2>&1 &
XV=$!
export DISPLAY=:98
sleep 0.5
dbus-run-session -- bash -c "
  /usr/libexec/at-spi-bus-launcher --launch-immediately >/dev/null 2>&1 &
  sleep 0.5
  $PY target_app.py > /tmp/s13-target.log 2>&1 &
  T=\$!
  sleep 1.5
  dotnet dotnet/bin/Debug/net10.0/S13Dbus.dll target_app.py
  kill \$T 2>/dev/null
" 2>&1 | grep -v 'fd limit'
kill $XV 2>/dev/null
