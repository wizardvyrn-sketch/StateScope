"""1.63A check, part 4b: below the clearCache() API level (API 33 here): is refresh() a way to get a current Compose value?
Uses the A-1 measurement bridge (out/bridge.apk), never calls clearCache.   A1_SERIAL=... python -X utf8 m8_refresh_floor.py <label>"""
import json, sys, time
import a1lib as L
label = sys.argv[1]
b = L.Bridge()
res = {"label": label, "sdk": b.hello.get("sdk")}
L.launch(".ComposeActivity", "--ez", "rid", "true", "--ei", "n", "20")
time.sleep(2)
st = {"n": 20, "held": 0, "refresh": 0, "fresh_find": 0}
for i in range(1, 21):
    h = b.call(op="hold", match={"id": "txt_status"})[0]
    a, _ = b.call(op="act", action="click", match={"id": "btn_inc"})
    r, _ = b.call(op="read3", h=h["h"], match={"id": "txt_status"})
    want = f"Count: {i}"
    st["held"] += r["held"] == want; st["refresh"] += r["refresh"] == want; st["fresh_find"] += r["fresh"] == want
    time.sleep(0.15)
res["compose_now"] = st
later = {"find": [], "refresh": [], "not_seen": 0}
k = 20
for mode in ("find", "refresh"):
    for _ in range(5):
        h = b.call(op="hold", match={"id": "txt_status"})[0]
        k += 1
        b.call(op="act", action="click", match={"id": "btn_inc_later"})
        req = dict(op="wait_text", match={"id": "txt_status"}, expect=f"Count: {k}", timeout_ms=3000)
        if mode == "refresh": req.update(mode="refresh", h=h["h"])
        w, _ = b.call(**req)
        later[mode].append(round(w["ms"])) if w["seen"] else later.__setitem__("not_seen", later["not_seen"] + 1)
        time.sleep(0.6)
res["compose_later"] = later
b.close()
json.dump(res, open(f"out/result-m8-{label}.json", "w"), indent=1); print(json.dumps(res, indent=1))
