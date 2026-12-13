#!/bin/sh
# Qt の受付端末を起動する(PID を保つため exec)。PySide6 の入った python は STATESCOPE_QT_PYTHON(無ければ python3)
exec "${STATESCOPE_QT_PYTHON:-python3}" "$(dirname "$0")/reception.py" "$@"
