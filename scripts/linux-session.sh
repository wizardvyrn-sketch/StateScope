#!/bin/bash
# 1.52A(Linux 対応 L-3): 画面の無い Linux(クラウドのセッションなど)で、仮想の画面(Xvfb)・D-Bus のセッション・AT-SPI のバスを立ててから
# コマンドを流し、終わったら片付ける。デスクトップのある Linux(Fedora の GNOME など)では要らない(そのままエージェントとホストを動かす)。
# 使い方: scripts/linux-session.sh -- <コマンド…>
# 要るもの(Ubuntu): apt-get install xvfb at-spi2-core dbus-x11
set -u
[ "${1:-}" = "--" ] && shift
if [ $# -eq 0 ]; then echo "usage: scripts/linux-session.sh -- <command...>" >&2; exit 2; fi
DISPLAY_NUM=${STATESCOPE_DISPLAY:-:95}
LAUNCHER=/usr/libexec/at-spi-bus-launcher
[ -x "$LAUNCHER" ] || LAUNCHER=/usr/lib/at-spi2-core/at-spi-bus-launcher
Xvfb "$DISPLAY_NUM" -screen 0 1280x800x24 >/dev/null 2>&1 &
XVFB=$!
trap 'kill $XVFB 2>/dev/null' EXIT
export DISPLAY=$DISPLAY_NUM
sleep 0.5
# 子のシェルの中で AT-SPI のバスを立て、コマンドの終了コードを返す
dbus-run-session -- bash -c '"$0" --launch-immediately >/dev/null 2>&1 & sleep 0.5; shift; "$@"' "$LAUNCHER" _ "$@" 2> >(grep -v "fd limit" >&2)
