# S-15: 撮る対象。2 つの窓(B が A に重なる)、1.5 秒後に A のモーダルのお知らせ、3 秒後に B のコンボを開く。
# 色の帯で、写った画像の画素の並び(赤・緑・青)と重なりを見分ける。架空の画面。
import sys
from PySide6.QtCore import QTimer
from PySide6.QtWidgets import QApplication, QWidget, QVBoxLayout, QLabel, QPushButton, QComboBox, QMessageBox

app = QApplication(sys.argv)

def window(title, color, x, y):
    w = QWidget(); w.setWindowTitle(title); w.setGeometry(x, y, 360, 240)
    w.setStyleSheet(f"background:{color}")
    lay = QVBoxLayout(w); lay.addWidget(QLabel(title)); b = QPushButton("OK"); b.setObjectName("btnOk"); lay.addWidget(b)
    w.show(); return w, lay

a, la = window("S15 A", "#ff0000", 0, 0)       # 赤
b, lb = window("S15 B", "#0000ff", 200, 120)   # 青(A の右下に重なる)
combo = QComboBox(); combo.addItems(["one", "two", "three"]); lb.addWidget(combo)

QTimer.singleShot(1500, lambda: QMessageBox.information(a, "S15 Notice", "notice text"))
QTimer.singleShot(3000, combo.showPopup)
print("ready", flush=True)
sys.exit(app.exec())
