#!/usr/bin/env python3
"""S-14: 対象の AT-SPI の木を書き出す（role・名前・accessible id・状態・インターフェース・操作の名前）。"""
import sys, json, time, warnings
warnings.simplefilter("ignore", DeprecationWarning)
import gi
gi.require_version("Atspi", "2.0")
from gi.repository import Atspi

name = sys.argv[1] if len(sys.argv) > 1 else "qt_target"
app = None
for _ in range(50):
    d = Atspi.get_desktop(0)
    for i in range(d.get_child_count()):
        a = d.get_child_at_index(i)
        if a and name in (a.get_name() or ""):
            app = a
    if app: break
    time.sleep(0.2)
if not app:
    print(json.dumps({"error": "app not found"})); sys.exit(2)

def walk(n, depth=0):
    try:
        st = n.get_state_set()
        ifs = [x for x in n.get_interfaces()]
        acts = []
        if n.get_action_iface() is not None:
            acts = [Atspi.Action.get_action_name(n, i) for i in range(Atspi.Action.get_n_actions(n))]
        try: aid = n.get_accessible_id()
        except Exception: aid = None
        print(json.dumps({"d": depth, "role": n.get_role_name(), "name": n.get_name(), "id": aid,
                          "showing": st.contains(Atspi.StateType.SHOWING), "sensitive": st.contains(Atspi.StateType.SENSITIVE),
                          "ifaces": ifs, "actions": acts}, ensure_ascii=False))
        for i in range(n.get_child_count()):
            c = n.get_child_at_index(i)
            if c: walk(c, depth + 1)
    except Exception as e:
        print(json.dumps({"d": depth, "error": str(e)}))

walk(app)
