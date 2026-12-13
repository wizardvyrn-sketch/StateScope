"""Round-trip test of statescope_probe.py without an agent (Windows and, since 1.53A, Linux; standard library only).

    python -m unittest probes/python/test_statescope_probe.py      (or: python probes/python/test_statescope_probe.py)

Stands up the two pipes the agent serves (reports: inbound, commands: outbound) with _winapi (on Linux: two Unix
domain sockets at {TMPDIR or /tmp}/CoreFxPipe_<name>[.cmd], where the agent's .NET named pipes live) and checks
that reports arrive while the probe is waiting for a command (the reason for two pipes, spike S-7),
and that commands reach the handler. 1.34A (U-1): when the probe is on, enabled() / flush() / configure(),
and that an event reported just before an uncaught exception still arrives (atexit flush, in a child process).
"""
import os
import queue
import subprocess
import sys
import threading
import time
import unittest

NAME = f"statescope-probe-test-{os.getpid()}"
os.environ["STATESCOPE_PROBE_PIPE"] = NAME          # read by the probe at import
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import statescope_probe as probe  # noqa: E402

if sys.platform == "win32":
    import _winapi

PIPE_ACCESS_INBOUND, PIPE_ACCESS_OUTBOUND = 1, 2


class FakeAgent:
    """The agent's two pipes: collects report lines, lets the test write command lines."""

    def __init__(self, name=NAME):
        self.name = name
        self.lines = queue.Queue()
        self.cmd_handle = None
        self.cmd_ready = threading.Event()
        threading.Thread(target=self._reports, daemon=True).start()
        threading.Thread(target=self._commands, daemon=True).start()

    def _pipe(self, name, mode):
        return _winapi.CreateNamedPipe("\\\\.\\pipe\\" + name, mode, 0, 1, 65536, 65536, 0, _winapi.NULL)

    def _unix(self, name):
        import socket
        path = os.path.join(os.environ.get("TMPDIR") or "/tmp", "CoreFxPipe_" + name)
        if os.path.exists(path):
            os.unlink(path)
        srv = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        srv.bind(path)
        srv.listen(1)
        conn, _ = srv.accept()
        return conn

    def _reports(self):
        if sys.platform != "win32":
            conn = self._unix(self.name)
            buf = b""
            while True:
                data = conn.recv(4096)
                if not data:
                    return
                buf += data
                while b"\n" in buf:
                    line, buf = buf.split(b"\n", 1)
                    self.lines.put(line.decode("utf-8"))
        h = self._pipe(self.name, PIPE_ACCESS_INBOUND)
        _winapi.ConnectNamedPipe(h, False)
        buf = b""
        while True:
            try:
                data, _ = _winapi.ReadFile(h, 4096)
            except OSError:
                return
            if not data:
                return
            buf += data
            while b"\n" in buf:
                line, buf = buf.split(b"\n", 1)
                self.lines.put(line.decode("utf-8"))

    def _commands(self):
        if sys.platform != "win32":
            self.cmd_handle = self._unix(self.name + ".cmd")
            self.cmd_ready.set()
            return
        h = self._pipe(self.name + ".cmd", PIPE_ACCESS_OUTBOUND)
        _winapi.ConnectNamedPipe(h, False)
        self.cmd_handle = h
        self.cmd_ready.set()

    def send(self, line):
        if sys.platform != "win32":
            self.cmd_handle.sendall((line + "\n").encode("utf-8"))
            return
        _winapi.WriteFile(self.cmd_handle, (line + "\n").encode("utf-8"))

    def expect(self, text, timeout=5.0):
        end = time.time() + timeout
        seen = []
        while time.time() < end:
            try:
                line = self.lines.get(timeout=0.1)
            except queue.Empty:
                continue
            seen.append(line)
            if text in line:
                return line
        raise AssertionError(f"{text!r} not received; got {seen}")


@unittest.skipUnless(sys.platform in ("win32", "linux"), "named pipes (Windows) or Unix sockets (Linux)")
class ProbeRoundTrip(unittest.TestCase):
    # one agent for the module's probe (the pipe takes one connection; the probe keeps it)
    agent = None

    @classmethod
    def setUpClass(cls):
        if ProbeRoundTrip.agent is None:
            ProbeRoundTrip.agent = FakeAgent()

    def test_reports_flow_while_waiting_for_commands_and_commands_arrive(self):
        agent = self.agent
        commands = queue.Queue()
        probe.on_command(commands.put)
        self.assertTrue(agent.cmd_ready.wait(5), "the probe did not connect to the command pipe")

        probe.screen("PLAY")
        probe.report("log.saves", 3)
        probe.event("song.ended", title="Test")
        # the command reader is now blocked in read(); reports must still arrive
        agent.expect('"screen":"PLAY"')
        agent.expect('"key":"log.saves","value":3')
        agent.expect('"event":"song.ended","data":{"title":"Test"}')

        agent.send('{"cmd":"key return","id":1}')
        agent.send('{"cmd":"caf\\u00e9 \\"q\\"","id":2}')
        self.assertEqual(commands.get(timeout=5), "key return")
        self.assertEqual(commands.get(timeout=5), 'café "q"')

        probe.report("log.saves", 4)                    # still reporting after commands
        agent.expect('"value":4')

    def test_flush_waits_for_written_lines_and_configure_is_refused_once_running(self):
        agent = self.agent
        probe.report("flush.check", 1)
        end = time.time() + 5
        while not probe.connected() and time.time() < end:
            time.sleep(0.05)
        self.assertTrue(probe.connected())
        for i in range(50):
            probe.report("flush.n", i)
        self.assertTrue(probe.flush(2.0))
        agent.expect('"key":"flush.n","value":49')
        self.assertFalse(probe.configure(enabled=False))   # threads are running: refused
        self.assertTrue(probe.enabled())

    def test_event_before_an_uncaught_exception_arrives_through_the_exit_flush(self):
        name = NAME + "-child"
        agent = FakeAgent(name)
        child = (
            "import sys, time\n"
            f"sys.path.insert(0, {os.path.dirname(os.path.abspath(__file__))!r})\n"
            "import statescope_probe as probe\n"
            "assert probe.enabled()\n"
            "probe.report('a.b', 1)\n"
            "end = time.time() + 5\n"
            "while not probe.connected() and time.time() < end: time.sleep(0.02)\n"
            # a backlog of ~2 MB: without the exit flush the crash event was lost 2 times in 10 (measured, 1.34A)
            "for i in range(1000): probe.report('n.v' + str(i), 'x' * 2000)\n"
            "probe.event('app.crash', where='test')\n"
            "raise RuntimeError('boom')\n"
        )
        env = dict(os.environ, STATESCOPE_PROBE_PIPE=name)
        env.pop("STATESCOPE_PROBE", None)
        r = subprocess.run([sys.executable, "-c", child], env=env, capture_output=True, text=True, timeout=20)
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("boom", r.stderr)
        agent.expect('"event":"app.crash"')

    def test_values_are_plain_json(self):
        self.assertEqual(probe._value(True), True)
        self.assertEqual(probe._value(3), 3)
        self.assertEqual(probe._value(float("nan")), "nan")
        self.assertEqual(probe._value([1]), "[1]")


class WhenOn(unittest.TestCase):
    """1.34A (U-1): STATESCOPE_PROBE 0 / 1 / auto / unset, with and without STATESCOPE_PROBE_PIPE."""

    def test_rule(self):
        m, d = probe._mode, probe._decide
        self.assertFalse(d(m("0"), "pipe-x", "win32"))       # off wins over the agent's pipe
        self.assertTrue(d(m("1"), "", "win32"))              # on: the default pipe (an app started by hand)
        self.assertTrue(d(m("auto"), "pipe-x", "win32"))     # auto: on when the agent launched the app
        self.assertFalse(d(m("auto"), "", "win32"))
        self.assertTrue(d(m(None), "pipe-x", "win32"))       # unset = auto
        self.assertFalse(d(m(None), "", "win32"))            # an app started normally does not connect
        self.assertTrue(d(m("1"), "pipe-x", "linux"))        # 1.53A: Linux too (Unix socket)
        self.assertTrue(d(m("auto"), "pipe-x", "linux"))
        self.assertFalse(d(m("1"), "pipe-x", "darwin"))      # other systems: off
        self.assertEqual(m(" AUTO "), "auto")
        self.assertEqual(m("yes"), "auto")

    def test_flush_is_false_at_once_when_off(self):
        t = time.time()
        if not probe.enabled():
            self.assertFalse(probe.flush(1.0))
        self.assertLess(time.time() - t, 0.5)


if __name__ == "__main__":
    unittest.main()
