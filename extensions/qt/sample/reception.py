#!/usr/bin/env python3
"""サンプルの受付端末の Qt 版(架空。PySide6 = LGPL-3.0 を使う。同梱しない)。WPF 版(sample/Reception)と同じ要素名・題名・仕込みのバグ。
画面: 受付 - ホーム(btnNew)→ 受付 - 入力(txtName・btnSubmit・btnBack・lblMessage)→ 受付 - 完了(lblNumber・btnHome)。
仕込みのバグ(環境変数 SAMPLE_BUGS): crash-input = 名前に '#' で落ちる、flash-dialog = 登録の後に「エラー」を 0.3 秒だけ出す、
notice-loop = 起動の 1 秒後に「お知らせ」(モーダル)を出し、「後で」を押しても 0.7 秒後にまた出す(WPF 版と同じ、1.54A)。
サーバー: --server http://localhost:5080(既定)。"""
import json
import os
import sys
import urllib.error
import urllib.request

from PySide6.QtCore import QTimer

# StateScope の Python のプローブ(本体の probes/python、MIT、標準ライブラリだけ)。エージェントが起動したときだけつながる(1.53A から Linux も)
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "probes", "python"))
try:
    import statescope_probe as probe
except ImportError:          # プローブが無くても動く
    probe = None
from PySide6.QtWidgets import (QApplication, QLabel, QLineEdit, QMessageBox, QPushButton, QStackedWidget, QVBoxLayout, QWidget)

BUGS = {b.strip() for b in os.environ.get("SAMPLE_BUGS", "").replace(" ", ",").split(",") if b.strip()}
SERVER = sys.argv[sys.argv.index("--server") + 1] if "--server" in sys.argv else "http://localhost:5080"

app = QApplication(sys.argv)
app.setApplicationName("sample-reception-qt")
win = QWidget()
win.setObjectName("receptionWindow")
stack = QStackedWidget(win)
QVBoxLayout(win).addWidget(stack)


def named(w, name):
    w.setObjectName(name)
    return w


def page(*widgets):
    p = QWidget()
    lay = QVBoxLayout(p)
    for w in widgets:
        lay.addWidget(w)
    stack.addWidget(p)
    return p


btn_new = named(QPushButton("新規受付"), "btnNew")
home = page(QLabel("受付番号を発行します"), btn_new)
txt = named(QLineEdit(), "txtName")
btn_submit = named(QPushButton("登録"), "btnSubmit")
btn_back = named(QPushButton("戻る"), "btnBack")
lbl_msg = named(QLabel(""), "lblMessage")
edit = page(QLabel("お名前"), txt, btn_submit, btn_back, lbl_msg)
lbl_number = named(QLabel(""), "lblNumber")
btn_home = named(QPushButton("最初に戻る"), "btnHome")
done = page(QLabel("受付番号"), lbl_number, btn_home)
TITLES = {id(home): "受付 - ホーム", id(edit): "受付 - 入力", id(done): "受付 - 完了"}


def show(p):
    if p is edit:
        txt.clear()
        lbl_msg.setText("")
        btn_back.setEnabled(True)
    stack.setCurrentWidget(p)
    win.setWindowTitle(TITLES[id(p)])
    if probe:
        probe.screen({id(home): "Home", id(edit): "Edit", id(done): "Done"}[id(p)])


def error(text):
    box = QMessageBox(QMessageBox.Critical, "エラー", text, QMessageBox.Ok, win)
    box.setObjectName("errorDialog")
    box.open()
    return box


def submit():
    name = txt.text().strip()
    if "crash-input" in BUGS and "#" in name:
        os._exit(3)                      # 落ちる(WPF 版の未処理の例外に当たる)
    btn_submit.setEnabled(False)
    btn_back.setEnabled(False)
    try:
        req = urllib.request.Request(SERVER + "/api/tickets", data=json.dumps({"name": name}).encode("utf-8"),
                                     headers={"Content-Type": "application/json"}, method="POST")
        with urllib.request.urlopen(req, timeout=5) as res:
            t = json.loads(res.read().decode("utf-8"))
        lbl_number.setText(t.get("number", ""))
        if probe:
            probe.event("ticket.issued", number=lbl_number.text())   # 出来事: 受け取った番号(WPF 版と同じ名前)
        show(done)
        if "flash-dialog" in BUGS:
            box = error("処理中にエラーが発生しました")
            QTimer.singleShot(300, box.close)
    except urllib.error.HTTPError as e:
        error(f"登録に失敗しました ({e.code})")
        btn_submit.setEnabled(True)
    except (urllib.error.URLError, OSError) as e:
        error(f"サーバーにつながりません: {e}")
        btn_submit.setEnabled(True)
    finally:
        btn_back.setEnabled(True)


def notice():
    box = QMessageBox(QMessageBox.Information, "お知らせ", "新しい版があります", QMessageBox.NoButton, win)
    box.setObjectName("noticeDialog")
    later = box.addButton("後で", QMessageBox.RejectRole)
    later.setObjectName("noticeLater")
    box.finished.connect(lambda _r: QTimer.singleShot(700, notice))   # 閉じても繰り返す
    box.open()


if "notice-loop" in BUGS:
    QTimer.singleShot(1000, notice)

btn_new.clicked.connect(lambda: show(edit))
txt.textChanged.connect(lambda t: btn_submit.setEnabled(len(t.strip()) > 0))
btn_submit.setEnabled(False)
btn_submit.clicked.connect(submit)
btn_back.clicked.connect(lambda: show(home))
btn_home.clicked.connect(lambda: show(home))
show(home)
win.resize(320, 220)
win.move(40, 40)
win.show()
sys.exit(app.exec())
