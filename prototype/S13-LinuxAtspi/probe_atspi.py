#!/usr/bin/env python3
"""S-13: AT-SPI で対象の画面を読み、操作する（StateScope の uia のアダプタに当たる道の確かめ）。合成の入力（キー・マウス）は使わない:
押すのは Action インターフェース、入力は EditableText、値は Text / States / 名前から読む。
出力: 1 行ずつ JSON（段・かかった時間・結果）。"""
import json
import sys
import time
import gi
import warnings
warnings.simplefilter("ignore", DeprecationWarning)
gi.require_version("Atspi", "2.0")
from gi.repository import Atspi  # noqa: E402

APP = sys.argv[1] if len(sys.argv) > 1 else "target_app.py"


def log(**kw):
    print(json.dumps(kw, ensure_ascii=False), flush=True)


def find_app(name, timeout=10):
    t0 = time.time()
    while time.time() - t0 < timeout:
        desk = Atspi.get_desktop(0)
        for i in range(desk.get_child_count()):
            app = desk.get_child_at_index(i)
            if app and name in (app.get_name() or ""):
                return app
        time.sleep(0.2)
    return None


def walk(node, depth=0, out=None):
    out = [] if out is None else out
    try:
        out.append((depth, node))
        for i in range(node.get_child_count()):
            c = node.get_child_at_index(i)
            if c:
                walk(c, depth + 1, out)
    except Exception:
        pass
    return out


def ident(node):
    try:
        return node.get_accessible_id() or ""
    except Exception:
        return ""


def snapshot(app):
    """要素の ID → 値（StateScope の状態記号の形: id.attr）。見えている要素だけ。"""
    t0 = time.perf_counter()
    nodes = walk(app)
    sym = {}
    windows = []
    for d, n in nodes:
        role = n.get_role_name()
        st = n.get_state_set()
        if role in ("frame", "dialog", "alert"):
            windows.append({"role": role, "title": n.get_name(), "showing": st.contains(Atspi.StateType.SHOWING)})
        i = ident(n)
        if not i or not st.contains(Atspi.StateType.SHOWING):
            continue
        sym[f"{i}.enabled"] = st.contains(Atspi.StateType.SENSITIVE)
        sym[f"{i}.exists"] = True
        if n.get_text_iface() is not None:
            sym[f"{i}.text"] = Atspi.Text.get_text(n, 0, Atspi.Text.get_character_count(n))
        elif role == "label":
            sym[f"{i}.text"] = n.get_name()
    return sym, windows, len(nodes), (time.perf_counter() - t0) * 1000


def by_id(app, key):
    for _, n in walk(app):
        if ident(n) == key and n.get_state_set().contains(Atspi.StateType.SHOWING):
            return n
    return None


def click(app, key):
    t0 = time.perf_counter()
    n = by_id(app, key)
    if n is None:
        return False, (time.perf_counter() - t0) * 1000
    ok = False
    if n.get_action_iface() is not None:
        for i in range(Atspi.Action.get_n_actions(n)):
            if Atspi.Action.get_action_name(n, i) in ("click", "press", "activate"):
                ok = Atspi.Action.do_action(n, i)
                break
    return ok, (time.perf_counter() - t0) * 1000


def type_text(app, key, text):
    t0 = time.perf_counter()
    n = by_id(app, key)
    ok = bool(n is not None and n.get_editable_text_iface() is not None and Atspi.EditableText.set_text_contents(n, text))
    return ok, (time.perf_counter() - t0) * 1000


def wait_for(app, pred, timeout=3.0):
    t0 = time.time()
    while time.time() - t0 < timeout:
        sym, wins, _, _ = snapshot(app)
        if pred(sym, wins):
            return True, (time.time() - t0) * 1000, sym, wins
        time.sleep(0.1)
    sym, wins, _, _ = snapshot(app)
    return False, (time.time() - t0) * 1000, sym, wins


def main():
    app = find_app(APP)
    log(step="find-app", ok=app is not None, name=app.get_name() if app else None)
    if not app:
        return 2
    sym, wins, n, ms = snapshot(app)
    log(step="snapshot", nodes=n, ms=round(ms, 1), symbols=sym, windows=wins)
    ok, ms = click(app, "btnNew")
    log(step="click btnNew", ok=ok, ms=round(ms, 1))
    r = wait_for(app, lambda s, w: s.get("txtName.exists") is True)
    log(step="reach Editing", ok=r[0], ms=round(r[1]), symbols=r[2])
    log(step="btnSubmit disabled before typing", ok=r[2].get("btnSubmit.enabled") is False)
    ok, ms = type_text(app, "txtName", "テスト 太郎")
    log(step="type txtName", ok=ok, ms=round(ms, 1))
    r = wait_for(app, lambda s, w: s.get("btnSubmit.enabled") is True)
    log(step="btnSubmit enabled after typing", ok=r[0], ms=round(r[1]))
    ok, ms = click(app, "btnSubmit")
    log(step="click btnSubmit", ok=ok, ms=round(ms, 1))
    r = wait_for(app, lambda s, w: str(s.get("lblNumber.text", "")).startswith("A"))
    log(step="reach Sent", ok=r[0], ms=round(r[1]), number=r[2].get("lblNumber.text"))
    click(app, "btnHome"); click_ok, _ = click(app, "btnNew")
    wait_for(app, lambda s, w: s.get("txtName.exists") is True)
    type_text(app, "txtName", "鈴木!一郎")
    wait_for(app, lambda s, w: s.get("btnSubmit.enabled") is True)
    ok, ms = click(app, "btnSubmit")
    r = wait_for(app, lambda s, w: any(x["role"] in ("dialog", "alert") and x["showing"] for x in w))  # GTK の MessageDialog は role alert、名前は種類（Error）で題名ではない
    log(step="error dialog seen (forbidden)", ok=r[0], ms=round(r[1]), windows=r[3])
    return 0


if __name__ == "__main__":
    sys.exit(main())
