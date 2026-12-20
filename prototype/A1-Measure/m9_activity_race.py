"""1.63A check, part 4c: is 'activity' known when the app was started BEFORE the bridge? (the agent starts the app and the bridge in this order)
A1_SERIAL=... python -X utf8 m9_activity_race.py <statescope-bridge.apk>"""
import json, socket, subprocess, sys, time
import a1lib as L
APK = sys.argv[1]; TOKEN = "race"
L.sh("shell", "am", "force-stop", "dev.statescope.bridge"); L.sh("uninstall", "dev.statescope.bridge"); L.sh("install", "-r", APK)
L.sh("shell", "am", "start", "-S", "-W", "-n", f"{L.SAMPLE}/.ScenarioActivity"); time.sleep(1.5)       # app first
proc = subprocess.Popen(L.ADB + ["shell", "am", "instrument", "-w", "-e", "port", "7720", "-e", "token", TOKEN, "dev.statescope.bridge/.Bridge"], stdout=subprocess.DEVNULL)
hp = int(L.sh("forward", "tcp:0", "tcp:7720")[0].strip().splitlines()[-1])
def conn():
    for _ in range(120):
        try:
            s = socket.create_connection(("127.0.0.1", hp), timeout=10); f = s.makefile("rw", encoding="utf-8", newline="\n")
            f.write(json.dumps({"op": "hello", "token": TOKEN}) + "\n"); f.flush()
            if f.readline(): return s, f
            s.close()
        except Exception: pass
        time.sleep(0.5)
s, f = conn()
def call(**r):
    f.write(json.dumps(r) + "\n"); f.flush(); return json.loads(f.readline())
out = {"sdk": L.sh("shell", "getprop", "ro.build.version.sdk")[0].strip()}
_r = call(op="windows", pkg=L.SAMPLE); print(json.dumps({"display": _r.get("display"), "activity": _r.get("activity"), "windows": [(w["id"], w["type"], w["layer"], w["b"], w.get("pkg"), w.get("title"), "root" in w, w.get("blocked")) for w in _r["windows"]]}))
for i in range(3):
    r = call(op="windows", pkg=L.SAMPLE); out[f"windows_{i}_activity"] = r.get("activity"); time.sleep(0.5)
L.sh("shell", "am", "start", "-n", f"{L.SAMPLE}/.RvActivity")      # a screen change after the bridge is up
time.sleep(1.2)
out["after_change_activity"] = call(op="windows", pkg=L.SAMPLE).get("activity")
call(op="quit"); s.close(); proc.wait(timeout=10); L.sh("forward", "--remove", f"tcp:{hp}"); L.sh("shell", "am", "force-stop", L.SAMPLE)
print(json.dumps(out))
