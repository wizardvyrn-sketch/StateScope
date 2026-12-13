// S-16: C++ の Qt 6(Widgets)の架空の受付画面。objectName の出方・押す・入れる・QMessageBox を見る。使い捨て。
// Qt(LGPL-3.0)を OS のもの(apt の qt6-base-dev)に動的リンクする。Qt は同梱しない。本体(src/)からは参照しない。
#include <QApplication>
#include <QComboBox>
#include <QLabel>
#include <QLineEdit>
#include <QMainWindow>
#include <QMessageBox>
#include <QPushButton>
#include <QVBoxLayout>
#include <cstdio>

int main(int argc, char** argv)
{
    QApplication app(argc, argv);
    QMainWindow win;
    win.setObjectName("receptionWindow");
    win.setWindowTitle("S16 C++ reception");
    auto* central = new QWidget(&win);
    auto* lay = new QVBoxLayout(central);
    auto* status = new QLabel("ready"); status->setObjectName("lblStatus"); lay->addWidget(status);
    auto* name = new QLineEdit; name->setObjectName("txtName"); lay->addWidget(name);
    auto* kind = new QComboBox; kind->setObjectName("cmbKind"); kind->addItems({"one", "two", "three"}); lay->addWidget(kind);
    auto* submit = new QPushButton("Submit"); submit->setObjectName("btnSubmit"); lay->addWidget(submit);
    QObject::connect(submit, &QPushButton::clicked, [&] {
        status->setText("submitted " + name->text());
        auto* box = new QMessageBox(QMessageBox::Information, "Notice", "registered", QMessageBox::Ok, &win);
        box->setObjectName("noticeBox");
        box->open();
    });
    win.setCentralWidget(central);
    win.resize(420, 260);
    win.show();
    std::printf("ready\n"); std::fflush(stdout);
    return app.exec();
}
