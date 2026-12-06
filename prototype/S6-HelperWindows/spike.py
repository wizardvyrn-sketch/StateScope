"""S-6 (1.28B): which top-level windows does a console program (python.exe) show besides its own window?

Launches `python.exe tk_target.py` in three ways and lists the visible top-level windows whose owning
process id (GetWindowThreadProcessId) is the child's pid, the same filter the agent uses
(ProcessHost.Windows). Throwaway: not part of the solution.

  python -X utf8 prototype/S6-HelperWindows/spike.py
"""
import ctypes
import ctypes.wintypes as wt
import os
import subprocess
import sys
import time

user32 = ctypes.WinDLL("user32", use_last_error=True)
EnumWindows = user32.EnumWindows
WNDENUMPROC = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
user32.GetWindowThreadProcessId.argtypes = [wt.HWND, ctypes.POINTER(wt.DWORD)]
user32.GetWindow.restype = wt.HWND


def windows(pid):
    found = []

    def cb(h, _):
        p = wt.DWORD()
        user32.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and user32.IsWindowVisible(h):
            title = ctypes.create_unicode_buffer(512)
            user32.GetWindowTextW(h, title, 512)
            cls = ctypes.create_unicode_buffer(256)
            user32.GetClassNameW(h, cls, 256)
            owner = user32.GetWindow(h, 4)  # GW_OWNER
            found.append((cls.value, title.value, bool(owner)))
        return True

    EnumWindows(WNDENUMPROC(cb), 0)
    return found


here = os.path.dirname(os.path.abspath(__file__))
target = os.path.join(here, "tk_target.py")
CREATE_NEW_CONSOLE = 0x10
CREATE_NO_WINDOW = 0x08000000

cases = [
    ("inherit console (agent --no-tray from a terminal)", 0),
    ("new console (agent without a console, e.g. tray)", CREATE_NEW_CONSOLE),
    ("no window (CreateNoWindow)", CREATE_NO_WINDOW),
]
for label, flags in cases:
    p = subprocess.Popen([sys.executable, target], creationflags=flags)
    seen = {}
    t0 = time.time()
    while time.time() - t0 < 4:
        for w in windows(p.pid):
            seen.setdefault(w, round(time.time() - t0, 2))
        time.sleep(0.05)
    p.kill()
    p.wait()
    print(f"== {label}: pid {p.pid}")
    for (cls, title, owned), at in seen.items():
        print(f"   +{at:4.2f}s class={cls!r} title={title!r} owner={'yes' if owned else 'no'}")
