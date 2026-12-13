#!/bin/bash
# Qt のサンプルを流す(Linux)。画面が無ければ scripts/linux-session.sh で仮想の画面・D-Bus・AT-SPI を立てる。
# 使い方: extensions/qt/sample/run.sh [statescope run の引数…](例: --scenario register --junit out.xml)
# 要るもの: dotnet build sample/Server、dotnet build src/StateScope.Agent -f net10.0、STATESCOPE_QT_PYTHON(PySide6 の python)、STATESCOPE_CHROMIUM(Web の管理画面)
set -u
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../../.." && pwd)
defs="$here/${QT_DEFS:-statescope}"
token="$defs/secrets/agent.token"
cd "$root"
[ -f "$token" ] || dotnet run --project src/StateScope.Host -- token new "$token" >/dev/null
inner="src/StateScope.Agent/bin/Debug/net10.0/StateScope.Agent --token-file '$token' --no-tray --log '$defs/runs/agent.log' >/dev/null 2>&1 & A=\$!; sleep 3; dotnet run --no-build --project src/StateScope.Host -- run '$defs' $*; rc=\$?; kill -TERM \$A; wait \$A 2>/dev/null; exit \$rc"
mkdir -p "$defs/runs"
if [ -z "${DISPLAY:-}" ] && [ -z "${WAYLAND_DISPLAY:-}" ]; then
  scripts/linux-session.sh -- bash -c "$inner"
else
  bash -c "$inner"
fi
