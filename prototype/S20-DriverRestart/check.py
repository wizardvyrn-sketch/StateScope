"""S-20: ends the Playwright driver (node) of an agent in the middle of a run and shows whether later launches recover.

usage: python -X utf8 check.py <statescope.exe> <StateScope.Agent.exe>
Starts its own web server (5120) and agent (7741), and stops only those. Headless Edge; opens no window.
Exit 0 = every scenario after the driver ended could launch, and the restart is in the record.
"""
import functools, http.server, json, pathlib, subprocess, sys, threading, time

here = pathlib.Path(__file__).resolve().parent
host, agent = sys.argv[1:3]
token = here / "secrets/agent.token"


def drivers(pid):
    q = f"(Get-CimInstance Win32_Process -Filter 'ParentProcessId={pid}' | Where-Object Name -eq 'node.exe').ProcessId"
    out = subprocess.run(["powershell", "-NoProfile", "-Command", q], capture_output=True, text=True).stdout
    return [int(x) for x in out.split()]


class Quiet(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *a): pass


web = http.server.ThreadingHTTPServer(("127.0.0.1", 5120), functools.partial(Quiet, directory=here / "www"))
threading.Thread(target=web.serve_forever, daemon=True).start()
if not token.exists():
    token.parent.mkdir(exist_ok=True)
    subprocess.run([host, "token", "new", str(token)], check=True, stdout=subprocess.DEVNULL)
ag = subprocess.Popen([agent, "--token-file", str(token), "--port", "7741", "--no-tray"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
try:
    time.sleep(3)
    before = set((here / "runs").glob("*")) if (here / "runs").exists() else set()
    run = subprocess.Popen([host, "run", str(here)], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
    ended = []
    limit = time.time() + 30
    while time.time() < limit and not ended:
        if any('"ev":"launch"' in f.read_text("utf-8").replace('": "', '":"') for d in set((here / "runs").glob("*")) - before for f in d.rglob("events.jsonl")):
            ended = drivers(ag.pid)
            for p in ended:
                subprocess.run(["taskkill", "/PID", str(p), "/F"], stdout=subprocess.DEVNULL)
        time.sleep(0.2)
    out = run.communicate(timeout=120)[0]
finally:
    ag.terminate()
    web.shutdown()
launches = []
for d in set((here / "runs").glob("*")) - before:
    for f in d.rglob("events.jsonl"):
        for line in f.read_text("utf-8").splitlines():
            e = json.loads(line)
            if e.get("ev") == "launch":
                launches.append((e.get("ok"), (e.get("data") or {}).get("driverRestarted"), e.get("error")))
print(f"drivers ended: {len(ended)}")
for x in launches:
    print("launch", *x)
good = len(ended) == 1 and len(launches) == 3 and all(x[0] for x in launches) and sum(bool(x[1]) for x in launches) == 1
if not good:
    print(out[-1500:])
print("OK" if good else "NG")
sys.exit(0 if good else 1)
