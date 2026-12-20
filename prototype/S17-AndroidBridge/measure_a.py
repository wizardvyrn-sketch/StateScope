"""S-17 method A (adb only): uiautomator dump time, input tap, the 1-second dialog. Results -> out/result-a.json.
Run with the bridge NOT running (UiAutomation can be held by one client only)."""
import json
import random
import sys
import time

from s17lib import *

R = {}


def section(name):
    print(f"\n== {name}", flush=True)


# A1: dump time per tree size
section("A1 dump time")
for n in (0, 100, 500, 2000):
    launch(n)
    wall, dev, nodes = [], [], 0
    for i in range(10 if n == 0 else 5):
        xml, ms = a_dump()
        wall.append(ms)
        nodes = len(a_nodes(xml))
        d = a_device_ms()
        if d: dev.append(d)
    R[f"dump_n{n}"] = {"extra": n, "nodes": nodes, "runs": len(wall), "wall_median_ms": med(wall), "wall_max_ms": max(wall),
                       "device_median_ms": med(dev) if dev else None, "device_max_ms": max(dev) if dev else None}
    print(R[f"dump_n{n}"], flush=True)

# A2: input tap on each part (only the parts that take a tap), checked by a following dump
section("A2 input tap")
launch(0)
xml, _ = a_dump()
res = {}
n = a_find(xml, rid="btn_ok")
x, y = bounds_center(n.get("bounds"))
tap(x, y); time.sleep(0.4)
xml, _ = a_dump(); st = a_find(xml, rid="status")
res["button"] = st is not None and st.get("text") == "clicked 1"
n = a_find(xml, rid="chk_agree"); x, y = bounds_center(n.get("bounds"))
tap(x, y); time.sleep(0.4)
xml, _ = a_dump(); st = a_find(xml, rid="status"); res["checkbox"] = st.get("text") == "agree=true"
n = a_find(xml, rid="edit_name"); x, y = bounds_center(n.get("bounds"))
tap(x, y); time.sleep(0.4)
sh("shell", "input", "text", "hello"); time.sleep(0.4)
xml, _ = a_dump(); ed = a_find(xml, rid="edit_name"); res["edit_input_text"] = ed.get("text") == "hello"
sh("shell", "input", "keyevent", "4"); time.sleep(0.4)       # close the keyboard
n = a_find(xml, rid="spin"); x, y = bounds_center(n.get("bounds"))
tap(x, y); time.sleep(0.6)
xml, _ = a_dump(); beta = a_find(xml, text="Beta")
if beta is not None:
    bx, by = bounds_center(beta.get("bounds")); tap(bx, by); time.sleep(0.4)
    xml, _ = a_dump(); st = a_find(xml, rid="status"); res["spinner_item"] = st.get("text") == "spin=Beta"
else:
    res["spinner_item"] = False
R["tap"] = res
print(res, flush=True)

# A3: dialogs as the default dump sees them
section("A3 windows seen by dump (default / --windows)")
launch(0)
xml, _ = a_dump(); n = a_find(xml, rid="btn_dialog"); x, y = bounds_center(n.get("bounds")); tap(x, y); time.sleep(0.8)
d1, _ = a_dump(); d2, _ = a_dump(windows=True)
R["dialog_dump"] = {"default_has_dialog_text": "Proceed?" in d1, "default_has_activity": "btn_ok" in d1,
                    "windows_has_dialog_text": "Proceed?" in d2, "windows_has_activity": "btn_ok" in d2,
                    "windows_flag_works": d2.startswith("<?xml") or "<hierarchy" in d2}
print(R["dialog_dump"], flush=True)
sh("shell", "input", "keyevent", "4"); time.sleep(0.5)

# A4: the dialog that lives 1 s (20 trials; tap, then dump at once)
section("A4 1-second dialog (20 trials)")
launch(0)
xml, _ = a_dump(); n = a_find(xml, rid="btn_flash"); fx, fy = bounds_center(n.get("bounds"))
seen, walls = 0, []
for i in range(20):
    time.sleep(1.4)                       # previous dialog is gone
    tap(fx, fy)
    xml, ms = a_dump()
    walls.append(ms)
    if "gone in 1s" in xml: seen += 1
R["flash_a"] = {"trials": 20, "captured": seen, "dump_median_ms": med(walls)}
print(R["flash_a"], flush=True)

json.dump(R, open("out/result-a.json", "w"), indent=1)
print("\nwritten out/result-a.json")
