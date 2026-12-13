#!/usr/bin/env python3
"""サンプルの呼出表示端末の Qt 版(架空。PySide6 = LGPL-3.0 を使う。同梱しない)。WinForms 版(sample/Display)と同じ要素名・題名。
WinForms 版は SignalR で知らせを受けるが、こちらは 300 ms ごとに /api/tickets を読む(Python の標準だけで書くため)。
要素: lstWaiting(待ちの番号)・lblCalling(呼出中の番号)・lblStatus(接続中 / 切断)。"""
import json
import sys
import urllib.request

from PySide6.QtCore import QTimer
from PySide6.QtWidgets import QApplication, QLabel, QListWidget, QVBoxLayout, QWidget

SERVER = sys.argv[sys.argv.index("--server") + 1] if "--server" in sys.argv else "http://localhost:5080"

app = QApplication(sys.argv)
app.setApplicationName("sample-display-qt")
win = QWidget()
win.setObjectName("boardWindow")
win.setWindowTitle("呼出表示")
lay = QVBoxLayout(win)
lay.addWidget(QLabel("呼出中"))
lbl_calling = QLabel("")
lbl_calling.setObjectName("lblCalling")
lay.addWidget(lbl_calling)
lay.addWidget(QLabel("お待ちの番号"))
lst = QListWidget()
lst.setObjectName("lstWaiting")
lay.addWidget(lst)
lbl_status = QLabel("切断")
lbl_status.setObjectName("lblStatus")
lay.addWidget(lbl_status)


def poll():
    try:
        with urllib.request.urlopen(SERVER + "/api/tickets", timeout=1) as res:
            tickets = json.loads(res.read().decode("utf-8"))
    except OSError:
        lbl_status.setText("切断")
        return
    lbl_status.setText("接続中")
    waiting = [t["number"] for t in tickets if t.get("status") == "waiting"]
    if [lst.item(i).text() for i in range(lst.count())] != waiting:
        lst.clear()
        lst.addItems(waiting)
    calling = next((t["number"] for t in tickets if t.get("status") == "called"), "")
    if lbl_calling.text() != calling:
        lbl_calling.setText(calling)


timer = QTimer()
timer.timeout.connect(poll)
timer.start(300)
poll()
win.resize(320, 380)
win.move(400, 40)
win.show()
sys.exit(app.exec())
