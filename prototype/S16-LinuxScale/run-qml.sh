#!/bin/sh
exec "${STATESCOPE_QT_PYTHON:-python3}" "$(dirname "$0")/qml_target.py" "$@"
