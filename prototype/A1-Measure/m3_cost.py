"""A-1 measurement 3: cost of reading one part by id, with the cache dropped each time (needed for Compose, see m2).
find = walk by us (matchAll), findid = the framework's findAccessibilityNodeInfosByViewId. View list (RvActivity) and Compose (ComposeActivity).
Also the window-list read (wins) and the whole tree after clearCache.   python -X utf8 m3_cost.py
"""
import json
import time

import a1lib as L

b = L.Bridge()
res = {}
R = 15


def med(xs):
    return round(L.med(xs), 1)


def series(name, **req):
    walls, devs = [], []
    for _ in range(R):
        r, ms = b.call(**req)
        walls.append(ms)
        devs.append(r.get("ms", r.get("stat", {}).get("read_ms", 0)))
    res[name] = {"wall_med": med(walls), "wall_max": round(max(walls), 1), "dev_med": med(devs), "found": r.get("found", r.get("stat", {}).get("nodes"))}


for label, launch, ident in (
    ("compose100", (".ComposeActivity", "--ez", "rid", "true", "--ei", "n", "100"), "txt_status"),
    ("compose2000", (".ComposeActivity", "--ez", "rid", "true", "--ei", "n", "2000"), "txt_status"),
    ("rv300", (".RvActivity", "--ei", "n", "300"), "rv_status"),
    ("rv5000", (".RvActivity", "--ei", "n", "5000"), "rv_status"),
):
    L.launch(*launch)
    time.sleep(2)
    series(f"{label}:wins", op="wins")
    series(f"{label}:find_cached", op="find", match={"id": ident})
    series(f"{label}:find_nocache", op="find", match={"id": ident}, nocache=True)
    series(f"{label}:findid_cached", op="findid", id=ident)
    series(f"{label}:findid_nocache", op="findid", id=ident, nocache=True)
    series(f"{label}:tree_nocache", op="tree", nocache=True)

b.close()
json.dump(res, open("out/result-m3-cost.json", "w", encoding="utf-8"), indent=1)
for k, v in res.items():
    print(f"{k:34s} wall med {v['wall_med']:8.1f}  max {v['wall_max']:8.1f}  device {v['dev_med']:8.1f}  found/nodes {v['found']}")
