#!/bin/bash
# S-16: 仮想の画面・D-Bus・AT-SPI の上で対象(引数 1 の後ろ、"--" まで)を起動し、"--" の後のコマンドを流す。
# 例: run.sh /opt/statescope-qt/bin/python big_widgets.py 500 -- dotnet/bin/Debug/net10.0/S16 bench 5
#     コマンドの中の {pid} は対象の PID に置き換える
set -u
cd "$(dirname "$0")"
target=(); while [ $# -gt 0 ] && [ "$1" != "--" ]; do target+=("$1"); shift; done; shift
export CMD="$*"
export QT_LINUX_ACCESSIBILITY_ALWAYS_ON=1 QT_ACCESSIBILITY=1 QT_QPA_PLATFORM=xcb
../../scripts/linux-session.sh -- bash -c '
  "$@" > /tmp/s16-target.log 2>&1 & T=$!
  for i in $(seq 1 150); do grep -q ready /tmp/s16-target.log 2>/dev/null && break; sleep 0.1; done
  sleep 1
  eval "${CMD//\{pid\}/$T}"
  kill $T 2>/dev/null' _ "${target[@]}"
