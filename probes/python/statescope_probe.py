"""StateScope probe for Python (standard library only). MIT License, part of StateScope.

Reports screen IDs, internal values and events of the target app to the StateScope agent on the
same Windows PC, and receives commands from scenarios (1.31A), over the same wire protocol as the
C# SDK (src/StateScope.Probe) and the Node probe (probes/node/statescope-probe.js):

- reports: the named pipe \\\\.\\pipe\\statescope-probe, one JSON object per line (UTF-8, "\\n"):
    {"screen":"Board"}  {"key":"cart.count","value":3}  {"event":"order.saved","data":{"id":"A1"}}
- commands: a second pipe "<name>.cmd" that the agent only writes to, one {"cmd":"...","id":n} per line.
  Reports and commands use separate pipes on purpose: with Python's synchronous file I/O, a read
  waiting on a pipe holds up writes on the same handle (spike S-7).

The agent decides which terminal a line belongs to from the connecting process (the launched
process or one of its descendants), so nothing in the line names the terminal.

Contract (same as the other probes): never raise, never block the caller, never keep the process
alive (daemon threads), never change the app's behaviour; with no agent it does nothing. On
(re)connect it sends the latest screen and values again; events are not kept while no agent listens.

    import statescope_probe as probe
    probe.screen("PLAY")
    probe.report("log.saves", saves)
    probe.event("song.ended", title=title)
    probe.on_command(lambda cmd: pygame.event.post(pygame.event.Event(COMMAND, cmd=cmd)))

Command handlers run on the probe's background thread: put the command on the app's own input path
(an event queue, a thread-safe queue read by the main loop) and do not touch the screen there.
Ignore unknown commands; the scenario checks the outcome with `reach`.

Disable with STATESCOPE_PROBE=0. Values must be bool, int, float, str or None (anything else is sent
as its string form). Do not report secrets: values are recorded as sent.
"""
import collections
import json
import math
import os
import sys
import threading
import time

_NAME = (os.environ.get("STATESCOPE_PROBE_PIPE") or "").strip() or "statescope-probe"
PIPE = "\\\\.\\pipe\\" + _NAME           # the agent sets STATESCOPE_PROBE_PIPE for processes it launches
COMMAND_PIPE = PIPE + ".cmd"
MAX_QUEUE = 1000                        # lines waiting for a connection; oldest dropped first
RETRY_S = 2.0

_enabled = sys.platform == "win32" and os.environ.get("STATESCOPE_PROBE") != "0"
_lock = threading.Lock()
_wake = threading.Event()
_queue = collections.deque(maxlen=MAX_QUEUE)
_latest = {}                            # key -> line (resent on connect)
_screen_line = None
_sender = None
_handler = None
_receiver = None


def _value(v):
    if v is None or isinstance(v, (bool, str)):
        return v
    if isinstance(v, int):
        return v
    if isinstance(v, float):
        return v if math.isfinite(v) else str(v)
    return str(v)


def _line(obj):
    return json.dumps(obj, ensure_ascii=False, separators=(",", ":"))


def _enqueue(line):
    global _sender
    with _lock:
        _queue.append(line)
        if _sender is None:
            _sender = threading.Thread(target=_send_loop, name="StateScope.Probe", daemon=True)
            _sender.start()
    _wake.set()


def _send_loop():
    pipe = None
    while True:
        try:
            _wake.wait(RETRY_S)
            _wake.clear()
            if pipe is None:
                try:
                    pipe = open(PIPE, "wb", buffering=0)
                except OSError:
                    time.sleep(RETRY_S)
                    continue
                with _lock:
                    # screen and values are resent below from the latest; queued events are kept (same as the
                    # Node probe: events queued before the first connection go out, events are dropped on disconnect)
                    events = [l for l in _queue if l.startswith('{"event"')]
                    _queue.clear()
                    _queue.extend(events)
                    resend = ([_screen_line] if _screen_line else []) + list(_latest.values())
                for l in resend:
                    pipe.write((l + "\n").encode("utf-8"))
            while True:
                with _lock:
                    if not _queue:
                        break
                    l = _queue.popleft()
                pipe.write((l + "\n").encode("utf-8"))
        except Exception:
            # A pipe the agent closed raises OSError (often EINVAL, not BrokenPipeError): reconnect.
            try:
                if pipe is not None:
                    pipe.close()
            except Exception:
                pass
            pipe = None
            with _lock:                 # events are not kept while no agent listens
                kept = [l for l in _queue if not l.startswith('{"event"')]
                _queue.clear()
                _queue.extend(kept)
            time.sleep(1.0)


def _receive_loop():
    while True:
        try:
            if _handler is None:
                time.sleep(RETRY_S)
                continue
            try:
                f = open(COMMAND_PIPE, "rb", buffering=0)
            except OSError:
                time.sleep(RETRY_S)
                continue
            with f:
                buf = b""
                while True:
                    chunk = f.read(4096)
                    if not chunk:
                        break
                    buf += chunk
                    while b"\n" in buf:
                        raw, buf = buf.split(b"\n", 1)
                        try:
                            cmd = json.loads(raw.decode("utf-8")).get("cmd")
                        except Exception:
                            continue
                        h = _handler
                        if isinstance(cmd, str) and h is not None:
                            try:
                                h(cmd)
                            except Exception:
                                pass    # the handler must not break the probe
        except Exception:
            pass
        time.sleep(1.0)


def screen(screen_id):
    """Report the current screen ID (wins over the screen rules). None withdraws it."""
    global _screen_line
    if not _enabled:
        return
    try:
        line = _line({"screen": None if screen_id is None else str(screen_id)})
        with _lock:
            _screen_line = line
        _enqueue(line)
    except Exception:
        pass


def report(key, value):
    """Report an internal value under an element.attribute key that the model uses (e.g. "cart.count")."""
    if not _enabled or not key:
        return
    try:
        line = _line({"key": str(key), "value": _value(value)})
        with _lock:
            _latest[str(key)] = line
        _enqueue(line)
    except Exception:
        pass


def event(name, data=None, **fields):
    """Report something that happened, with values: event("order.saved", id="A1") or event("x", {"id": "A1"})."""
    if not _enabled or not name:
        return
    try:
        d = {}
        for k, v in list((data or {}).items()) + list(fields.items()):
            d[str(k)] = _value(v)
        _enqueue(_line({"event": str(name), "data": d}))
    except Exception:
        pass


def on_command(handler):
    """Receive commands from a scenario's `do: { probe: "..." }` (1.31A). None stops receiving."""
    global _handler, _receiver
    if not _enabled:
        return
    try:
        with _lock:
            _handler = handler if callable(handler) else None
            if _handler is not None and _receiver is None:
                _receiver = threading.Thread(target=_receive_loop, name="StateScope.Probe.Commands", daemon=True)
                _receiver.start()
    except Exception:
        pass
