"""S-17 method B, follow-up probes: Compose subtree in a system screen, tree read while the app is blocked (ANR), crash / force-stop / external kill evidence.
Results -> out/result-b2.json. Needs `adb root` (google_apis image) only for the external-kill case."""
import json
import re
import subprocess
import sys
import time
import traceback

from s17lib import *
from measure_b import act, brief, text_of, wins, pidof, TYPE
import measure_b

R = {}


def guarded(name, fn):
    print(f"\n== {name}", flush=True)
    try:
        R[name] = fn()
    except Exception:
        R[name] = {"error": traceback.format_exc().splitlines()[-1]}
        traceback.print_exc()
    print(json.dumps(R[name], ensure_ascii=False)[:1500], flush=True)


def compose_probe():
    out = {}
    sh("shell", "am", "start", "-a", "android.settings.MANAGE_ALL_APPLICATIONS_SETTINGS"); time.sleep(2.5)
    t, _ = measure_b.b.call(op="tree")
    hits = [n for _, n in find_nodes(t) if "compose" in n.get("cls", "").lower()]
    out["compose_nodes"] = len(hits)
    if not hits:
        return out
    sub = list(walk(hits[0]))
    out["subtree_nodes"] = len(sub)
    out["subtree_classes"] = sorted({n.get("cls", "").split(".")[-1] for n in sub})
    out["subtree_nodes_with_id"] = sum(1 for n in sub if n.get("id"))
    out["subtree_clickable"] = sum(1 for n in sub if n.get("st", 0) & 1)
    ct = [n.get("text") for n in sub if n.get("text") and (n.get("st", 0) & 1)]
    tx = [n.get("text") for n in sub if n.get("text")]
    out["subtree_texts"] = len(tx)
    # click the first text inside the Compose subtree (its clickable ancestor is acted on)
    target = (ct or tx or [None])[0]
    if target:
        before = {n.get("text") for _, n in find_nodes(t) if n.get("text")}
        r = act("click", text=target)
        time.sleep(1.5)
        t2, _ = measure_b.b.call(op="tree")
        after = {n.get("text") for _, n in find_nodes(t2) if n.get("text")}
        out["compose_click"] = {"performed": r["performed"], "via_ancestor": r.get("via_ancestor"), "screen_changed": before != after}
    measure_b.b.call(op="back")
    return out


def blocked_app_reads():
    out = {}
    launch(0)
    act("click", id="btn_anr")                      # blocks the app's UI thread for 15 s
    time.sleep(0.5)
    rows = []
    for i in range(3):
        t = time.perf_counter()
        try:
            r, ms = measure_b.b.call(op="windows"); rows.append({"windows_ms": round(ms), "n": len(r["windows"])})
        except Exception as e:
            rows.append({"windows_err": str(e)[:60]})
        t = time.perf_counter()
        try:
            r, ms = measure_b.b.call(op="tree")
            rows.append({"tree_ms": round(ms), "nodes": r["stat"]["nodes"]})
        except Exception as e:
            rows.append({"tree_err": str(e)[:60]})
    out["while_blocked"] = rows
    time.sleep(16)
    sh("shell", "am", "force-stop", SAMPLE)
    return out


def events_tags():
    o, _ = sh("logcat", "-b", "events", "-d", "-v", "brief")
    tags = []
    for l in o.splitlines():
        m = re.match(r"\w/(am_\w+)\s*\(\s*\d+\): \[(.*)\]", l)
        if m and SAMPLE in m.group(2):
            # am_kill: [user, pid, process, adj, reason, elapsed]; reason is e.g. "stop <pkg> due to ..." (force-stop) or "kill background"
            reason = m.group(2).split(",")[4] if m.group(1) == "am_kill" and m.group(2).count(",") >= 4 else ""
            tags.append(m.group(1) + (f"({reason.split(' due')[0].strip()})" if reason else ""))
    return sorted(set(tags))


def deaths():
    out = {}
    def evidence(pre):
        time.sleep(2.5)
        pid = pidof()
        cb, _ = sh("logcat", "-b", "crash", "-d", "-v", "brief")
        try:
            ws, _ = wins()
        except Exception as e:
            ws = []
        return {"died": bool(pre) and not pid, "crash_buffer_fatal": "FATAL EXCEPTION" in cb and SAMPLE in cb,
                "events": events_tags(), "windows": brief(ws)}
    launch(0); sh("logcat", "-b", "all", "-c"); pre = pidof()
    act("click", id="btn_crash"); out["crash"] = evidence(pre)
    time.sleep(1)
    launch(0); sh("logcat", "-b", "all", "-c"); pre = pidof()
    sh("shell", "am", "force-stop", SAMPLE); out["force_stop"] = evidence(pre)
    launch(0); sh("logcat", "-b", "all", "-c"); pre = pidof()
    r = subprocess.run(ADB + ["shell", "kill", "-9", pre], capture_output=True, text=True)
    out["kill9_plain_shell"] = (r.stdout + r.stderr).strip()[-80:]
    if pidof():
        r = subprocess.run(ADB + ["shell", "su", "0", "kill", "-9", pre], capture_output=True, text=True)
        out["kill9_su"] = (r.stdout + r.stderr).strip()[-80:]
    out["kill9"] = evidence(pre)
    # classification rule used by the prototype
    for k in ("crash", "force_stop", "kill9"):
        e = out[k]
        if e["crash_buffer_fatal"] or "am_crash" in e["events"]:
            c = "crash"                    # the crashed process lives on while the "keeps stopping" dialog is up, so look at the record first
        elif not e["died"]:
            c = "alive"
        elif any(t.startswith("am_kill(stop ") for t in e["events"]):
            c = "force_stop"               # StateScope's own close is told apart by its own mark; the same evidence from someone else is "stopped from outside"
        elif any(t.startswith("am_kill(") for t in e["events"]):
            c = "killed_by_system"
        else:
            c = "died_without_crash_record"   # am_proc_died only: killed from outside (low-memory killer, kill -9, ...)
        e["classified"] = c
    return out


if __name__ == "__main__":
    measure_b.b = Bridge()
    try:
        only = set(sys.argv[1:])
        for name, fn in (("compose_probe", compose_probe), ("blocked_app_reads", blocked_app_reads), ("deaths", deaths)):
            if only and name not in only:
                continue
            guarded(name, fn)
    finally:
        json.dump(R, open("out/result-b2.json", "w"), indent=1, ensure_ascii=False)
        measure_b.b.close()
