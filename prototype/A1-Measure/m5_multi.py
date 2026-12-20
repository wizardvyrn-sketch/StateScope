"""A-1 measurement 5: two emulators at once, one bridge each (adb forward on different host ports, same device port).
Are they independent (right app, right values), and what do parallel reads cost compared with one alone?  python -X utf8 m5_multi.py
"""
import json, threading, time
import a1lib as L
S = ["emulator-5554", "emulator-5556"]
res = {}
for s in S:
    L.sh("shell", "am", "force-stop", L.SAMPLE, serial=s)
bs = [L.Bridge(serial=s) for s in S]
res["host_ports"] = [x.hostport for x in bs]
res["hello"] = [x.hello for x in bs]
for s in S:
    L.sh("shell", "am", "start", "-S", "-W", "-n", f"{L.SAMPLE}/.StaleActivity", serial=s)
time.sleep(2)

def reads(b, n=40, nocache=False):
    ms = []
    for _ in range(n):
        r, w = b.call(op="find", match={"id": "val_view"}, nocache=nocache)
        ms.append(w)
    return ms

alone = [reads(bs[0]), reads(bs[1])]
res["alone_med_ms"] = [round(L.med(a), 1) for a in alone]
out = [None, None]
def th(i):
    out[i] = reads(bs[i])
t = [threading.Thread(target=th, args=(i,)) for i in range(2)]
t0 = time.time(); [x.start() for x in t]; [x.join() for x in t]
res["parallel_med_ms"] = [round(L.med(o), 1) for o in out]
res["parallel_max_ms"] = [round(max(o), 1) for o in out]
# independence: click on emulator A only; B must not change
def val(b):
    return b.call(op="find", match={"id": "val_view"}, nocache=True)[0]["nodes"][0]["text"]
before = [val(x) for x in bs]
for _ in range(3):
    bs[0].call(op="act", action="click", match={"id": "btn_set"})
time.sleep(0.3)
after = [val(x) for x in bs]
res["independence"] = {"before": before, "after_3_clicks_on_first": after}
# cross-talk of events: events seen by each
ev = [x.call(op="events", since=0)[0]["events"] for x in bs]
res["events_count"] = [len(e) for e in ev]
res["events_pkg_sets"] = [sorted({e["pkg"] for e in x}) for x in ev]
# the ANR on one emulator while the other is read
L.sh("shell", "am", "start", "-S", "-W", "-n", f"{L.SAMPLE}/.AnrActivity", serial=S[0]); time.sleep(1.5)
bs[0].call(op="act", action="click", match={"id": "btn_block"}); time.sleep(0.6)
import subprocess
inj = subprocess.Popen(L.adb_for(S[0]) + ["shell", "input", "keyevent", "20"], stdout=subprocess.DEVNULL)
t1 = time.time(); other = []
while time.time() - t1 < 4:
    other.append(bs[1].call(op="find", match={"id": "val_view"})[1]); time.sleep(0.05)
res["second_emulator_reads_while_first_blocked_ms"] = {"med": round(L.med(other), 1), "max": round(max(other), 1), "n": len(other)}
inj.wait(timeout=60)
for b in bs: b.close()
for s in S: L.sh("shell", "am", "force-stop", L.SAMPLE, serial=s)
json.dump(res, open("out/result-m5-multi.json", "w"), indent=1)
print(json.dumps(res, indent=1))
