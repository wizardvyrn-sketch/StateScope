"""1.63B recheck finding: a find spec written the way the agent writes it ("id": null next to "name": "...") against the bridge.
Android's org.json optString() returns the string "null" for a JSON null, so a name-only spec may never hit.
A1_SERIAL=emulator-5554 python -X utf8 m11_null_id_spec.py <statescope-bridge.apk>"""
import json
import sys
import time

import a1lib as L

L.sh("shell", "am", "force-stop", L.SAMPLE)
L.launch(".ScenarioActivity")
time.sleep(1.5)
import subprocess, socket  # noqa: E402

TOKEN = "m11"
L.sh("shell", "am", "force-stop", "dev.statescope.bridge")
proc = subprocess.Popen(L.ADB + ["shell", "am", "instrument", "-w", "-e", "port", "7720", "-e", "token", TOKEN, "dev.statescope.bridge/.Bridge"],
                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
hp = int(L.sh("forward", "tcp:0", "tcp:7720")[0].strip().splitlines()[-1])
f = None
for _ in range(60):
    try:
        s = socket.create_connection(("127.0.0.1", hp), timeout=5)
        f = s.makefile("rw", encoding="utf-8", newline="\n")
        f.write(json.dumps({"op": "hello", "token": TOKEN}) + "\n"); f.flush()
        if f.readline():
            break
    except Exception:
        pass
    time.sleep(0.3)


def find(spec):
    f.write(json.dumps({"op": "find", "specs": [spec]}) + "\n"); f.flush()
    return json.loads(f.readline())


out = {}
for label, spec in {
    "name only (id omitted)": {"key": "k", "name": "Greet", "deep": False},
    "name + id null (as the agent writes it)": {"key": "k", "id": None, "name": "Greet", "deep": False},
    "id + name null (id element)": {"key": "k", "id": "btn_greet", "name": None, "deep": False},
}.items():
    r = find(spec)
    out[label] = len(r["hits"]["k"])
print(json.dumps(out, ensure_ascii=False, indent=1))
f.write(json.dumps({"op": "quit"}) + "\n"); f.flush()
L.sh("forward", "--remove", f"tcp:{hp}")
proc.wait(timeout=10)
L.sh("shell", "am", "force-stop", L.SAMPLE)
