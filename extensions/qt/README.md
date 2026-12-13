# extensions/qt — Qt (Linux) support module / Qt（Linux）の別モジュール

**This folder is outside the StateScope core.** Its code is MIT like the rest of the repository, but it **uses PySide6 (Qt for Python), which is licensed under LGPL-3.0**. PySide6 and Qt are **not included**: install them yourself (`pip install PySide6-Essentials`). The core (`src/`, `StateScope.slnx`, the distribution package, the core quality gates) never references this folder. See `docs/proposals/linux-support-2026-12-13.md` §9.

**このフォルダは StateScope の本体の外です。** コードはリポジトリのほかと同じ MIT ですが、**PySide6（Qt for Python、LGPL-3.0）を使います**。PySide6・Qt は**同梱しません**（各自 `pip install PySide6-Essentials`）。本体（`src/`・`StateScope.slnx`・配布物・本体の関門）はこのフォルダを参照しません（[検討](../../docs/proposals/linux-support-2026-12-13.md) §9）。

StateScope reads Qt apps through AT-SPI (`adapter: atspi`, 1.52A), which does not link Qt: the agent stays MIT. Only the Qt test targets here need PySide6.

## Contents / 中身

| Path | What |
|---|---|
| `sample/reception.py`, `sample/display.py` | Qt versions of the sample's reception and call display terminals (fictional; same element names, window titles and planted bugs `crash-input` / `flash-dialog` as the WPF / WinForms ones). They talk to the sample server (`sample/Server`) over HTTP; the display polls `/api/tickets` every 300 ms (the WinForms one uses SignalR) |
| `sample/run-reception.sh`, `sample/run-display.sh` | Launchers: `exec "${STATESCOPE_QT_PYTHON:-python3}" <app>.py` (keeps the PID so the agent can tell the app's AT-SPI application) |
| `sample/statescope/` | Definitions: server (log), data sources, web admin, Qt reception (`adapter: atspi`; reports its screen and the event `ticket.issued` through the Python probe `probes/python`, 1.53A; answers the notice dialog with `dialogs:`, 1.54A) and Qt display |
| `sample/eval.sh` | Planted bugs `crash-input`, `flash-dialog`, `double-register`, `notice-loop`: each must make its scenarios fail, none without bugs |

## Run on Linux (cloud session or Linux PC) / Linux で流す

```bash
python3 -m venv /opt/statescope-qt && /opt/statescope-qt/bin/pip install PySide6-Essentials   # once
export STATESCOPE_QT_PYTHON=/opt/statescope-qt/bin/python STATESCOPE_CHROMIUM=<chromium executable>
dotnet build sample/Server && dotnet build src/StateScope.Agent -f net10.0
dotnet run --project src/StateScope.Host -- token new extensions/qt/sample/statescope/secrets/agent.token
scripts/linux-session.sh -- bash -c 'src/StateScope.Agent/bin/Debug/net10.0/StateScope.Agent --token-file extensions/qt/sample/statescope/secrets/agent.token --no-tray & sleep 3; dotnet run --project src/StateScope.Host -- run extensions/qt/sample/statescope'
```

`scripts/linux-session.sh` starts a virtual display (Xvfb), a D-Bus session and the AT-SPI bus when there is no desktop. On a desktop (Fedora GNOME), run the agent and host directly.
