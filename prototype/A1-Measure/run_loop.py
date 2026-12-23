"""1.63B recheck, part (d): run `statescope run <defs> --scenario <name>` N times and count passes, the failing sentences, and agent-log lines.
python -X utf8 run_loop.py <statescope.exe> <defs dir> <scenario> <n> <out dir> <agent log> <label>
Prints one JSON line. Per run: exit code, seconds, summary sentences (lines starting with '- [' or '!'), and the new agent-log lines that matter."""
import json
import os
import re
import subprocess
import sys
import time

exe, defs, scenario, n, out, agent_log, label = sys.argv[1], sys.argv[2], sys.argv[3], int(sys.argv[4]), sys.argv[5], sys.argv[6], sys.argv[7]
os.makedirs(out, exist_ok=True)
KEYS = ("using the launched one", "reinstalling and reconnecting", "not readable", "bridge did not answer", "bridge protocol", "mismatch", "after a window change", "holding the last screen", "reading it as the same screen")
runs = []
for i in range(1, n + 1):
    size = os.path.getsize(agent_log)
    t0 = time.time()
    p = subprocess.run([exe, "run", defs, "--scenario", scenario, "--out", os.path.join(out, f"{label}-{i:02d}"), "--no-notify"],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    sec = round(time.time() - t0, 1)
    text = p.stdout + p.stderr
    with open(os.path.join(out, f"{label}-{i:02d}.out"), "w", encoding="utf-8") as f:
        f.write(text)
    sentences = [re.sub(r"^\s*[-!]\s*", "", l).strip() for l in text.splitlines() if re.match(r"^\s+- \[", l)]
    with open(agent_log, "rb") as f:
        f.seek(size)
        new = f.read().decode("utf-8", errors="replace").splitlines()
    key_lines = [l.split(" ", 2)[2] if len(l.split(" ", 2)) > 2 else l for l in new if any(k in l for k in KEYS)]
    runs.append({"i": i, "rc": p.returncode, "sec": sec, "sentences": sentences, "agent_lines": key_lines})
    print(f"{label} run {i}: rc={p.returncode} {sec}s {'PASS' if p.returncode == 0 else 'FAIL'}", flush=True)
res = {"label": label, "scenario": scenario, "n": n, "pass": sum(1 for r in runs if r["rc"] == 0),
       "launched_one_lines": sum(1 for r in runs for l in r["agent_lines"] if "using the launched one" in l),
       "reinstall_lines": sum(1 for r in runs for l in r["agent_lines"] if "reinstalling and reconnecting" in l),
       "never_appeared": sum(1 for r in runs for s in r["sentences"] if "never appeared" in s),
       "runs": runs}
json.dump(res, open(os.path.join(out, f"{label}.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print(json.dumps({k: v for k, v in res.items() if k != "runs"}, ensure_ascii=False))
