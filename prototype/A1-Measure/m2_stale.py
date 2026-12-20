"""A-1 measurement 2: stale values. After a part's text changes (at once / 300 ms later), does a read show the new value?
Three kinds of read: the held node as it is, the held node after refresh(), a fresh find; with and without ui.clearCache() first.
Both View (StaleActivity) and Compose (ComposeActivity). python -X utf8 m2_stale.py
"""
import json
import time

import a1lib as L

b = L.Bridge()
res = {}
N = 20


def run_now(name, launch, txt_match, btn_match, expect_fmt, start_value):
    """click -> read3 straight away. expect_fmt(i) = the text after the i-th click"""
    L.launch(*launch)
    time.sleep(1.5)
    h = b.call(op="hold", match=txt_match)[0]
    assert h["h"], (name, h)
    stats = {"held": 0, "refresh": 0, "fresh": 0, "fresh_after_nocache": 0, "n": N}
    gap_ms = []
    for i in range(1, N + 1):
        # re-hold every round: the held node is a snapshot (it can never see a later change without refresh)
        h = b.call(op="hold", match=txt_match)[0]
        a, _ = b.call(op="act", action="click", match=btn_match)
        assert a["performed"], (name, a)
        want = expect_fmt(i)
        r, _ = b.call(op="read3", h=h["h"], match=txt_match)
        stats["held"] += r["held"] == want
        stats["refresh"] += r["refresh"] == want
        stats["fresh"] += r["fresh"] == want
        r2, _ = b.call(op="read3", h=h["h"], match=txt_match, nocache=True)
        stats["fresh_after_nocache"] += r2["fresh"] == want
        time.sleep(0.15)
    res[name] = stats


def run_later(name, launch, txt_match, btn_match, expect_fmt):
    """click the 'later' button (change after 300 ms) -> time until each read sees the new value"""
    L.launch(*launch)
    time.sleep(1.5)
    out = {"find": [], "find_clear_each": [], "refresh": [], "not_seen": 0}
    k = 0
    for mode in ("find", "find_clear_each", "refresh"):
        for _ in range(5):
            h = b.call(op="hold", match=txt_match)[0]
            k += 1
            a, _ = b.call(op="act", action="click", match=btn_match)
            want = expect_fmt(k)
            req = dict(op="wait_text", match=txt_match, expect=want, timeout_ms=4000)
            if mode == "refresh":
                req.update(mode="refresh", h=h["h"])
            if mode == "find_clear_each":
                req.update(clear_each=True)
            w, _ = b.call(**req)
            if w["seen"]:
                out[mode].append(round(w["ms"]))
            else:
                out["not_seen"] += 1
            time.sleep(0.6)
    res[name] = out


# View
run_now("view_now", (".StaleActivity",), {"id": "val_view"}, {"id": "btn_set"}, lambda i: f"v{i}", "v0")
run_later("view_later", (".StaleActivity",), {"id": "val_view"}, {"id": "btn_later"}, lambda i: f"v{i}")
# Compose (rid on, so the tags work as ids)
run_now("compose_now", (".ComposeActivity", "--ez", "rid", "true", "--ei", "n", "20"), {"id": "txt_status"}, {"id": "btn_inc"}, lambda i: f"Count: {i}", "Count: 0")
run_later("compose_later", (".ComposeActivity", "--ez", "rid", "true", "--ei", "n", "20"), {"id": "txt_status"}, {"id": "btn_inc_later"}, lambda i: f"Count: {i}")

b.close()
json.dump(res, open("out/result-m2-stale.json", "w", encoding="utf-8"), indent=1)
print(json.dumps(res, indent=1))
