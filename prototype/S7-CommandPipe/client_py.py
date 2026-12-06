"""S-7 spike: a Python probe that reports and receives commands (throwaway, standard library only).

python client_py.py one <seconds>   one pipe opened r+b: a thread blocks in readline, the main thread writes a report every 50 ms
python client_py.py two <seconds>   report pipe opened wb + command pipe "<name>.cmd" opened rb

For each report it measures how long the write call took (a write blocked behind a pending read shows up here).
For each command it measures the delay from the server's send time to the moment it is queued for the target.
"""
import json, queue, sys, threading, time

mode = sys.argv[1] if len(sys.argv) > 1 else "two"
seconds = float(sys.argv[2]) if len(sys.argv) > 2 else 5
name = r"\\.\pipe\statescope-s7-" + mode
us = lambda: time.time_ns() // 1000

def open_retry(path, m):
    for _ in range(100):
        try:
            return open(path, m, buffering=0)
        except OSError:
            time.sleep(0.05)
    raise SystemExit(f"cannot open {path}")

if mode == "one":
    rep = cmd = open_retry(name, "r+b")
else:
    rep = open_retry(name, "wb")
    cmd = open_retry(name + ".cmd", "rb")

events = queue.Queue()          # the target's own input queue (stands in for the Pygame event queue)
delays = []

def reader():
    buf = b""
    while True:
        try:
            chunk = cmd.read(4096) if mode == "two" else cmd.readline()
        except OSError:
            return
        if not chunk:
            return
        buf += chunk
        while b"\n" in buf:
            line, buf = buf.split(b"\n", 1)
            msg = json.loads(line)
            now = us()
            events.put(msg["cmd"])
            delays.append((now - msg["sentUs"]) / 1000)

threading.Thread(target=reader, daemon=True).start()

writes = []
end = time.time() + seconds
n = 0
while time.time() < end:
    n += 1
    t0 = time.perf_counter()
    rep.write((json.dumps({"screen": "PLAY", "values": {"n": n}}) + "\n").encode())
    writes.append((time.perf_counter() - t0) * 1000)
    time.sleep(0.05)

def stats(xs):
    xs = sorted(xs)
    if not xs:
        return {"n": 0}
    return {"n": len(xs), "median": round(xs[len(xs) // 2], 2), "p95": round(xs[int(len(xs) * 0.95) - 1 if len(xs) > 1 else 0], 2), "max": round(xs[-1], 2)}

print(json.dumps({"client": "python", "mode": mode, "writeMs": stats(writes), "commandDelayMs": stats(delays), "queued": events.qsize()}))
