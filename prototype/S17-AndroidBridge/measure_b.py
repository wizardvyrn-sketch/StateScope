"""S-17 method B (bridge): tree read time, semantic actions per part, windows (dialog / permission / ANR / crash), 1-second dialog.
Results -> out/result-b.json. Run with `uiautomator dump` NOT in use (UiAutomation can be held by one client only)."""
import json
import re
import sys
import time
import traceback

from s17lib import *

R = {}
b = None


def section(name):
    print(f"\n== {name}", flush=True)


def guarded(name, fn):
    section(name)
    try:
        R[name] = fn()
        print(json.dumps(R[name], ensure_ascii=False)[:1400], flush=True)
    except Exception:
        R[name] = {"error": traceback.format_exc().splitlines()[-1]}
        print("ERROR", R[name], flush=True)
        traceback.print_exc()


def text_of(rid):
    t, _ = b.call(op="tree")
    hits = find_nodes(t, id=rid)
    return hits[0][1].get("text") if hits else None


def act(action, value=None, **m):
    req = {"op": "act", "action": action, "match": m}
    if value is not None: req["value"] = value
    r, ms = b.call(**req)
    r["rt_ms"] = ms
    return r


def wins():
    r, ms = b.call(op="windows")
    out = []
    for w in r["windows"]:
        out.append({"type": w["type"], "layer": w["layer"], "active": w["active"], "focused": w["focused"],
                    "pkg": w.get("pkg"), "title": w.get("title", "")})
    return out, ms


TYPE = {1: "APPLICATION", 2: "INPUT_METHOD", 3: "SYSTEM", 4: "ACCESSIBILITY_OVERLAY", 5: "SPLIT_SCREEN_DIVIDER", 6: "MAGNIFICATION_OVERLAY"}


def brief(ws):
    return [f"{TYPE.get(w['type'], w['type'])}/L{w['layer']}/{'A' if w['active'] else '-'}{'F' if w['focused'] else '-'}/{(w['pkg'] or '?').split('.')[-1]}/{w['title'][:18]}" for w in ws]


# ---------------------------------------------------------------- B1
def tree_time():
    out = {}
    for n in (0, 100, 500, 2000):
        cold = []                       # first read right after the screen was built (client-side cache empty)
        for k in range(5):
            launch(n)
            r, ms = b.call(op="tree"); cold.append(ms)
        rt, rd, se, st = [], [], [], None
        for i in range(10):
            r, ms = b.call(op="tree")
            rt.append(ms); rd.append(r["stat"]["read_ms"]); se.append(r["stat"]["ser_ms"]); st = r["stat"]
        wl = []
        for i in range(10):
            r, ms = b.call(op="windows"); wl.append(ms)
        out[f"n{n}"] = {"nodes": st["nodes"], "windows": st["windows"], "bytes": st["bytes"], "runs": 10,
                        "cold_first_read_median_ms": med(cold), "cold_first_read_max_ms": max(cold), "cold_runs": 5,
                        "roundtrip_median_ms": med(rt), "roundtrip_max_ms": max(rt),
                        "inproc_read_median_ms": med(rd), "inproc_ser_median_ms": med(se),
                        "windows_only_median_ms": med(wl), "windows_only_max_ms": max(wl)}
    return out


# ---------------------------------------------------------------- B2
def semantic():
    out = {}
    launch(0)
    r = act("click", id="btn_ok"); out["button"] = {"performed": r["performed"], "effect": text_of("status") == "clicked 1", "ms": r["rt_ms"]}
    r = act("set_text", value="hello", id="edit_name"); out["edittext_set_text"] = {"performed": r["performed"], "effect": text_of("edit_name") == "hello"}
    r = act("click", id="chk_agree"); out["checkbox"] = {"performed": r["performed"], "effect": text_of("status") == "agree=true"}
    r = act("click", id="spin"); time.sleep(0.8)
    ws, _ = wins(); opened = len(ws)
    r2 = act("click", text="Beta")
    time.sleep(0.4)
    out["spinner"] = {"open_performed": r["performed"], "windows_while_open": brief(ws), "item_performed": r2["performed"],
                      "item_via_ancestor": r2.get("via_ancestor"), "effect": text_of("status") == "spin=Beta"}
    # list rows
    launch(0, ".ListScreen"); time.sleep(0.5)
    r = act("click", text="Item 3"); time.sleep(0.4)
    out["listview_row"] = {"performed": r["performed"], "via_ancestor": r.get("via_ancestor"), "effect": text_of("list_header") == "row=3"}
    r = act("click", text="Item 5")
    # a click on something that does not exist or that ignores clicks is reported, not faked
    r = act("click", id="no_such_id"); out["missing_part"] = {"found": r["found"], "performed": r["performed"]}
    return out


def settings_rows():
    out = {}
    sh("shell", "am", "start", "-n", "com.android.settings/.Settings"); time.sleep(2.5)
    t, ms = b.call(op="tree")
    rv = find_nodes(t, cls="RecyclerView")
    out["recyclerview_seen"] = len(rv)
    out["tree_ms"] = ms
    out["nodes"] = t["stat"]["nodes"]
    if rv:
        w, rvn = rv[0]
        texts = [n.get("text") for n in walk(rvn) if n.get("text")]
        out["row_texts_sample"] = len(texts)
        target = None
        for n in walk(rvn):
            if n.get("text") and n.get("text") not in ("Settings",) and n.get("text") == texts[0]:
                target = n["text"]; break
        before = {n.get("text") for _, n in find_nodes(t) if False} or set(texts)
        r = act("click", text=target)
        time.sleep(1.5)
        t2, _ = b.call(op="tree")
        after = [n.get("text") for ww, n in [(None, x) for x in walk(t2["windows"][0]["root"])] if n.get("text")] if t2["windows"] else []
        out["row_click"] = {"performed": r["performed"], "via_ancestor": r.get("via_ancestor"), "screen_changed": set(after) != set(texts)}
        b.call(op="back"); time.sleep(0.8)
    # Compose: look for it in a few system screens (no Compose app can be built without Gradle / Kotlin)
    compose = {}
    for name, intent in (("apps", "android.settings.MANAGE_ALL_APPLICATIONS_SETTINGS"), ("notif", "android.settings.NOTIFICATION_SETTINGS"),
                         ("apps_default", "android.settings.MANAGE_DEFAULT_APPS_SETTINGS"), ("battery", "android.settings.BATTERY_SAVER_SETTINGS")):
        sh("shell", "am", "start", "-a", intent); time.sleep(2.0)
        t, _ = b.call(op="tree")
        cmp_nodes = [n for _, n in find_nodes(t) if "compose" in n.get("cls", "").lower()]
        ids = [n.get("id") for _, n in find_nodes(t) if n.get("id") and "compose" not in n.get("id", "")]
        compose[name] = {"compose_class_nodes": len(cmp_nodes), "nodes": t["stat"]["nodes"]}
        b.call(op="back")
    out["compose_search"] = compose
    return out


# ---------------------------------------------------------------- B3
def pidof():
    o, _ = sh("shell", "pidof", SAMPLE)
    return o.strip()


def windows_views():
    out = {}
    launch(0)
    base, _ = wins(); out["base"] = brief(base)
    act("click", id="btn_dialog"); time.sleep(0.8)
    d, _ = wins(); out["alertdialog"] = brief(d)
    tt, _ = b.call(op="tree")
    out["alertdialog_texts"] = sorted({n.get("text") for _, n in find_nodes(tt) if n.get("text") in ("Confirm", "Proceed?", "Yes", "No", "OK button")})
    act("click", text="No"); time.sleep(0.5)
    # runtime permission
    act("click", id="btn_perm"); time.sleep(2.0)
    p, ms = wins(); out["permission"] = brief(p)
    tt, _ = b.call(op="tree")
    cand = [n.get("text") for _, n in find_nodes(tt) if n.get("text") and re.match(r"(?i)don.t allow", n.get("text"))]
    out["permission_deny_button"] = bool(cand)
    if cand: act("click", text=cand[0])
    time.sleep(0.8)
    return out


def anr():
    out = {}
    launch(0)
    act("click", id="btn_anr")                       # UI thread blocked for 15 s
    t0 = time.perf_counter()
    sh("shell", "input", "tap", "540", "300")        # a real input event that the blocked app cannot take -> ANR after ~5 s
    polls = []
    anr_seen = None
    while time.perf_counter() - t0 < 14:
        s = time.perf_counter()
        try:
            ws, ms = wins()
        except Exception as e:
            polls.append({"t": round(s - t0, 1), "err": str(e)[:40]}); break
        polls.append({"t": round(s - t0, 1), "ms": round(ms), "n": len(ws)})
        if anr_seen is None and any((w["pkg"] == "android" or "responding" in w["title"].lower() or "isn" in w["title"].lower()) for w in ws):
            anr_seen = {"at_s": round(s - t0, 1), "windows": brief(ws)}
        time.sleep(0.5)
    out["anr_dialog"] = anr_seen
    out["poll_count"] = len(polls)
    out["poll_max_ms"] = max((p.get("ms", 0) for p in polls), default=0)
    out["poll_blocked_gt_1s"] = sum(1 for p in polls if p.get("ms", 0) > 1000)
    tt, _ = b.call(op="tree")
    closers = [n.get("text") for _, n in find_nodes(tt) if n.get("text") in ("Close app", "Wait")]
    out["anr_buttons"] = closers
    if "Close app" in closers: act("click", text="Close app")
    time.sleep(1.5)
    out["pid_after_close"] = pidof() or None
    return out


def death_kinds():
    out = {}
    def crash_buf():
        o, _ = sh("logcat", "-b", "crash", "-d", "-v", "brief")
        return o
    def state(label, pre_pid):
        time.sleep(2.5)
        pid = pidof()
        cb = crash_buf()
        ws, _ = wins()
        dlg = [w for w in ws if w["pkg"] == "android" or "stopped" in w["title"].lower() or "keeps" in w["title"].lower()]
        ev, _ = sh("logcat", "-b", "events", "-d", "-v", "brief", "-s", "am_crash", "am_proc_died", "am_kill")
        return {"pid_before": bool(pre_pid), "pid_after": bool(pid), "crash_buffer_fatal": "FATAL EXCEPTION" in cb and SAMPLE in cb,
                "crash_dialog_window": bool(dlg), "am_crash_event": "am_crash" in ev}
    # crash
    launch(0); sh("logcat", "-b", "all", "-c"); pre = pidof()
    act("click", id="btn_crash")
    out["crash"] = state("crash", pre)
    try:
        tt, _ = b.call(op="tree"); c = [n.get("text") for _, n in find_nodes(tt) if n.get("text") in ("Close app", "OK")]
        if "Close app" in c: act("click", text="Close app")
    except Exception: pass
    time.sleep(1)
    # our own force-stop
    launch(0); sh("logcat", "-b", "all", "-c"); pre = pidof()
    sh("shell", "am", "force-stop", SAMPLE)
    out["force_stop"] = state("force_stop", pre)
    # process killed from outside (no crash record)
    launch(0); sh("logcat", "-b", "all", "-c"); pre = pidof()
    o, _ = sh("shell", "kill", "-9", pre)
    if "ermission" in o or "not permitted" in o.lower():
        sh("root"); time.sleep(2)
        o, _ = sh("shell", "kill", "-9", pre)
        out["kill_needed_root"] = True
    out["kill9"] = state("kill9", pre)
    for k in ("crash", "force_stop", "kill9"):
        s = out[k]
        gone = s["pid_before"] and not s["pid_after"]
        cls = "alive" if not gone else ("crash" if (s["crash_buffer_fatal"] or s["am_crash_event"]) else ("unexplained_death"))
        out[k]["classified"] = cls
    return out


# ---------------------------------------------------------------- B4
def flash():
    launch(0)
    N = 20
    cap_poll = cap_evt = cap_win = 0
    reads, lat = [], []
    for i in range(N):
        time.sleep(1.5)
        ev0 = max([e["seq"] for e in b.call(op="events", since=0)[0]["events"]] or [0])
        base, _ = wins(); nbase = len(base)
        t0 = time.perf_counter()
        act("click", id="btn_flash")
        seen_poll = seen_win = False
        first = None
        while time.perf_counter() - t0 < 1.5:
            r, ms = b.call(op="tree"); reads.append(ms)
            if len(r["windows"]) > nbase: seen_win = True
            if find_nodes(r, text="gone in 1s") and not seen_poll:
                seen_poll = True; first = (time.perf_counter() - t0) * 1000
        evs = b.call(op="events", since=ev0)[0]["events"]
        seen_evt = any(e["type"].endswith("WINDOW_STATE_CHANGED") and e["cls"].endswith("AlertDialog") for e in evs)
        cap_poll += seen_poll; cap_evt += seen_evt; cap_win += seen_win
        if first: lat.append(first)
    return {"trials": N, "captured_by_tree_polling": cap_poll, "window_added_seen": cap_win, "captured_by_event": cap_evt,
            "tree_reads": len(reads), "tree_read_median_ms": med(reads), "first_seen_median_ms": med(lat) if lat else None}


if __name__ == "__main__":
    b = Bridge()
    print("bridge hello:", b.hello, flush=True)
    try:
        only = set(sys.argv[1:])
        for name, fn in (("tree_time", tree_time), ("semantic", semantic), ("settings_rows", settings_rows), ("windows_views", windows_views),
                         ("anr", anr), ("death_kinds", death_kinds), ("flash", flash)):
            if only and name not in only: continue
            guarded(name, fn)
    finally:
        json.dump(R, open("out/result-b.json", "w"), indent=1, ensure_ascii=False)
        b.close()
    print("\nwritten out/result-b.json")
