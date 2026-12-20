"""A-1 helpers (from the S-17 helpers): adb wrapper, uiautomator-dump (method A) and the bridge client (method B). Needs ANDROID_SDK_ROOT."""
import atexit
import json
import os
import re
import socket
import subprocess
import time
import xml.etree.ElementTree as ET

SDK = os.environ.get("ANDROID_SDK_ROOT", "")
SERIAL = os.environ.get("A1_SERIAL", "emulator-5554")
ADB = [os.path.join(SDK, "platform-tools", "adb.exe" if os.name == "nt" else "adb"), "-s", SERIAL]
SAMPLE = "dev.statescope.a1"
BRIDGE = "dev.statescope.bridge"


def adb_for(serial):
    return [os.path.join(SDK, "platform-tools", "adb.exe" if os.name == "nt" else "adb"), "-s", serial]


def sh(*args, timeout=90, serial=None):
    """-> (stdout, wall ms)"""
    t = time.perf_counter()
    r = subprocess.run((adb_for(serial) if serial else ADB) + list(args), capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=timeout)
    return r.stdout, (time.perf_counter() - t) * 1000


def launch(activity, *extra):
    sh("shell", "am", "start", "-S", "-W", "-n", f"{SAMPLE}/{activity}", *extra)
    time.sleep(1.0)


def med(xs):
    xs = sorted(xs)
    return xs[len(xs) // 2] if len(xs) % 2 else (xs[len(xs) // 2 - 1] + xs[len(xs) // 2]) / 2


# ---------------------------------------------------------------- method A
def a_dump(windows=False):
    """uiautomator dump straight to stdout. -> (xml, wall ms)"""
    if windows:   # --windows writes a file (not to /dev/tty)
        out, ms = sh("shell", "uiautomator dump --windows /sdcard/s17w.xml >/dev/null; cat /sdcard/s17w.xml")
        return out, ms      # several <hierarchy> (one per window): do not cut at the first one
    else:
        out, ms = sh("exec-out", "uiautomator", "dump", "/dev/tty")
    i = out.find("</hierarchy>")
    return (out[: i + len("</hierarchy>")] if i >= 0 else out), ms


def a_device_ms():
    """time of the dump on the device itself (no adb start-up, no transfer)"""
    out, _ = sh("shell", "date +%s%N; uiautomator dump /sdcard/s17.xml >/dev/null; date +%s%N")
    v = [int(x) for x in out.split() if x.isdigit()]
    return (v[1] - v[0]) / 1e6 if len(v) >= 2 else None


def a_nodes(xml):
    try:
        return list(ET.fromstring(xml).iter("node"))
    except ET.ParseError:
        return []


def bounds_center(b):
    m = re.match(r"\[(\d+),(\d+)\]\[(\d+),(\d+)\]", b)
    l, t, r, bt = map(int, m.groups())
    return (l + r) // 2, (t + bt) // 2


def a_find(xml, rid=None, text=None):
    for n in a_nodes(xml):
        if rid and not n.get("resource-id", "").endswith(":id/" + rid):
            continue
        if text and n.get("text") != text:
            continue
        return n
    return None


def tap(x, y):
    return sh("shell", "input", "tap", str(x), str(y))


# ---------------------------------------------------------------- method B
class Bridge:
    def __init__(self, devport=7720, token="s17tok", serial=None):
        self.token = token
        self.serial = serial
        self.proc = subprocess.Popen((adb_for(serial) if serial else ADB) + ["shell", "am", "instrument", "-w", "-e", "port", str(devport), "-e", "token", token,
                                            f"{BRIDGE}/.Bridge"], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        out, _ = sh("forward", "tcp:0", f"tcp:{devport}", serial=serial)
        self.hostport = int(out.strip().splitlines()[-1])
        last = None
        for _ in range(60):
            try:
                self.sock = socket.create_connection(("127.0.0.1", self.hostport), timeout=30)
                self.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                self.f = self.sock.makefile("rw", encoding="utf-8", newline="\n")
                self.f.write(json.dumps({"token": token}) + "\n")
                self.f.flush()
                hello = self.f.readline()
                if hello and json.loads(hello).get("ok"):
                    self.hello = json.loads(hello)
                    atexit.register(self.close)
                    return
            except Exception as e:  # not up yet
                last = e
            time.sleep(0.5)
        raise RuntimeError(f"bridge did not come up: {last}")

    def call(self, **req):
        """-> (reply dict, wall ms of the round trip)"""
        t = time.perf_counter()
        self.f.write(json.dumps(req) + "\n")
        self.f.flush()
        line = self.f.readline()
        ms = (time.perf_counter() - t) * 1000
        if not line:
            raise RuntimeError("bridge closed")
        return json.loads(line), ms

    def close(self):
        if getattr(self, "closed", False):
            return
        self.closed = True
        try:
            self.call(op="quit")
        except Exception:
            pass
        try:
            self.proc.wait(timeout=10)
        except Exception:
            self.proc.terminate()
        sh("forward", "--remove", f"tcp:{self.hostport}", serial=self.serial)


def walk(node):
    yield node
    for c in node.get("ch", []):
        yield from walk(c)


def find_nodes(tree_reply, **m):
    out = []
    for w in tree_reply.get("windows", []):
        if "root" not in w:
            continue
        for n in walk(w["root"]):
            ok = True
            if "id" in m: ok &= (n.get("id") or "").endswith(":id/" + m["id"])
            if "text" in m: ok &= n.get("text") == m["text"]
            if "cls" in m: ok &= m["cls"] in n.get("cls", "")
            if ok:
                out.append((w, n))
    return out
