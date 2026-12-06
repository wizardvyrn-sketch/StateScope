"""S-7 spike, check 1: on one pipe opened with open(..., "r+b"), does a read waiting in another thread hold up writes?
Run while `dotnet run server.cs -- one <seconds> <everyMs>` is waiting. Prints how long each write call took."""
import os, sys, threading, time

name = r"\\.\pipe\statescope-s7-one"
f = None
for _ in range(200):
    try:
        f = open(name, "r+b", buffering=0)
        break
    except OSError:
        time.sleep(0.05)
if f is None:
    raise SystemExit("server not found")
low = len(sys.argv) > 1 and sys.argv[1] == "os"

def timed(label, fn):
    t0 = time.perf_counter()
    try:
        fn()
        print(f"{label}: ok in {(time.perf_counter() - t0) * 1000:.1f} ms", flush=True)
    except OSError as e:
        print(f"{label}: failed after {(time.perf_counter() - t0) * 1000:.1f} ms ({e})", flush=True)

fd = f.fileno()
write = (lambda b: os.write(fd, b)) if low else f.write
read = (lambda: os.read(fd, 4096)) if low else (lambda: f.read(4096))
timed("write, no read pending", lambda: write(b'{"n":0}\n'))
threading.Thread(target=lambda: [read() for _ in range(100)], daemon=True).start()
time.sleep(0.05)
for i in range(1, 4):
    timed(f"write {i}, a read pending in another thread", lambda: write(b'{"n":%d}\n' % i))
