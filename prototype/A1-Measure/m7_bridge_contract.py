"""1.63A check, part 2: the StateScope bridge (android/bridge) promises, called straight from Python.
hello (bad / good token), windows (display / activity / seq / dialog tree only), find (id / name / anc / rows / fresh),
act (click via_ancestor / max_up 0 / set_text / stale ref), back, blocked during an ANR.
Needs the bridge installed from android/bridge/out/statescope-bridge.apk and the A1 sample (debug).
    A1_SERIAL=emulator-5554 python -X utf8 m7_bridge_contract.py <path to statescope-bridge.apk> [label]
"""
import json
import socket
import subprocess
import sys
import time

import a1lib as L

APK = sys.argv[1]
LABEL = sys.argv[2] if len(sys.argv) > 2 else "api35"
PKG = L.SAMPLE
TOKEN = "t0k-" + str(int(time.time()))
res = {"label": LABEL, "checks": {}, "timing_ms": {}}
chk = res["checks"]


def ok(name, cond, detail=None):
    chk[name] = {"ok": bool(cond)} if detail is None else {"ok": bool(cond), "detail": detail}
    print(("PASS " if cond else "FAIL ") + name + ("" if detail is None else "  " + str(detail)[:200]))


def timing(name, xs):
    res["timing_ms"][name] = {"n": len(xs), "median": round(L.med(xs), 1), "max": round(max(xs), 1)}


# ---- install + start
L.sh("shell", "am", "force-stop", "dev.statescope.bridge")
L.sh("uninstall", "dev.statescope.bridge")
out, _ = L.sh("install", "-r", APK)
res["install"] = out.strip().splitlines()[-1] if out.strip() else ""
proc = subprocess.Popen(L.ADB + ["shell", "am", "instrument", "-w", "-e", "port", "7720", "-e", "token", TOKEN, "dev.statescope.bridge/.Bridge"],
                        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
fw, _ = L.sh("forward", "tcp:0", "tcp:7720")
hostport = int(fw.strip().splitlines()[-1])
time.sleep(2)


class C:
    def __init__(self):
        self.s = socket.create_connection(("127.0.0.1", hostport), timeout=20)
        self.s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        self.f = self.s.makefile("rw", encoding="utf-8", newline="\n")

    def call(self, **req):
        t = time.perf_counter()
        self.f.write(json.dumps(req) + "\n")
        self.f.flush()
        line = self.f.readline()
        ms = (time.perf_counter() - t) * 1000
        return (json.loads(line) if line else None), ms

    def close(self):
        try:
            self.s.close()
        except Exception:
            pass


# 1. hello
bad = None
for _ in range(120):         # the instrumentation takes a moment to listen (longer on a first start): a connection that is answered with a line means it is up
    try:
        cand = C()
        cand.f.write(json.dumps({"op": "hello", "token": "probe"}) + "\n")
        cand.f.flush()
        if cand.f.readline():
            cand.close()
            bad = C()
            break
        cand.close()
    except Exception:
        pass
    time.sleep(0.5)
r, _ = bad.call(op="hello", token="wrong")
closed = bad.f.readline() == ""
ok("hello: wrong token is refused and the connection is cut", r and r.get("ok") is False and closed, r)
bad.close()
nh = C()
r3, _ = nh.call(op="windows")
ok("windows without hello is refused", r3 and r3.get("ok") is False, r3)
nh.close()
time.sleep(0.3)
c = C()
r, ms = c.call(op="hello", token=TOKEN)
ok("hello: right token", r and r.get("ok") is True and r.get("protocol") == 1, r)


def ref_of(hit):
    return hit["ref"]


def find(c, *specs, cache=False):
    return c.call(op="find", specs=[dict(key=k, **s) for k, s in specs], cache=cache)


# 2. windows
L.launch(".ScenarioActivity")
time.sleep(1.5)
ms_list, r = [], None
for _ in range(30):
    r, ms = c.call(op="windows", pkg=PKG)
    ms_list.append(ms)
timing("windows", ms_list)
wins = r["windows"]
main = [w for w in wins if w.get("pkg") == PKG]
ok("windows: display {w,h}", isinstance(r.get("display"), dict) and r["display"].get("w", 0) > 0, r.get("display"))
ok("windows: seq is a number", isinstance(r.get("seq"), int), r.get("seq"))
ok("windows: activity of the front package", r.get("activity", "").endswith("ScenarioActivity"), r.get("activity"))
ok("windows: main window found by pkg, no tree on it", len(main) == 1 and "root" not in main[0], [(w["type"], w.get("pkg"), "root" in w) for w in wins])
ok("windows: every window has a bounds string 'l,t,r,b'", all(len(w.get("b", "").split(",")) == 4 for w in wins))

# 3. find + act: type, click
r, ms = find(c, ("name", {"id": "fld_name"}), ("greet", {"id": "btn_greet"}), ("greeting", {"id": "txt_greeting"}), ("confirm", {"id": "btn_confirm"}))
hits = r["hits"]
ok("find: all 4 by id", all(len(hits[k]) == 1 for k in hits), {k: len(v) for k, v in hits.items()})
SDK_INT = int(L.sh("shell", "getprop", "ro.build.version.sdk")[0].strip())
ok("find: fresh flag is true", r.get("fresh") is True, r.get("fresh"))    # 1.63B: true on API 33 too (refresh), 1.63A returned false there
ok("find: how is 'clear' on API 34+ and 'refresh' below (1.63B)", r.get("how") == ("clear" if SDK_INT >= 34 else "refresh"), {"sdk": SDK_INT, "how": r.get("how")})
r2, _ = find(c, ("greet", {"id": "btn_greet"}), cache=True)
ok("find: cache=true says how 'cache' and does not refresh", r2.get("how") == "cache" and r2.get("fresh") is False, {"how": r2.get("how"), "fresh": r2.get("fresh")})
ok("find: node has ref / id / cls / st / win / anc", all(x in hits["greet"][0] for x in ("ref", "id", "cls", "st", "win", "anc")), sorted(hits["greet"][0].keys()))
ok("find: id is the full resource id, anc is a list of short ids", hits["greet"][0]["id"].endswith(":id/btn_greet") and isinstance(hits["greet"][0]["anc"], list), hits["greet"][0].get("anc"))
ms_list = [find(c, ("greet", {"id": "btn_greet"}), ("greeting", {"id": "txt_greeting"}), ("name", {"id": "fld_name"}))[1] for _ in range(30)]
timing("find_3_specs_fresh", ms_list)
ms_list = [find(c, ("greet", {"id": "btn_greet"}), cache=True)[1] for _ in range(30)]
timing("find_1_spec_cached", ms_list)
r, _ = find(c, ("byname", {"name": "GREET"}))   # Material buttons report their text in capitals
ok("find: by name (text)", len(r["hits"]["byname"]) == 1, {k: len(v) for k, v in r["hits"].items()})
r, _ = find(c, ("orig", {"name": "Greet"}))      # 1.63B: name ignores case, so the text as written in the layout finds the button too
ok("find: by name in the original case ('Greet' finds the 'GREET' button, 1.63B)", len(r["hits"]["orig"]) == 1, {k: len(v) for k, v in r["hits"].items()})

act_ms = []
a, ms = c.call(op="act", ref=ref_of(hits["name"][0]), action="set_text", value="Alice"); act_ms.append(ms)
ok("act: set_text", a.get("performed") is True, a)
r, _ = find(c, ("name", {"id": "fld_name"}))
a, ms = c.call(op="act", ref=ref_of(hits["greet"][0]), action="click", max_up=0); act_ms.append(ms)
ok("act: click", a.get("performed") is True and "via_ancestor" not in a, a)
time.sleep(0.2)
r, _ = find(c, ("greeting", {"id": "txt_greeting"}), ("name", {"id": "fld_name"}))
ok("value after the actions: 'Hello, Alice'", r["hits"]["greeting"][0].get("text") == "Hello, Alice", r["hits"]["greeting"][0].get("text"))
ok("set_text value is read back", r["hits"]["name"][0].get("text") == "Alice", r["hits"]["name"][0].get("text"))
timing("act", act_ms)

# 4. stale ref
old = ref_of(hits["greet"][0])
L.launch(".ScenarioActivity")
time.sleep(1.2)
a, _ = c.call(op="act", ref=old, action="click", max_up=0)
ok("act: an old ref is refused as stale", a.get("performed") is False and "stale" in (a.get("error") or ""), a)

# 5. dialog: tree attached only to the dialog (and SYSTEM) window, find inside it, click OK, back dismisses
r, _ = find(c, ("confirm", {"id": "btn_confirm"}))
a, _ = c.call(op="act", ref=ref_of(r["hits"]["confirm"][0]), action="click", max_up=0)
time.sleep(0.8)
r, ms = c.call(op="windows", pkg=PKG)
dlg = [w for w in r["windows"] if w.get("pkg") == PKG and "root" in w]
ok("windows: the dialog window carries its tree", len(dlg) == 1 and dlg[0].get("title") == "Confirm", [(w.get("title"), "root" in w) for w in r["windows"]])
r, _ = find(c, ("ok", {"id": "button1"}), ("cancel", {"id": "button2"}), ("title", {"id": "alertTitle"}), ("greeting", {"id": "txt_greeting"}))
ok("find: dialog buttons and title (button1 / button2 / alertTitle)", all(len(r["hits"][k]) == 1 for k in ("ok", "cancel", "title")), {k: len(v) for k, v in r["hits"].items()})
ok("find: the covered main window is not readable while the dialog is up (A-1)", len(r["hits"]["greeting"]) == 0, len(r["hits"]["greeting"]))
b, ms = c.call(op="back")
ok("back: performed", b.get("performed") is True, b)
time.sleep(0.6)
r, _ = find(c, ("confirmed", {"id": "txt_confirmed"}))
ok("back closes the dialog (cancel listener ran: 'dismissed')", r["hits"]["confirmed"] and r["hits"]["confirmed"][0].get("text") == "dismissed", r["hits"]["confirmed"][0].get("text") if r["hits"]["confirmed"] else None)
r, _ = find(c, ("confirm", {"id": "btn_confirm"}))
c.call(op="act", ref=ref_of(r["hits"]["confirm"][0]), action="click", max_up=0); time.sleep(0.6)
r, _ = find(c, ("ok", {"id": "button1"}))
a, _ = c.call(op="act", ref=ref_of(r["hits"]["ok"][0]), action="click", max_up=0); time.sleep(0.5)
r, _ = find(c, ("confirmed", {"id": "txt_confirmed"}))
ok("click OK in the dialog -> 'confirmed'", r["hits"]["confirmed"][0].get("text") == "confirmed", r["hits"]["confirmed"][0].get("text"))

# 6. list: rows, via_ancestor, max_up 0
L.launch(".RvActivity", "--ei", "n", "300")
time.sleep(1.5)
r, _ = find(c, ("list", {"id": "rv_list"}), ("label", {"id": "row_label"}))
ok("find: rows = whole list size (300), only visible rows are in the tree", r["hits"]["list"][0].get("rows") == 300 and 5 < len(r["hits"]["label"]) < 40, (r["hits"]["list"][0].get("rows"), len(r["hits"]["label"])))
lab = r["hits"]["label"][0]
a0, _ = c.call(op="act", ref=ref_of(lab), action="click", max_up=0)
ok("act: click on a label inside a clickable row with max_up 0 -> not performed", a0.get("performed") is False, a0)
a3, _ = c.call(op="act", ref=ref_of(lab), action="click", max_up=3)
ok("act: click with max_up 3 -> performed via_ancestor 1", a3.get("performed") is True and a3.get("via_ancestor") == 1, a3)
time.sleep(0.3)
r, _ = find(c, ("status", {"id": "rv_status"}))
ok("the click reached the row (status text)", r["hits"]["status"][0].get("text", "").startswith("Clicked:") and r["hits"]["status"][0].get("text") != "Clicked: none", r["hits"]["status"][0].get("text"))

# 7. Compose: testTag as id, fresh value after a click (the stale-cache case)
L.launch(".ComposeActivity", "--ez", "rid", "true", "--ei", "n", "50")
time.sleep(2)
fresh_ok = 0
for i in range(1, 41):
    r, _ = find(c, ("inc", {"id": "btn_inc"}), ("st", {"id": "txt_status"}))
    c.call(op="act", ref=ref_of(r["hits"]["inc"][0]), action="click", max_up=0)
    r, _ = find(c, ("st", {"id": "txt_status"}))      # right after the click, cache cleared by find
    good = r["hits"]["st"][0].get("text") == f"Count: {i}"
    fresh_ok += good
    if not good:
        late = []
        for dly in (0.05, 0.1, 0.2, 0.4):
            time.sleep(dly)
            rr, _ = find(c, ("st", {"id": "txt_status"}))
            late.append((dly, rr["hits"]["st"][0].get("text")))
        res.setdefault("compose_late_reads", []).append({"i": i, "first_read": r["hits"]["st"][0].get("text"), "later": late})
res["compose_fresh_right_after_click"] = f"{fresh_ok}/40"
late_fixed = sum(1 for x in res.get("compose_late_reads", []) if x["later"][-1][1] == f"Count: {x['i']}")
ok("Compose: value right after a click (cache cleared) is current, or current again within 0.4 s (A-1 plain read was 1/20)", fresh_ok + late_fixed == 40, f"{fresh_ok}/40 at once, {late_fixed} more within 0.4 s, fresh={r.get('fresh')}")
cached = 0
for i in range(41, 51):
    r, _ = find(c, ("inc", {"id": "btn_inc"}))
    c.call(op="act", ref=ref_of(r["hits"]["inc"][0]), action="click", max_up=0)
    r, _ = find(c, ("st", {"id": "txt_status"}), cache=True)
    cached += r["hits"]["st"][0].get("text") == f"Count: {i}"
res["compose_cache_true_fresh_values"] = f"{cached}/10"

# 8. ANR: blocked
L.launch(".AnrActivity")
time.sleep(1.5)
c.call(op="windows", pkg=PKG)      # the host polls windows all the time: the window's package is known before the block
r, _ = find(c, ("block", {"id": "btn_block"}))
c.call(op="act", ref=ref_of(r["hits"]["block"][0]), action="click", max_up=0)
time.sleep(0.6)
inj = subprocess.Popen(L.ADB + ["shell", "input", "keyevent", "20"], stdout=subprocess.DEVNULL)
t0 = time.time()
time.sleep(1.0)
w_ms, blocked_seen, first = [], 0, None
for _ in range(8):
    r, ms = c.call(op="windows", pkg=PKG)
    w_ms.append(ms)
    m = [w for w in r["windows"] if w.get("blocked")]
    res.setdefault("blocked_reads", []).append([(w["type"], w.get("pkg"), w.get("blocked")) for w in r["windows"]])
    if m and m[0].get("pkg") == PKG:
        blocked_seen += 1
        first = first or (round(time.time() - t0, 2), m[0].get("type"), m[0].get("title"))
    time.sleep(0.2)
timing("windows_while_blocked", w_ms)
ok("windows: the blocked main window is marked blocked (before the ANR dialog), reads stay fast", blocked_seen >= 6 and max(w_ms) < 1500, {"blocked_seen": blocked_seen, "max_ms": round(max(w_ms)), "first": first})
r, ms = find(c, ("status", {"id": "anr_status"}))
res["timing_ms"]["find_while_blocked_once"] = round(ms)
ok("find: during the block returns promptly with blocked: true and no hit", r.get("blocked") is True and len(r["hits"]["status"]) == 0 and ms < 3000, {"ms": round(ms), "blocked": r.get("blocked")})
# wait for the ANR dialog
anr = None
t_end = time.time() + 12
while time.time() < t_end:
    r, ms = c.call(op="windows", pkg=PKG)
    s = [w for w in r["windows"] if w["type"] == 3 and w.get("pkg") == "android"]
    if s:
        anr = (round(time.time() - t0, 2), "root" in s[0])
        break
    time.sleep(0.1)
ok("windows: ANR dialog appears as a SYSTEM window (pkg android) with its tree", anr is not None and anr[1], anr)
if anr:
    r, _ = find(c, ("close", {"id": "aerr_close"}), ("wait", {"id": "aerr_wait"}))
    ok("find: aerr_close / aerr_wait inside the ANR dialog", len(r["hits"]["close"]) == 1 and len(r["hits"]["wait"]) == 1, {k: len(v) for k, v in r["hits"].items()})
    a, _ = c.call(op="act", ref=ref_of(r["hits"]["close"][0]), action="click", max_up=0)
    ok("act: Close app in the ANR dialog", a.get("performed") is True, a)
inj.wait(timeout=60)
time.sleep(1)

# 9. quit
q, _ = c.call(op="quit")
ok("quit", q and q.get("ok") is True, q)
c.close()
try:
    proc.wait(timeout=10)
except Exception:
    proc.terminate()
L.sh("forward", "--remove", f"tcp:{hostport}")
L.sh("shell", "am", "force-stop", PKG)
res["summary"] = {"pass": sum(1 for v in chk.values() if v["ok"]), "fail": [k for k, v in chk.items() if not v["ok"]]}
json.dump(res, open(f"out/result-m7-{LABEL}.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print(json.dumps({"summary": res["summary"], "timing_ms": res["timing_ms"], "install": res["install"]}, ensure_ascii=False, indent=1))
