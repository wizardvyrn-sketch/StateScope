// Test of statescope-probe.js without an agent (Windows and, since 1.53A, Linux; no dependencies). 1.34A (U-1).
//
//   node probes/node/test-statescope-probe.js        (exit code 0 = pass)
//
// Checks when the probe is on (STATESCOPE_PROBE 0 / 1 / auto / unset, with and without
// STATESCOPE_PROBE_PIPE), and that reports reach a fake agent pipe and flush() resolves true.
"use strict";

const assert = require("assert");
const net = require("net");
const path = require("path");

if (process.platform !== "win32" && process.platform !== "linux") { console.log("skipped: named pipes (Windows) or Unix sockets (Linux) only"); process.exit(0); }

const NAME = `statescope-probe-node-test-${process.pid}`;
process.env.STATESCOPE_PROBE_PIPE = NAME;     // read at require: auto -> on
delete process.env.STATESCOPE_PROBE;
const probe = require(path.join(__dirname, "statescope-probe.js"));

function rule() {
    const m = probe._mode, d = probe._decide;
    assert.strictEqual(d(m("0"), "pipe-x", "win32"), false);      // off wins over the agent's pipe
    assert.strictEqual(d(m("1"), "", "win32"), true);             // on: an app started by hand
    assert.strictEqual(d(m("auto"), "pipe-x", "win32"), true);    // auto: the agent launched the app
    assert.strictEqual(d(m("auto"), "", "win32"), false);
    assert.strictEqual(d(m(undefined), "pipe-x", "win32"), true); // unset = auto
    assert.strictEqual(d(m(undefined), "", "win32"), false);      // an app started normally does not connect
    assert.strictEqual(d(m("1"), "pipe-x", "linux"), true);       // 1.53A: Linux too (Unix socket)
    assert.strictEqual(d(m("1"), "pipe-x", "darwin"), false);
    assert.strictEqual(m(" AUTO "), "auto");
    assert.strictEqual(m("yes"), "auto");
    assert.strictEqual(probe.enabled, true);
}

async function roundTrip() {
    assert.strictEqual(await probe.flush(200), false);           // not connected yet: false at once
    const lines = [];
    const server = net.createServer((c) => {
        let buf = "";
        c.on("data", (d) => {
            buf += d.toString("utf8");
            let i;
            while ((i = buf.indexOf("\n")) >= 0) { lines.push(buf.slice(0, i)); buf = buf.slice(i + 1); }
        });
        c.on("error", () => {});
    });
    // the agent's pipe: a named pipe on Windows, a Unix socket at {TMPDIR or /tmp}/CoreFxPipe_<name> on Linux (.NET's place)
    const where = process.platform === "win32" ? "\\\\.\\pipe\\" + NAME : path.join(process.env.TMPDIR || "/tmp", "CoreFxPipe_" + NAME);
    if (process.platform !== "win32") { try { require("fs").unlinkSync(where); } catch {} }
    await new Promise((r) => server.listen(where, r));
    probe.report("a.b", 1);
    for (let t = Date.now(); !probe.connected && Date.now() - t < 5000;) await new Promise((r) => setTimeout(r, 20));
    assert.strictEqual(probe.connected, true, "the probe did not connect");
    for (let i = 0; i < 100; i++) probe.report("n.v", i);
    assert.strictEqual(await probe.flush(2000), true);
    for (let t = Date.now(); !lines.some((l) => l.includes('"value":99')) && Date.now() - t < 2000;) await new Promise((r) => setTimeout(r, 20));
    assert.ok(lines.some((l) => l === '{"key":"a.b","value":1}'), "first report missing");
    assert.ok(lines.some((l) => l === '{"key":"n.v","value":99}'), "last report missing");
    assert.strictEqual(probe.configure({ enabled: false }), false);   // already running: refused
    server.close();
}

(async () => {
    rule();
    await roundTrip();
    console.log("ok");
    process.exit(0);
})().catch((e) => { console.error(e); process.exit(1); });
