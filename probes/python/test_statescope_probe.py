"""Round-trip test of statescope_probe.py without an agent (Windows, standard library only).

    python -m unittest probes/python/test_statescope_probe.py      (or: python probes/python/test_statescope_probe.py)

Stands up the two pipes the agent serves (reports: inbound, commands: outbound) with _winapi and checks
that reports arrive while the probe is waiting for a command (the reason for two pipes, spike S-7),
and that commands reach the handler.
"""
import os
import queue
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

    def __init__(self):
        self.lines = queue.Queue()
        self.cmd_handle = None
        self.cmd_ready = threading.Event()
        threading.Thread(target=self._reports, daemon=True).start()
        threading.Thread(target=self._commands, daemon=True).start()

    def _pipe(self, name, mode):
        return _winapi.CreateNamedPipe("\\\\.\\pipe\\" + name, mode, 0, 1, 65536, 65536, 0, _winapi.NULL)

    def _reports(self):
        h = self._pipe(NAME, PIPE_ACCESS_INBOUND)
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
        h = self._pipe(NAME + ".cmd", PIPE_ACCESS_OUTBOUND)
        _winapi.ConnectNamedPipe(h, False)
        self.cmd_handle = h
        self.cmd_ready.set()

    def send(self, line):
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


@unittest.skipUnless(sys.platform == "win32", "named pipes")
class ProbeRoundTrip(unittest.TestCase):
    def test_reports_flow_while_waiting_for_commands_and_commands_arrive(self):
        agent = FakeAgent()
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

    def test_values_are_plain_json(self):
        self.assertEqual(probe._value(True), True)
        self.assertEqual(probe._value(3), 3)
        self.assertEqual(probe._value(float("nan")), "nan")
        self.assertEqual(probe._value([1]), "[1]")


if __name__ == "__main__":
    unittest.main()
