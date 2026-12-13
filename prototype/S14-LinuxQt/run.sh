#!/bin/bash
# S-14: Xvfb ＋ D-Bus ＋ AT-SPI のバスの上で Qt の対象を起動し、中のコマンドを流す。
# 使い方: run.sh <コマンド…>（例: run.sh /usr/bin/python3.12 dump_tree.py qt_target）
# QTPY: PySide6 の入った python（既定は venv）
set -u
cd "$(dirname "$0")"
QTPY=${QTPY:-python3}
export QT_LINUX_ACCESSIBILITY_ALWAYS_ON=1 QT_ACCESSIBILITY=1 QT_QPA_PLATFORM=xcb
DISPLAY_NUM=${DISPLAY_NUM:-:96}
Xvfb $DISPLAY_NUM -screen 0 1280x800x24 >/dev/null 2>&1 &
XV=$!
export DISPLAY=$DISPLAY_NUM
sleep 0.5
CMD="$*"
dbus-run-session -- bash -c "
  /usr/libexec/at-spi-bus-launcher --launch-immediately >/dev/null 2>&1 &
  sleep 0.5
  $QTPY qt_target.py > /tmp/s14-target.log 2>&1 &
  T=\$!
  sleep 2
  $CMD
  kill \$T 2>/dev/null
" 2>&1 | grep -v 'fd limit'
kill $XV 2>/dev/null
