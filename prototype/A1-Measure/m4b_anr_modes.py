"""A-1 measurement 4: when does an ANR show up (window list, am_anr in the events log), what does the window list look like, and how does it end.
Block the sample's main thread for 15 s (AnrActivity), then send one key event that the blocked app cannot take.
Times are relative to the moment the key event was injected (device clock; the host-device clock offset is measured first).
python -X utf8 m4_anr.py [runs]
"""
import json
import subprocess
import sys
import threading
import time

import a1lib as L

RUNS = int(sys.argv[1]) if len(sys.argv) > 1 else 3
MODE = sys.argv[2] if len(sys.argv) > 2 else "natural"
b = L.Bridge()
res = {"runs": []}


def dev_now():
    """device epoch seconds at the moment of the call, with the host round trip as the error bar"""
    t0 = time.time()
    out, _ = L.sh("shell", "date +%s.%N")
    t1 = time.time()
    return float(out.strip()), (t0 + t1) / 2, (t1 - t0) / 2


class Logcat:
    def __init__(self):
        self.lines = []
        self.p = subprocess.Popen(L.ADB + ["logcat", "-b", "events", "-b", "crash", "-b", "main", "-v", "epoch", "-T", "1"],
                                  stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, encoding="utf-8", errors="replace")
        self.t = threading.Thread(target=self.run, daemon=True)
        self.t.start()

    def run(self):
        for ln in self.p.stdout:
            self.lines.append((time.time(), ln.rstrip()))

    def stop(self):
        self.p.terminate()


def wtypes(r):
    return [(w["id"], w["type"], w.get("title", "")[:30]) for w in r["windows"]]


for run in range(RUNS):
    L.launch(".AnrActivity")
    time.sleep(1.5)
    d0, h0, err = dev_now()
    offset = d0 - h0                      # device clock - host clock
    lc = Logcat()
    time.sleep(0.5)
    base, _ = b.call(op="wins")
    base_set = wtypes(base)
    a, _ = b.call(op="act", action="click", match={"id": "btn_block"})
    t_click = time.time()
    time.sleep(0.6)                       # the app blocks from 0.2 s after the click
    # inject one key event (it cannot be delivered: the main thread sleeps) and record the device time
    inj = subprocess.Popen(L.ADB + ["shell", "date +%s.%N; input keyevent 20; date +%s.%N"], stdout=subprocess.PIPE, text=True)
    t_inj_host = time.time()
    first_new = None
    polls = []
    sys_win = None
    tree_probe = None
    ended = None
    t_end = t_inj_host + 60
    last_set = base_set
    while time.time() < t_end:
        t = time.time()
        r, ms = b.call(op="wins")
        cur = wtypes(r)
        polls.append((t - t_inj_host, round(ms, 1), len(cur)))
        if cur != last_set:
            if first_new is None:
                first_new = {"t": round(t - t_inj_host, 2), "windows": cur}
            last_set = cur
            sysw = [w for w in r["windows"] if w["type"] == 3]
            if sysw and sys_win is None:
                sys_win = {"t": round(t - t_inj_host, 2), "windows": [(w["id"], w["type"], w.get("title", "")[:40]) for w in r["windows"]]}
                # what does a full tree read give while the dialog is up? (it asks the blocked app for its root)
                t2 = time.time()
                tr, tms = b.call(op="tree")
                tree_probe = {"wall_ms": round(tms), "windows": [{"type": w["type"], "pkg": w.get("pkg"), "has_root": "root" in w} for w in tr["windows"]]}
                dlg = [w for w in tr["windows"] if w.get("pkg") == "android" and "root" in w]
                if dlg:
                    tree_probe["dialog_nodes"] = [{k: n.get(k) for k in ("id", "cls", "text", "st")} for n in L.walk(dlg[0]["root"])]
                if MODE in ("wait", "close") and dlg:
                    tc = time.time()
                    ar, arms = b.call(op="act", action="click", match={"id": "android:id/aerr_wait" if MODE == "wait" else "android:id/aerr_close"})
                    tree_probe["click"] = {"mode": MODE, "found": ar.get("found"), "performed": ar.get("performed"), "ms": round(arms), "at": round(tc - t_inj_host, 2)}
            if ended is None and sys_win is not None and not any(w[2].endswith("isn't responding") for w in cur):
                ended = round(t - t_inj_host, 2)
                if MODE == "natural" or True:
                    break
        time.sleep(0.03)
    inj_out = inj.communicate(timeout=60)[0].split()
    d_inj = float(inj_out[0]) if inj_out else None
    d_inj_end = float(inj_out[-1]) if inj_out else None
    time.sleep(1)
    lc.stop()
    # ground truth from the events log, on the device clock -> relative to the injection
    anr = []
    for host_t, ln in lc.lines:
        if "statescope.a1" in ln or "ANR in" in ln or "am_anr" in ln:
            try:
                ts = float(ln.split()[0])
            except Exception:
                ts = None
            anr.append({"rel_s": round(ts - d_inj, 2) if (ts and d_inj) else None, "line": ln[:150]})
    # state after
    time.sleep(1)
    after, _ = b.call(op="wins")
    st, _ = b.call(op="find", match={"id": "anr_status"}, nocache=True)
    run_res = {
        "baseline_windows": base_set,
        "click_performed": a.get("performed"),
        "clock_offset_err_ms": round(err * 1000),
        "input_returned_after_s": round(d_inj_end - d_inj, 2) if d_inj and d_inj_end else None,
        "first_window_change": first_new,
        "system_window": sys_win,
        "tree_probe_while_dialog": tree_probe,
        "dialog_gone_at_s": ended,
        "wins_poll_ms_median": round(L.med([p[1] for p in polls]), 1),
        "wins_poll_ms_max": max(p[1] for p in polls),
        "wins_polls": len(polls),
        "log": anr,
        "windows_after": wtypes(after),
        "status_after": [n.get("text") for n in st.get("nodes", [])],
    }
    res["runs"].append(run_res)
    print(json.dumps(run_res, ensure_ascii=False, indent=1))
    L.sh("shell", "am", "force-stop", L.SAMPLE)
    time.sleep(2)

b.close()
json.dump(res, open("out/result-m4-anr-" + MODE + ".json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
