# S-16: Qt Quick(QML)の架空の受付画面。objectName と Accessible.name の出方、押す・入れる・ダイアログを見る。
import sys
from PySide6.QtGui import QGuiApplication
from PySide6.QtQml import QQmlApplicationEngine

QML = b"""
import QtQuick
import QtQuick.Controls
ApplicationWindow {
    objectName: "receptionWindow"; title: "S16 QML reception"; width: 480; height: 360; visible: true
    Column {
        spacing: 6; padding: 8
        Label { objectName: "lblStatus"; text: status.text }
        Text { id: status; visible: false; text: "ready" }
        TextField { objectName: "txtName"; Accessible.name: "Name"; placeholderText: "name" }
        Button { objectName: "btnSubmit"; text: "Submit"; onClicked: { status.text = "submitted"; notice.open() } }
        Button { objectName: "btnDisabled"; text: "Disabled"; enabled: false }
        CheckBox { objectName: "chkUrgent"; text: "Urgent" }
        ComboBox { objectName: "cmbKind"; model: ["one", "two", "three"] }
        ListView { objectName: "lstItems"; width: 200; height: 80; model: ["a", "b", "c"]; delegate: ItemDelegate { text: modelData } }
    }
    Dialog { id: notice; objectName: "noticeDialog"; title: "Notice"; modal: true; standardButtons: Dialog.Ok
             Label { objectName: "lblNotice"; text: "registered" } }
}
"""
app = QGuiApplication(sys.argv)
eng = QQmlApplicationEngine()
eng.loadData(QML)
if not eng.rootObjects():
    sys.exit("qml load failed")
print("ready", flush=True)
sys.exit(app.exec())
