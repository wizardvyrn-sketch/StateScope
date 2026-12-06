// S-7 spike: the Node probe side of the two-pipe form (throwaway). node client_node.js <seconds>
// net.connect to an outbound-only server pipe (the agent only writes) and to the report pipe at the same time.
"use strict";
const net = require("net");
const seconds = Number(process.argv[2] || 5);
const name = "\\\\.\\pipe\\statescope-s7-two";
const { performance } = require("perf_hooks");
const us = () => Math.round((performance.timeOrigin + performance.now()) * 1000); // wall clock in µs
const delays = [], writes = [];
const rep = net.connect({ path: name, allowHalfOpen: true });
const cmd = net.connect({ path: name + ".cmd" });
let buf = "";
cmd.on("data", d => {
  buf += d.toString("utf8");
  let i;
  while ((i = buf.indexOf("\n")) >= 0) {
    const line = buf.slice(0, i); buf = buf.slice(i + 1);
    const msg = JSON.parse(line);
    delays.push((us() - msg.sentUs) / 1000);   // not comparable across processes on this PC (clock offset); see the round trip below
    rep.write(JSON.stringify({ ack: msg.id }) + "\n"); // echo at once: the server measures the round trip on its own clock
  }
});
cmd.on("error", e => console.error("cmd error", e.code));
rep.on("error", e => console.error("rep error", e.code));
let n = 0;
const timer = setInterval(() => {
  const t0 = process.hrtime.bigint();
  rep.write(JSON.stringify({ screen: "PLAY", values: { n: ++n } }) + "\n");
  writes.push(Number(process.hrtime.bigint() - t0) / 1e6);
}, 50);
setTimeout(() => {
  clearInterval(timer);
  const s = xs => { xs = [...xs].sort((a, b) => a - b); return xs.length ? { n: xs.length, median: +xs[xs.length >> 1].toFixed(2), max: +xs[xs.length - 1].toFixed(2) } : { n: 0 }; };
  console.log(JSON.stringify({ client: "node", writeMs: s(writes), commandDelayMs: s(delays) }));
  rep.end(); cmd.destroy();
}, seconds * 1000);
