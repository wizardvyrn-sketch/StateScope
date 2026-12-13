#!/bin/bash
# S-15: Xvfb の上で qt_target.py を起動し、対象の ready の 0.5 秒後(2 つの窓)・2 秒後(+お知らせ)・3.5 秒後(+開いたコンボ)で写す。
# 出力は runs/(コミットしない)。QTPY: PySide6 の入った python。XVFB_OPTS: Xvfb の追加の引数(例: +bs)
set -u
cd "$(dirname "$0")"
QTPY=${QTPY:-python3}
OUT=${OUT:-runs/$(date +%H%M%S)}
mkdir -p "$OUT"
export QT_QPA_PLATFORM=xcb
DISPLAY_NUM=${DISPLAY_NUM:-:97}
Xvfb $DISPLAY_NUM -screen 0 1280x800x24 ${XVFB_OPTS:-} >/dev/null 2>&1 &
XV=$!
export DISPLAY=$DISPLAY_NUM
sleep 0.5
$QTPY qt_target.py > "$OUT/target.log" 2>&1 &
T=$!
EXE=dotnet/bin/Debug/net10.0/S15
for i in $(seq 1 100); do grep -q ready "$OUT/target.log" && break; sleep 0.1; done   # PySide6 の起動を待つ
sleep 0.5; $EXE $T "$OUT" t1
sleep 1.5; $EXE $T "$OUT" t2
sleep 1.5; $EXE $T "$OUT" t3
kill $T $XV 2>/dev/null
echo "out: $OUT"
