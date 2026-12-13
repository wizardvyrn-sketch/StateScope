# S-16: 大きな画面(架空)。引数 N: ラベルとボタン N 個(半分ずつ)を格子に並べた窓。table R C: R 行 C 列の QTableWidget の窓。
import sys
from PySide6.QtWidgets import QApplication, QWidget, QGridLayout, QLabel, QPushButton, QTableWidget, QTableWidgetItem, QVBoxLayout

app = QApplication(sys.argv)
w = QWidget(); w.setObjectName("bigWindow"); w.setGeometry(0, 0, 1280, 800)
if sys.argv[1] == "table":
    rows, cols = int(sys.argv[2]), int(sys.argv[3])
    w.setWindowTitle(f"S16 table {rows}x{cols}")
    lay = QVBoxLayout(w)
    t = QTableWidget(rows, cols); t.setObjectName("grid")
    for r in range(rows):
        for c in range(cols):
            t.setItem(r, c, QTableWidgetItem(f"r{r}c{c}"))
    lay.addWidget(t)
    b = QPushButton("OK"); b.setObjectName("btn0"); lay.addWidget(b)
else:
    n = int(sys.argv[1]); cols = 40
    w.setWindowTitle(f"S16 widgets {n}")
    g = QGridLayout(w); g.setSpacing(0)
    for i in range(n):
        x = QLabel(f"L{i}") if i % 2 == 0 else QPushButton(f"B{i}")
        x.setObjectName(("lbl" if i % 2 == 0 else "btn") + str(i))
        g.addWidget(x, i // cols, i % cols)
w.show()
print("ready", flush=True)
sys.exit(app.exec())
