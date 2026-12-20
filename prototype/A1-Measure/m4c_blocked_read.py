"""A-1 measurement 4c: reads of an app whose main thread is blocked (before the ANR dialog shows): how long do tree / find / act / refresh take?"""
import json, subprocess, time
import a1lib as L
b = L.Bridge(); res = []
for run in range(3):
    L.launch(".AnrActivity"); time.sleep(1.5)
    h = b.call(op="hold", match={"id": "anr_status"})[0]
    b.call(op="act", action="click", match={"id": "btn_block"}); time.sleep(0.6)   # blocked from here
    inj = subprocess.Popen(L.ADB + ["shell", "input", "keyevent", "20"], stdout=subprocess.DEVNULL); t0 = time.time()
    out = {}
    time.sleep(0.5)
    r, ms = b.call(op="wins"); out["wins_ms"] = round(ms, 1); out["wins"] = [(w["type"], w.get("title", "")[:20]) for w in r["windows"]]
    r, ms = b.call(op="tree"); out["tree_ms"] = round(ms); out["tree_t"] = round(time.time() - t0, 2); out["tree_nodes"] = r.get("stat", {}).get("nodes"); out["tree_windows"] = [(w["type"], w.get("pkg"), "root" in w) for w in r["windows"]]
    r, ms = b.call(op="find", match={"id": "anr_status"}, nocache=True); out["find_ms"] = round(ms); out["find_found"] = r.get("found")
    r, ms = b.call(op="read3", h=h["h"], match={"id": "anr_status"}); out["read3_ms"] = round(ms); out["refresh_ok"] = r.get("refreshed_ok"); out["read3"] = (r.get("held"), r.get("refresh"), r.get("fresh"))
    out["t_after"] = round(time.time() - t0, 2)
    res.append(out); print(json.dumps(out, ensure_ascii=False))
    inj.wait(timeout=60); time.sleep(1); L.sh("shell", "am", "force-stop", L.SAMPLE); time.sleep(1.5)
json.dump(res, open("out/result-m4c-blocked-read.json", "w"), indent=1)
