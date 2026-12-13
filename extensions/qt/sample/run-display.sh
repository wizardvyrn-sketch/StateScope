#!/bin/sh
# Qt の呼出表示端末を起動する(PID を保つため exec)
exec "${STATESCOPE_QT_PYTHON:-python3}" "$(dirname "$0")/display.py" "$@"
