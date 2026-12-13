#!/usr/bin/env python3
"""S-14 の試験用の対象: Qt（PySide6、LGPL-3.0。このファイルは PySide6 を使うだけで、Qt を同梱しない）の小さな受付画面（架空）。
S-13 の GTK 版と同じ動き: 新規受付 → 名前 → 登録 → 番号。名前に '!' でエラーのダイアログ（QMessageBox）。
要素の名前は objectName（UIA の AutomationId に当たるものとして使えるかを確かめる）。"""
import sys
from PySide6.QtWidgets import (QApplication, QWidget, QStackedWidget, QVBoxLayout, QPushButton, QLineEdit, QLabel,
                               QMessageBox, QCheckBox, QComboBox, QListWidget)

app = QApplication(sys.argv)
app.setApplicationName("qt_target")
win = QWidget()
win.setObjectName("receptionWindow")
win.setWindowTitle("受付")
stack = QStackedWidget(win)
outer = QVBoxLayout(win)
outer.addWidget(stack)
counter = {"n": 0}


def named(w, name):
    w.setObjectName(name)
    return w


home = QWidget(); hl = QVBoxLayout(home)
btn_new = named(QPushButton("新規受付"), "btnNew"); hl.addWidget(btn_new)
chk = named(QCheckBox("優先"), "chkPriority"); hl.addWidget(chk)
cmb = named(QComboBox(), "cmbWindow"); cmb.addItems(["窓口 1", "窓口 2"]); hl.addWidget(cmb)
lst = named(QListWidget(), "lstWaiting"); hl.addWidget(lst)
edit = QWidget(); el = QVBoxLayout(edit)
txt = named(QLineEdit(), "txtName"); el.addWidget(txt)
btn_submit = named(QPushButton("登録"), "btnSubmit"); btn_submit.setEnabled(False); el.addWidget(btn_submit)
done = QWidget(); dl = QVBoxLayout(done)
lbl = named(QLabel(""), "lblNumber"); dl.addWidget(lbl)
btn_home = named(QPushButton("最初に戻る"), "btnHome"); dl.addWidget(btn_home)
for w in (home, edit, done):
    stack.addWidget(w)

btn_new.clicked.connect(lambda: stack.setCurrentWidget(edit))
txt.textChanged.connect(lambda t: btn_submit.setEnabled(len(t.strip()) > 0))
btn_home.clicked.connect(lambda: stack.setCurrentWidget(home))


def submit():
    name = txt.text()
    if "!" in name:
        box = QMessageBox(QMessageBox.Critical, "エラー", "名前に使えない文字があります", QMessageBox.Ok, win)
        box.setObjectName("errorDialog")
        box.open()          # モーダル（窓に対して）。呼び出しはふさがない
        return
    counter["n"] += 1
    lbl.setText(f"A{counter['n']:04d}")
    lst.addItem(lbl.text())
    txt.clear()
    stack.setCurrentWidget(done)


btn_submit.clicked.connect(submit)
win.resize(320, 260)
win.show()
print("target ready", flush=True)
sys.exit(app.exec())
