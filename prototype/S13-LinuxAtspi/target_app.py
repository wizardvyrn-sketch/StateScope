#!/usr/bin/env python3
"""S-13 の試験用の対象: GTK3 の小さな受付画面（架空）。名前の入力・登録・番号の表示・確認のダイアログ。
各要素に AT-SPI の accessible id（UIA の AutomationId に当たる）を付ける。StateScope のサンプルの受付端末の作りに合わせた。"""
import sys
import gi
gi.require_version("Gtk", "3.0")
gi.require_version("Atk", "1.0")
from gi.repository import Gtk, GLib, Atk  # noqa: E402

counter = {"n": 0}


def aid(widget, ident):
    widget.set_name(ident)
    acc = widget.get_accessible()
    if hasattr(acc, "set_accessible_id"):
        acc.set_accessible_id(ident)
    return widget


class Reception(Gtk.Window):
    def __init__(self):
        super().__init__(title="受付")
        self.set_default_size(320, 200)
        self.stack = Gtk.Stack()
        self.add(self.stack)
        home = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        self.btn_new = aid(Gtk.Button(label="新規受付"), "btnNew")
        self.btn_new.connect("clicked", lambda *_: self.stack.set_visible_child_name("edit"))
        home.pack_start(self.btn_new, False, False, 0)
        self.stack.add_named(home, "home")
        edit = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        self.txt = aid(Gtk.Entry(), "txtName")
        self.btn_submit = aid(Gtk.Button(label="登録"), "btnSubmit")
        self.btn_submit.set_sensitive(False)
        self.txt.connect("changed", lambda e: self.btn_submit.set_sensitive(len(e.get_text().strip()) > 0))
        self.btn_submit.connect("clicked", self.submit)
        edit.pack_start(self.txt, False, False, 0)
        edit.pack_start(self.btn_submit, False, False, 0)
        self.stack.add_named(edit, "edit")
        done = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        self.lbl = aid(Gtk.Label(label=""), "lblNumber")
        self.btn_home = aid(Gtk.Button(label="最初に戻る"), "btnHome")
        self.btn_home.connect("clicked", lambda *_: self.stack.set_visible_child_name("home"))
        done.pack_start(self.lbl, False, False, 0)
        done.pack_start(self.btn_home, False, False, 0)
        self.stack.add_named(done, "done")
        self.connect("destroy", Gtk.main_quit)

    def submit(self, *_):
        name = self.txt.get_text()
        if "!" in name:      # 仕込みのバグ相当: '!' を含むとエラーのダイアログ
            d = Gtk.MessageDialog(transient_for=self, modal=True, message_type=Gtk.MessageType.ERROR,
                                  buttons=Gtk.ButtonsType.OK, text="エラー")
            d.set_title("エラー")
            d.connect("response", lambda dlg, _r: dlg.destroy())
            d.show_all()
            return
        counter["n"] += 1
        self.lbl.set_text(f"A{counter['n']:04d}")
        self.txt.set_text("")
        self.stack.set_visible_child_name("done")


if __name__ == "__main__":
    w = Reception()
    w.show_all()
    print("target ready", flush=True)
    Gtk.main()
