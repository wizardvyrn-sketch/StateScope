// StateScope probe for Node.js (CommonJS, no dependencies). MIT License, part of StateScope.
//
// Reports screen IDs, internal values and events of the target app to the StateScope agent on the
// same Windows PC, over the same wire protocol as the C# SDK (src/StateScope.Probe):
// the named pipe \\.\pipe\statescope-probe, one JSON object per line (UTF-8, "\n"):
//   {"screen":"Board"}  {"key":"cart.count","value":3}  {"event":"order.saved","data":{"id":"A1"}}
// The agent decides which terminal a line belongs to from the connecting process (the launched
// process or one of its descendants), so nothing in the line names the terminal.
//
// Contract (same as the C# SDK): never throw, never block, never keep the process alive, never
// change the app's behaviour; with no agent it does nothing. On (re)connect it sends the latest
// screen and values again, so an agent started later still gets them. Events are not resent.
//
//   const probe = require("./statescope-probe");
//   probe.screen("Dashboard");
//   probe.report("cart.count", cart.length);
//   probe.event("order.saved", { id: order.id });
//   probe.onCommand((cmd) => setImmediate(() => app.handle(cmd)));   // 1.31A: commands from scenarios
//
// Disable with STATESCOPE_PROBE=0. Values must be boolean, finite number, string or null
// (anything else is sent as its string form). Do not report secrets: values are recorded as sent.
"use strict";

const net = require("net");

// The pipe name comes from STATESCOPE_PROBE_PIPE when set: the agent sets it for the processes it
// launches, so two agents on one PC do not take each other's reports (1.12A).
const PIPE = "\\\\.\\pipe\\" + ((process.env.STATESCOPE_PROBE_PIPE || "").trim() || "statescope-probe");
const MAX_QUEUE = 1000;              // lines waiting for a connection; oldest dropped first
const MAX_BUFFERED = 1024 * 1024;    // bytes the socket may buffer before lines are dropped
const RETRY_MS = 2000;

const enabled = process.platform === "win32" && process.env.STATESCOPE_PROBE !== "0";
const latest = new Map();            // key -> line (resent on connect)
let screenLine = null;
let queue = [];
let sock = null;
let connected = false;
let retry = null;

function value(v) {
    if (v === null || v === undefined) return null;
    if (typeof v === "boolean" || typeof v === "string") return v;
    if (typeof v === "number") return Number.isFinite(v) ? v : String(v);
    if (typeof v === "bigint") return Number(v);
    return String(v);
}

function enqueue(line) {
    if (queue.length >= MAX_QUEUE) queue.shift();
    queue.push(line);
    pump();
}

function pump() {
    if (!connected) { connect(); return; }
    while (queue.length > 0) {
        if (sock.writableLength > MAX_BUFFERED) { queue = []; return; } // the agent is not reading: drop
        sock.write(queue.shift() + "\n");
    }
}

function connect() {
    if (sock || retry) return;
    // The agent's pipe is receive-only, so the read side ends at once. allowHalfOpen keeps the write
    // side open (without it Node closes the socket right after connecting and reconnects every 2 s).
    const s = net.connect({ path: PIPE, allowHalfOpen: true });
    sock = s;
    s.unref();                       // the probe must not keep the app running
    s.on("connect", () => {
        try {
            connected = true;
            const resend = [];
            if (screenLine) resend.push(screenLine);
            for (const l of latest.values()) resend.push(l);
            for (const l of resend) s.write(l + "\n");
            pump();
        } catch { /* never throw into the app */ }
    });
    s.on("error", () => { /* handled in close; an unhandled 'error' would crash the app */ });
    s.on("close", () => {
        connected = false;
        sock = null;
        queue = queue.filter((l) => !l.startsWith("{\"event\""));   // events are not kept while no agent listens
        retry = setTimeout(() => { retry = null; if (latest.size > 0 || screenLine || queue.length > 0) connect(); }, RETRY_MS);
        retry.unref();
    });
}

// Commands from the agent (1.31A): a second pipe "<name>.cmd" that the agent only writes to, one
// {"cmd":"...","id":n} per line. Connected only once a handler is registered; reconnects every 2 s.
// Do not use the report socket for this: keep reports and commands on separate pipes.
let commandHandler = null;
let cmdSock = null;
let cmdRetry = null;

function connectCommands() {
    if (cmdSock || cmdRetry || !commandHandler) return;
    const s = net.connect({ path: PIPE + ".cmd" });
    cmdSock = s;
    s.unref();
    let buf = "";
    s.on("data", (d) => {
        try {
            buf += d.toString("utf8");
            let i;
            while ((i = buf.indexOf("\n")) >= 0) {
                const line = buf.slice(0, i);
                buf = buf.slice(i + 1);
                let cmd = null;
                try { cmd = JSON.parse(line).cmd; } catch { /* ignore a broken line */ }
                if (typeof cmd === "string" && commandHandler) {
                    try { commandHandler(cmd); } catch { /* the handler must not break the probe */ }
                }
            }
        } catch { /* never throw into the app */ }
    });
    s.on("error", () => { /* handled in close */ });
    s.on("close", () => {
        cmdSock = null;
        cmdRetry = setTimeout(() => { cmdRetry = null; connectCommands(); }, RETRY_MS);
        cmdRetry.unref();
    });
}

function guard(fn) {
    return (...args) => {
        if (!enabled) return;
        try { fn(...args); } catch { /* never throw into the app */ }
    };
}

module.exports = {
    /** Report the current screen ID (wins over the screen rules). null withdraws it. */
    screen: guard((id) => {
        const line = JSON.stringify({ screen: id == null ? null : String(id) });
        screenLine = line;
        enqueue(line);
    }),
    /** Report an internal value under an element.attribute key that the model uses (e.g. "cart.count"). */
    report: guard((key, v) => {
        if (!key) return;
        const line = JSON.stringify({ key: String(key), value: value(v) });
        latest.set(String(key), line);
        enqueue(line);
    }),
    /** Report something that happened, with values. Only names written in the model's events are recorded. */
    event: guard((name, data) => {
        if (!name) return;
        const d = {};
        if (data && typeof data === "object") for (const [k, v] of Object.entries(data)) d[k] = value(v);
        enqueue(JSON.stringify({ event: String(name), data: d }));
    }),
    /**
     * Receive commands sent by a scenario's `do: { probe: "..." }` (1.31A). Put them on the app's own
     * input path (event queue, next tick); do not change the screen directly in the handler. Unknown
     * commands should be ignored. Pass null to stop receiving.
     */
    onCommand: guard((fn) => {
        commandHandler = typeof fn === "function" ? fn : null;
        if (commandHandler) connectCommands();
        else if (cmdSock) cmdSock.destroy();
    }),
};
