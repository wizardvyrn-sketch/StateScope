"""1.63B recheck, part (c): two things the contract script (m7) does not isolate.
 1. Compose: after a click, is the value from find() current at once and 100 ms later (20 clicks each)? find says how: refresh / clear.
 2. windows.activity from the very FIRST call after hello, with a fresh bridge each trial (so the bridge has no window event stored yet):
      order 'bridge-first': bridge up, then the app is started (am start -W)   [the agent's order since 1.63B]
      order 'app-first'   : the app is already in front, then the bridge starts [the order that left 'activity' empty in 1.63A]
    Counted per trial: the first windows reply has activity ending in ScenarioActivity (yes/no) and how long the hello + first windows took.
A1_SERIAL=emulator-5556 python -X utf8 m10_refresh_activity.py <statescope-bridge.apk> <label> [trials]
"""
import json
import socket
import subprocess
import sys
import time

import a1lib as L

APK, LABEL = sys.argv[1], sys.argv[2]
TRIALS = int(sys.argv[3]) if len(sys.argv) > 3 else 10
PKG = L.SAMPLE
TOKEN = "m10-" + str(int(time.time()))
res = {"label": LABEL, "sdk": int(L.sh("shell", "getprop", "ro.build.version.sdk")[0].strip())}


def start_bridge():
    L.sh("shell", "am", "force-stop", "dev.statescope.bridge")
    time.sleep(0.5)
    proc = subprocess.Popen(L.ADB + ["shell", "am", "instrument", "-w", "-e", "port", "7720", "-e", "token", TOKEN, "dev.statescope.bridge/.Bridge"],
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    hp = int(L.sh("forward", "tcp:0", "tcp:7720")[0].strip().splitlines()[-1])
    return proc, hp


def connect(hp, limit=20):
    t0 = time.time()
    while time.time() - t0 < limit:
        try:
            s = socket.create_connection(("127.0.0.1", hp), timeout=5)
            f = s.makefile("rw", encoding="utf-8", newline="\n")
            f.write(json.dumps({"op": "hello", "token": TOKEN}) + "\n")
            f.flush()
            if f.readline():
                return s, f
            s.close()
        except Exception:
            pass
        time.sleep(0.2)
    raise RuntimeError("bridge did not answer")


def call(f, **req):
    t = time.perf_counter()
    f.write(json.dumps(req) + "\n")
    f.flush()
    line = f.readline()
    return json.loads(line), (time.perf_counter() - t) * 1000


def stop_bridge(proc, hp, f):
    try:
        f.write(json.dumps({"op": "quit"}) + "\n")
        f.flush()
    except Exception:
        pass
    L.sh("forward", "--remove", f"tcp:{hp}")
    try:
        proc.wait(timeout=10)
    except Exception:
        proc.terminate()


# ---- 1. Compose after a click: at once / 100 ms later
proc, hp = start_bridge()
s, f = connect(hp)
L.sh("shell", "am", "force-stop", PKG)
L.launch(".ComposeActivity", "--ez", "rid", "true", "--ei", "n", "50")
time.sleep(2)
hows = set(); freshs = set(); now_ok = late_ok = 0; ms_find = []
for i in range(1, 21):
    r, _ = call(f, op="find", specs=[{"key": "inc", "id": "btn_inc"}])
    ref = r["hits"]["inc"][0]["ref"]
    call(f, op="act", ref=ref, action="click", max_up=0)
    r, ms = call(f, op="find", specs=[{"key": "st", "id": "txt_status"}])
    ms_find.append(ms)
    hows.add(r.get("how")); freshs.add(r.get("fresh"))
    now_ok += r["hits"]["st"][0].get("text") == f"Count: {i}"
    time.sleep(0.1)
    r2, _ = call(f, op="find", specs=[{"key": "st", "id": "txt_status"}])
    late_ok += r2["hits"]["st"][0].get("text") == f"Count: {i}"
res["compose"] = {"clicks": 20, "current_at_once": now_ok, "current_after_100ms": late_ok, "how": sorted(map(str, hows)), "fresh": sorted(map(str, freshs)),
                  "find_ms_median": round(L.med(ms_find), 1), "find_ms_max": round(max(ms_find), 1)}
print(json.dumps(res["compose"]))
stop_bridge(proc, hp, f)
L.sh("shell", "am", "force-stop", PKG)

# ---- 2. activity in the first windows reply
def first_activity(order):
    L.sh("shell", "am", "force-stop", PKG)
    time.sleep(0.5)
    if order == "bridge-first":
        proc, hp = start_bridge()
        s, f = connect(hp)                       # the agent connects first ...
        L.sh("shell", "am", "start", "-W", "-n", f"{PKG}/.ScenarioActivity")   # ... then starts the app
        t0 = time.perf_counter()
        r, ms = call(f, op="windows", pkg=PKG)
    else:
        L.sh("shell", "am", "start", "-W", "-n", f"{PKG}/.ScenarioActivity")   # the app is in front first ...
        time.sleep(1.0)
        proc, hp = start_bridge()
        s, f = connect(hp)                       # ... the bridge learns nothing from events
        t0 = time.perf_counter()
        r, ms = call(f, op="windows", pkg=PKG)
    act = r.get("activity")
    stop_bridge(proc, hp, f)
    return act, round(ms, 1)


res["activity"] = {}
for order in ("bridge-first", "app-first"):
    rows = [first_activity(order) for _ in range(TRIALS)]
    good = sum(1 for a, _ in rows if a and a.endswith("ScenarioActivity"))
    res["activity"][order] = {"trials": TRIALS, "first_reply_has_activity": good, "activities": sorted({str(a) for a, _ in rows}),
                              "first_windows_ms": [m for _, m in rows]}
    print(order, json.dumps(res["activity"][order]))
L.sh("shell", "am", "force-stop", PKG)
json.dump(res, open(f"out/result-m10-{LABEL}.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
