#!/bin/bash
# Qt のサンプルの仕込みのバグを 1 つずつ入れて流し、見つけるはずのシナリオが合格しないことを確かめる(sample/eval.ps1 の Linux・Qt 版)。
# バグ無しは全部合格のはず。終了コード: 見逃し・誤検出が無ければ 0。
set -u
here=$(cd "$(dirname "$0")" && pwd)
declare -A expect=(
  [crash-input]="name-hash"
  [flash-dialog]="register call name-hash"
  [double-register]="register call name-hash"
  [notice-loop]="register call name-hash"
)
bad=0
summary=()
for bug in "" crash-input flash-dialog double-register notice-loop; do
  out=$(SAMPLE_BUGS="$bug" "$here/run.sh" 2>&1)
  label=${bug:-"(none)"}
  for sc in register call name-hash; do
    # 結果の行は「  sc ... pass」か、途中で指摘が出たときは「  sc: fail」
    verdict=$(printf '%s\n' "$out" | grep -oE "^  $sc(: | \.\.\. )(pass|fail|review|aborted)" | head -1 | grep -oE "(pass|fail|review|aborted)$")
    want=pass
    if [ -n "$bug" ] && [[ " ${expect[$bug]} " == *" $sc "* ]]; then want=notpass; fi
    ok=yes
    if [ -z "$verdict" ]; then verdict=none; ok=UNKNOWN; bad=1; fi   # 結果の行が読めない(流れなかった)のは失敗に数える
    if [ "$want" = pass ] && [ "$verdict" != pass ]; then ok=UNEXPECTED; bad=1; fi
    if [ "$want" = notpass ] && [ "$verdict" = pass ]; then ok=MISSED; bad=1; fi
    summary+=("$label $sc $verdict $ok")
  done
done
printf "%s\n" "${summary[@]}"
exit $bad
