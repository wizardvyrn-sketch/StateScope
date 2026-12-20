"""1.63A check, part 4c: the app is started while the bridge is starting (as the agent does). How often is 'activity' still unknown after 4 s?
A1_SERIAL=... python -X utf8 m9b_activity_race.py <statescope-bridge.apk> <trials>"""
import json, socket, subprocess, sys, time
import a1lib as L
APK, N = sys.argv[1], int(sys.argv[2]); TOKEN = "race"
L.sh("shell", "am", "force-stop", "dev.statescope.bridge"); L.sh("uninstall", "dev.statescope.bridge"); L.sh("install", "-r", APK)
res = []
for t in range(N):
    L.sh("shell", "am", "force-stop", L.SAMPLE); L.sh("shell", "am", "force-stop", "dev.statescope.bridge"); time.sleep(1)
    proc = subprocess.Popen(L.ADB + ["shell", "am", "instrument", "-w", "-e", "port", "7720", "-e", "token", TOKEN, "dev.statescope.bridge/.Bridge"], stdout=subprocess.DEVNULL)
    hp = int(L.sh("forward", "tcp:0", "tcp:7720")[0].strip().splitlines()[-1])
    L.sh("shell", "am", "start", "-W", "-n", f"{L.SAMPLE}/.ScenarioActivity")      # the app starts while the bridge starts
    t0 = time.time(); seen = None; s = f = None
    while time.time() - t0 < 12:
        try:
            if f is None:
                s = socket.create_connection(("127.0.0.1", hp), timeout=5); f = s.makefile("rw", encoding="utf-8", newline="\n")
                f.write(json.dumps({"op": "hello", "token": TOKEN}) + "\n"); f.flush()
                if not f.readline(): s.close(); f = None; time.sleep(0.2); continue
            f.write(json.dumps({"op": "windows", "pkg": L.SAMPLE}) + "\n"); f.flush()
            r = json.loads(f.readline())
            if r.get("activity"): seen = round(time.time() - t0, 1); break
        except Exception:
            f = None
        time.sleep(0.2)
    res.append(seen)
    try:
        if f: f.write(json.dumps({"op": "quit"}) + "\n"); f.flush()
    except Exception: pass
    L.sh("forward", "--remove", f"tcp:{hp}")
    try: proc.wait(timeout=10)
    except Exception: proc.terminate()
print(json.dumps({"sdk": L.sh("shell", "getprop", "ro.build.version.sdk")[0].strip(), "first_seen_s_per_trial": res, "never": sum(1 for x in res if x is None)}))
L.sh("shell", "am", "force-stop", L.SAMPLE)
