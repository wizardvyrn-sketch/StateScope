# StateScope — Target Analysis and Setup Guide (for AI assistants)

You are setting StateScope up for a **target system** the user wants to debug or regression-test. Follow this guide step by step (S-1 … S-8). Show the user the result of every step before moving on. Everything you write is a **draft** until the user has reviewed it.

`statescope` below means `<package>/bin/host/statescope.exe` (from the distribution package) or `dotnet run --project src/StateScope.Host --` (from the source repository). The bundled sample `<package>/sample/statescope/` is a complete, working example — copy its patterns.

---

## 1. Ground rules (non-negotiable)

1. **Drafts only.** The user reviews every definition file and every change to the target before it is used. Never claim a draft is reviewed or verified unless you ran the check and saw the result.
2. **Ask before changing the target's code** (probes, AutomationIds, `data-testid`). Deliver target changes as a reviewable diff and list where you changed what.
3. **No synthetic input on the user's desktop.** Never use SendKeys, mouse automation or screenshots of the user's screen to "test". StateScope itself operates targets through UI Automation patterns and inside the browser; use `statescope check` / `run` for verification.
4. **No real data, no secrets.** Use fictitious values in definitions and scenarios. Passwords go into `<defs>/secrets/<name>` and are referenced as `${secret:<name>}`. Never put tokens, passwords, personal data or production data into definitions, prompts, probe values or commits. Ask before reading element trees (`explore` output), logs or specs — they may contain real values.
5. **Keep `runs/` and `secrets/` out of Git.** Run records contain the target's screen values.
6. **Determinism is the point.** The judge is deterministic: the same record + the same model = the same verdict. Do not design anything that relies on AI or randomness at judging time.
7. **Ask instead of guessing** when a fact about the target is unknown. Mark assumptions explicitly in your report.

---

## 2. Concepts (one page)

| Term | Meaning |
|---|---|
| Terminal | One observed unit with its own state: one window app instance, one browser page, one server process, one read-only API. Named in `system.yaml`. |
| Adapter | How a terminal is read: `uia` (WPF / WinForms / Win32 via UI Automation), `web` (Playwright: installed Edge / Chrome, or Playwright's Firefox), `log` (log file or stdout of a process), `http` (polls a JSON GET endpoint). |
| Agent | `StateScope.Agent.exe`, one per test PC, in a logged-on unlocked desktop session. Starts/stops targets, reads them, sends **state symbols** (screen ID + only the values the model references, as diffs). |
| Screen | ID derived from window title / URL / presence of elements (`screens/<terminal>.yaml`), or reported by a probe. |
| Element key | `element.attribute`, e.g. `btnNew.enabled`, `lstWaiting.items`. Attributes: `exists visible enabled value text checked count items selected selectedItems`, uia also `expanded`, web also `covered`. UIA `checked` is `true` / `false` / `"indeterminate"` (TogglePattern), or whether the item is selected (radio buttons, tabs). Probe values use the same key shape. |
| State | `screen` + `expect` conditions (+ optional `dialog`). First match from the top wins. Steps wait to `reach` states. |
| Forbidden state | Must never appear, even for an instant: dialog, crash, screen, value condition, log line, event. Optionally scoped to states (`in:`). |
| Event | Something that happened, from a log line (regex, named groups = values) or a probe event. Used as constraint trigger/target and in forbidden states. |
| Constraint | Cross-terminal promise: `when` (trigger on terminal A) → `then` (condition on terminal B) `within` a deadline, optional `data` correspondence. |
| Agreement | Two values (`terminal.element.attribute`) that must not disagree longer than `settle`. No ordering needed. |
| Scenario | `setup` (reset commands, launch order, per-scenario `launchWith` args / env) + `steps` (`do`, `reach`, `wait`, `capture`…), optionally `explore`. |
| Verdicts | pass / fail / needs review (undefined state, open constraint) / aborted (reach timeout, missing or inoperable element). |

---

## 3. Procedure

### S-1 Know the target → deliverable: structure table

Fill this table. Unknown cells: ask the user or find out with `statescope explore` / `check`. Do not guess.

| Item | Answer |
|---|---|
| Processes and how each starts (exe + args, URL, env, working folder) | |
| UI technology per process (WPF, WinForms, Win32, web SPA, Electron, none) | |
| What decides the current screen (title, URL, a unique button, nothing visible) | |
| Stable element names (AutomationId / `data-testid` / ids)? Wording language-dependent? | |
| Logs: file or stdout, format (JSON / text), level field | |
| Read-only APIs (JSON GET, unauthenticated) | |
| Internal state not visible on screen (connections, queues, server decisions) | |
| **May the target's code be changed?** (probes, IDs) | |
| How to reset data between scenarios (command, HTTP call, file to delete) | |
| Secrets needed (logins) — fictitious test values only | |
| Test PCs: one or several, which runs what | |

### S-2 Split into terminals → deliverable: terminal list for `system.yaml`

- One terminal per thing with its own state: each window app instance, each browser page/user, each server process, each data source.
- Several users of the same screen (sync matters) → one terminal per user (`ops1`, `ops2`); identical kinds share definitions with `like: <first>`.
- A test-only control panel is a terminal too (actions target terminal elements).
- A server = `adapter: log` terminal (logs, probe, start/stop, fault injection). Its data API = separate `adapter: http` terminal.

### S-3 Decide how each terminal is read → deliverable: decision table

| Target | Adapter | Screen ID | Elements | Watch out |
|---|---|---|---|---|
| WPF / WinForms / Win32 | `uia` | `title:` regex; if titles don't change, `exists: [<button only that page has>]`; else probe `screen` | AutomationId (WPF `AutomationProperties.AutomationId` or `x:Name`; WinForms `Name`); `name:` as fallback; `path:` to narrow | Elements inside dialogs that have an owner (WPF `Owner` + `ShowDialog`, `MessageBox` with an owner) are found and operable like main-window elements; dialogs without an owner are not (1.36A). Untitled main windows are fine (1.36A): describe screens with `exists:`; add `main: { class: … }` when another window (a "restore settings?" prompt after a crash) can appear instead of the main window, so it is recorded as a dialog. Virtualised `ListBox` hides off-screen items from `items`, but `select` reaches them (1.39A). Row texts in templates: same `x:Name` per row + `all: true` + `path:` to the list. Standard controls (1.39A): `select: { tree: "Fruits > Apple" }` opens the path; `expand:` / `collapse:` (tree nodes, expanders, menus) with attribute `expanded`; `addSelect:` adds to a multi-selection; `type: { slider: "42" }` sets a slider; `value` of a slider / non-editable combo / rich text box is the number / selected item / text. Items bound to objects are named by their `ToString()` (a failed `select` lists the names it saw). A check box toggled through UIA does not raise `Click` (handle `Checked` / bind `IsChecked`). Context menus cannot be opened. WPF popups (combo lists, submenus) are not dialogs (1.38A). |
| Canvas / game without operable elements | `uia` (or `log`) | probe `screen` | probe values | Drive it with probe commands: `do: { probe: "key return" }` + `reach` (1.31A); the target puts commands on its own input queue. Don't build a timed autopilot inside the target. |
| Web page / SPA | `web` | `url:` regex + `exists:` | `data-testid` / `id` by default; else `css:`. `all: true` = all matches (`:has()` filters rows) | Wording follows the browser language: avoid text selectors or fix `launch.locale: en-US`. `items` of a non-`all` element are the **children** of the first match. Toasts can cover buttons (`covered`). Deep pages: `do: { goto: /path }`. |
| Server / daemon | `log` | none | none; log lines → `events` (`log:`), internal state → probe | stdout logs: `log: { stdout: true }` (agent-launched only). Start is complete when `launch.url` answers. |
| Read-only JSON API | `http` | none | values extracted with `path` / `where` / `select` / `first` / `last` / `count` | No auth. Polling (`every`, default 500 ms) misses shorter states. |
| WebView2 (1.49A, checked on one WPF + React app) | `uia` | the host window's title rarely changes → `exists:` | HTML `id` becomes the AutomationId; `data-testid` is **not** exposed; `aria-label` / text is the Name (exact match) | Click, check and `type` (Value) work, also on React inputs (elements of the target's child browser process are operable since 1.49A). Saved element trees (`explore`, evidence `-tree.json`) can show stale web content — trust the screenshot and `check`. The embedded browser keeps its profile (localStorage) between launches: reset it like other saved state. Avoid names that contain today's date or IDs numbered by month. |
| Electron / CEF / Java / Qt | unverified | — | — | Try `statescope explore` with `uia` first; report what is readable. |

List what **cannot** be read from outside (input to S-4):
1. Screen ID not decidable from title / URL / a few elements.
2. No stable element names and IDs cannot be added.
3. Values not on screen (connection state, queue length, what the server decided).
4. "When did it happen" is needed but not in the logs (or log wording is unstable).
5. Canvas / custom drawing that UIA / DOM cannot read.
6. You need to tell *where* a bug is (server decided wrongly vs. screen not updated).

### S-4 Decide probes → deliverable: probe report table (only with the user's consent)

**Read from outside whatever can be read from outside.** Add a probe only for an item from the S-3 list that the model actually uses, and only if the target's code may be changed. Otherwise substitute logs (events), APIs (data sources) or screen elements, and report what stays unobservable.

Probe rules (every language):

| # | Rule |
|---|---|
| P-1 | Never throw. Wrap every reporting path; Node: always handle the socket `error` event. |
| P-2 | Never block. Calls only enqueue; sending happens in the background. |
| P-3 | Never keep the process alive (Node: `unref()` sockets and timers; C#: background thread). |
| P-4 | No agent → do nothing silently; reconnect every 2 s. **On only when the agent launched the app** (1.34A): `STATESCOPE_PROBE` = `0` off, `1` on, `auto`/unset = on only when `STATESCOPE_PROBE_PIPE` is set. A normal start never connects to any pipe. Apps you start by hand for `--attach` need `STATESCOPE_PROBE=1` (the agent logs `no probe connected for '<term>'; an app started by hand needs STATESCOPE_PROBE=1`). Bundled probes expose `enabled` (skip building values when off) and `flush` (the Python / C# probes flush up to 0.5 s at exit by themselves). |
| P-5 | Do not change behaviour: no recomputation, no extra DB reads; report values the app already has, after it decided. |
| P-6 | Bounded queue (1000, drop oldest). Events produced while disconnected are dropped. |
| P-7 | No secrets or personal data (values are recorded unmasked). |
| P-8 | On (re)connect, resend the latest screen and values (not events). |
| P-9 | Commands (1.31A, a scenario's `do: { probe: "…" }`) arrive only if the target registers a handler. The handler runs on the probe's thread: put the command on the target's own input path (event queue, UI dispatcher), never change the screen there, ignore unknown commands, never synthesize keystrokes. |

Placement: report **where the decision is made** (server: right after deciding, before broadcasting to screens; UI: where the displayed value is decided). Also report initial values at startup (otherwise they stay null), ideally before `launch.url` answers.

Report table (deliverable):

| Kind | Name / key | Value | Where in the code | Used in the model as |
|---|---|---|---|---|
| value | `shop.paused` | bool | where pausing/resuming is decided, and at startup | agreement with the screen's paused badge |
| event | `monitor.shop.down` | `msg` | where status changes to down | constraint trigger: screen shows it within 3 s |

- Keys are `element.attribute` and must match the model's keys exactly; choose element names that don't collide with screen elements of that terminal.
- Value type must match what it is compared with (compare to `exists` → report `true`/`false`, not `"paused"`).
- The model cannot filter events by value: put the discriminator into the **event name** (`monitor.shop.down`, not `down` + `{svc: shop}`).
- Emit events on **change**, not on every heartbeat; don't emit the initial "up" as an event.

Parts:

| Target | Part | API |
|---|---|---|
| C# / .NET (netstandard2.0+) | `<package>/probes/csharp/StateScope.Probe.dll` (source: `src/StateScope.Probe`) | `StateProbe.Screen("Board")`, `StateProbe.Report("hub.state", s)`, `StateProbe.Event("ticket.issued", ("number", n))`, `StateProbe.OnCommand(cmd => Dispatcher.BeginInvoke(…))` |
| Browser JS | `window.StateProbe`, injected by the web adapter | `window.StateProbe?.screen("Admin")`, `.report("admin.waiting", n)`, `.event("saved", { id })` — always with `?.` |
| Node.js | `<package>/probes/node/statescope-probe.js` (no deps; copy into the target) | `const probe = require("./statescope-probe"); probe.screen(id); probe.report(key, v); probe.event(name, data); probe.onCommand(fn)` |
| Python (1.31A) | `<package>/probes/python/statescope_probe.py` (standard library only; copy into the target) | `import statescope_probe as probe; probe.screen(id); probe.report(key, v); probe.event(name, **data); probe.on_command(fn)` |
| Other languages | none — write one following §5 and P-1…P-9 | — |

### S-5 Write the definitions → deliverable: definition folder (+ target diff)

Layout: `system.yaml`, `screens/<terminal>.yaml`, `model/*.yaml`, `scenarios/*.yaml`, `secrets/` (ignored), `runs/` (ignored). Add a `.gitignore` with `runs/`, `secrets/`, `*.token`, `*.bak`. Syntax: §4; exact schema: `statescope schema <dir>`.

Modelling rules:
- **States**: one per meaningful situation a step waits for. Order matters (first match wins) — put specific states above general ones. Prefer conditions that are true for the whole state (`btnBack.enabled: true`), not transient ones.
- **Forbidden states**: error dialogs, crashes (`process: crashed`), error log lines, duplicates (`duplicates: true`), forbidden events. If an "error-looking" display is also used in normal operation, scope it with `in: [<states>]` or use the server's error log instead.
- **Constraints over waits**: express cross-terminal timing as constraints (`when`/`then`/`within`), not as `wait` steps. If the other terminal may show any screen, use `then.expect` (screen-independent) instead of `then.reaches`.
- **Agreements** for "these two never disagree" (screen vs. API, screen vs. probe), with `settle` covering propagation. Slow-to-converge pages → agreement with a long `settle`, not a tight constraint.
- **Long waits** (1.35A): a `reach` with a long `within` (waiting for the end of a song, a long job) should get `giveUpAfter: 3s` — it stops waiting once the target screen shows the wrong values and nothing changes for 3 s (or set `settings.reachGiveUpAfter`). Scenarios stop about 1 s after a failure becomes certain (`stopOnFailure`, default true); write `stopOnFailure: false` only for a scenario whose later steps must run anyway.
- **Faults** (1.36A): the first `reach` after `restart` / `kill` only counts states after the terminal changed following the fault (a terminal that has not noticed yet cannot pass on its old state). For a terminal the fault must not affect, write `allowUnchanged: true` on that reach.
- **Startup and readiness** (1.36A): no `wait: 1s` after launch — actions wait until their element exists and is enabled (`settings.actWait`, default 3 s). While a GUI has no recognised screen yet after (re)start (up to `settings.startupGrace`, 10 s), undefined states, agreements and constraints toward it are not judged; teardown is not judged either.
- **Modal dialogs** (1.37A): if an input or button handler opens a modal (`MessageBox` in `TextChanged`, a WinForms button), the action comes back as `pending` and the run continues; model the dialog as a state (`{ screen: Main, dialog: AmountWarning }`). Name dialogs by `class: '^#32770$'` and `text: <regex>` when they have no title. To answer a standard dialog, set `win32Dialogs: true` on the terminal and add `<name>: { button: <id>, in: <dialog> }` to screens (1 OK, 2 Cancel, 6 Yes, 7 No; an OK-only MessageBox uses 2), then `click` it. Elements inside an unowned dialog need `in: <dialog>`. A modal built from WPF / WinForms controls cannot be answered while it blocks — use a probe command or ask for the modal to be opened asynchronously. Since 1.44A an action never presses an element whose window is disabled by a modal: it waits up to `actWait` for the dialog to close (a self-closing "Working…" window needs no step), then fails naming the open dialog. Since 1.45A, write dialogs that can open at any time under the model terminal's `dialogs:` (`wait` / `do` / `allow`; scenarios override with `setup.dialogs`, steps with `dialogs` on the `on` terminal, `off` removes) — a broken rule is a `dialog` finding (fail): a wait dialog open too long, more than `max` answers, an answer that fails or does not close it within 2 s. A forbidden dialog stays forbidden even if it has handling. A main window that hides behind a sign-in window is kept while that window matches a `dialogs` rule — name such windows so the main window is not lost; `window.state` (`normal` / `minimized` / `maximized` / `hidden`, uia only) can go into `expect`. Element names `window`, `ui` and `process` are reserved.
- **Timing**: `within` longer than the other side's update period. Scenario end waits for open deadlines (up to `settings.deadlineWait`, default 30 s); no need to add a trailing reach.
- **Holding a change**: if the target detects changes periodically, keep state-changing actions long enough with `hold:` on that step/action (e.g. monitor interval 2 s → `hold: 3s`).
- **Transient values** (list rebuilt, page reload) are smoothed by `transientSettle` (300 ms); triggers use settled values.
- **Undefined state** = "needs review", not failure. Model every legitimate state you know; leave the unknown ones to show up as review items.
- **Scenarios**: start each from a known state (`setup.reset` + `setup.launch`), first step `reach` the initial states with a generous `within` (10 s). Use `capture` + `${name}` to carry values. Use fictitious inputs.

### S-6 Verify → deliverable: results with explanations

Run in this order and show each result:

1. `statescope validate <defs>` → `ok`. Fix every error (file:line:column).
2. Start the agent (`StateScope.Agent.exe --token-file <defs>/secrets/agent.token --no-tray`; token from `statescope token new <defs>/secrets/agent.token`). Then `statescope check <defs> --terminal <name> --launch` (web deep pages: `--goto /path`). Fix every `MISSING` / `MULTIPLE` / `INVALID` and read which state conditions fail. Keys reported by a probe show as `probe value` and are not problems; `not reported by the probe yet` means the probe never sent that key (report every value once at start).
3. Probes: the agent log (`%LOCALAPPDATA%\StateScope\agent.log` or `--log`) shows `probe pid=… -> terminal <name>` and `probe connected` once per start (repeated reconnects = broken part). `no terminal runs this process` = the target was not started by the agent (or its descendants).
4. The record `runs/<id>/events.jsonl` contains the probe values (`"shop.paused":true`) and events (`"ev":"probe.event"`).
5. Baseline: all scenarios pass without bugs, **at least twice** (no false positives).
6. Known or planted bugs make the intended scenarios fail. A miss: explain whether the model, the reading, or the probe placement has the gap.
7. After model changes: `statescope rejudge <runDir>` (or the whole `runs` folder: it lists only the runs whose verdict or findings change) and explain every changed verdict (new keys are null in old records).

### S-7 (optional) Automatic exploration

Add `actions` under states (`click`, `type`/`select` with `values` or `from: terminal.element.attribute`, web `goto`/`reload`, `weight`, `hold`) and a scenario with `explore: { steps, seed, parallel, faults, faultRate }`. Run `statescope run <defs> --scenario <id> --seed 1 --episodes 5 --shrink`. Failing runs leave `repro/<id>.yaml` (and `-min.yaml`) as ordinary scenarios. Fault injection needs `faults: [restart|kill]` on the terminal in `system.yaml`; only on terminals no person uses.

### S-8 Report to the user

- What you assumed, and what the user should review first (model states, forbidden states, constraint deadlines, target diff).
- What cannot be observed with the chosen setup.
- Verification results (validate / check / runs, with run IDs) and what was not verified.

---

## 4. Syntax reference (compact)

Every file starts with `schema: 1`. Keys are camelCase; unknown keys are errors. Durations: `500ms`, `2s`, `1m`.

### system.yaml
```yaml
schema: 1
name: my-system
tokenFile: secrets/agent.token
agents:
  pc1: { address: "127.0.0.1:7700" }
terminals:
  app:                          # uia
    agent: pc1
    adapter: uia
    launch: { path: 'C:/App/App.exe', args: "--demo", env: { MODE: test }, ready: 30s }
    faults: [restart, kill]     # optional, allows fault injection
    poll: 100ms                 # optional
  app2: { agent: pc1, adapter: uia, like: app, launch: { path: 'C:/App/App.exe' } }
  qtapp: { agent: linux1, adapter: atspi, launch: { path: ./run-app.sh } }   # 1.52A: Linux Qt app via AT-SPI; id = objectName (last segment of the accessible id); click / type / select only; no dialogs:/button/itemName/cell
  web:
    agent: pc1
    adapter: web
    launch: { url: "http://localhost:8080/", browser: msedge, headless: true, locale: en-US, timezone: Asia/Tokyo }   # msedge | chrome | firefox | chromium (1.51A, Linux agent; executable from the agent's STATESCOPE_CHROMIUM)
  server:
    agent: pc1
    adapter: log
    launch: { path: 'C:/App/Server.exe', args: '--port 8080', url: "http://localhost:8080/health", ready: 30s }
    faults: [restart]
    log: { path: runs/server.jsonl, format: json, timeField: time, levelField: level, messageField: msg }
    # text: { path: …, format: text, pattern: '^(?<time>\S+) (?<level>\w+) (?<msg>.*)$' }   stdout: { stdout: true, format: json, … }
    # 1.67A: encoding: shift_jis | euc-jp | utf-16 …; path may use * in the file name (dated logs: logs/app-*.log); timeFormat: "HH:mm:ss.fff" (no date = nearest day); Japanese level words (エラー, 警告) are ranked
  db:
    agent: pc1
    adapter: http
    http:
      url: http://localhost:8080/api/items
      every: 300ms
      values:
        open.items:  { where: { status: open }, select: id }          # list of ids
        open.count:  { where: { status: open }, count: true }
        latest.text: { path: history, select: status, last: true }   # path supports negative indexes: a.1.-1
commands:
  reset: { run: 'if exist runs\app.db del /q runs\app.db', timeout: 10s }     # run on the HOST with cmd /c, cwd = defs folder
  reset-api: { http: "POST http://localhost:8080/api/reset", attached: { terminal: server, http: "POST http://localhost:8080/api/reset" } }
observe: { reset: [reset], launch: [server, app], settle: 2s }
notify: { command: tell-team, when: changed }    # optional: run one of `commands` at the end of `run` (always | notPassed | changed); env STATESCOPE_SUMMARY = notify.md, STATESCOPE_VERDICT, STATESCOPE_EXIT, ...
```
`${env:NAME}` (host environment), `${defs}` (absolute defs path). Relative paths are relative to the defs folder. Write Windows paths in single quotes or with `/`.

### screens/&lt;terminal&gt;.yaml
```yaml
schema: 1
terminal: app
screens:                                        # first match wins; probe screen wins over rules
  - { id: Home, title: "^App - Home$" }
  - { id: Edit, title: "^App - Edit$" }
  - { id: Done, title: "^App - Done$" }
  - { id: Admin, url: "/admin$", exists: [btnCallNext] }
dialogs:
  - { id: ErrorDialog, title: "^Error$" }       # web: alert text
elements:                                       # unlisted keys are used as AutomationId / data-testid / id
  lblNumber: { id: lblNumber, mask: [digits] }
  btnOk:     { name: "OK" }                     # uia Name
  txtMemo:   { id: txtMemo, path: [pnlEdit, grpMemo] }      # uia: walk children by AutomationId
  rowStatus: { id: RowStatus, path: [OrderList], all: true } # uia all: every descendant match under the container (path steps walked as descendants)
  orders:    { id: OrderGrid, itemName: text }              # uia (1.40A): item names from the first text inside each item, not ToString()
  qtyOfA1:   { id: OrderGrid, itemName: text, cell: { row: A-001, column: Qty } }   # uia (1.40A): one grid cell; row/column = 0-based number or name/header
  stOfA1:    { css: "#tbl", cell: { row: { column: No, equal: A-001 }, column: Status } }   # uia / web (1.68A): row by column value (equal / contains / pattern) or { selected: true }
  btnCancel: { css: "#tbl", cell: { column: Action } }      # no row: the step gives it (do.row)
  cart:      { css: "ul.cart" }                             # web
  downNames: { css: ".list a.item:has(.badge.down) .name", all: true }   # web all: items = texts of all matches
masks: [datetime, guid]                         # default; [] disables
```
On web, `id: x` is the HTML id (1.69A; `css` wins), so one `screens` file can serve a WebView2 window (uia) and a browser: put the browser terminals in `system.web.yaml` and pass `--system system.web.yaml` to `validate` / `run`; make `title:` patterns fit both titles. Elements inside a closed `<details>` read as `exists: false` (1.69A). `covered` exists only on web elements. `all: true` with `css` on web; with `id`/`name` on uia. `itemName` only on uia; `cell` on uia and web (1.68A); `cell` reads `exists value text checked enabled`, takes `type` (commits the cell) and `click` (toggles a check box column); a closed combo box still names its selected item by `ToString()`.

### model/*.yaml
```yaml
schema: 1
settings: { undefinedSettle: 500ms, eventLag: 500ms, transientSettle: 300ms, deadlineWait: 30s }
terminals:
  app:
    states:
      Home:    { screen: Home, expect: { btnNew.enabled: true } }
      Sending: { screen: Edit, expect: { app.sending: true } }               # probe value
      Sent:    { screen: Done, expect: { lblNumber.value: { pattern: "^A[0-9]{4}$" } } }
      Any:     { screen: Home, dialog: "*" }                                 # dialog: omitted = none open; "*" = any
      SignIn:  { screen: Home, dialog: SignIn, expect: { window.state: hidden } }   # uia: main window state (1.44A)
      Ready:
        screen: Admin
        expect: { btnCallNext.enabled: true }
        actions:                                 # per state, for automatic exploration only (S-7)
          - { name: call next, click: btnCallNext, weight: 2 }
          - { name: cancel, type: { txtCancel: { from: display.lstWaiting.items } }, click: btnCancel, hold: 1s }
          - { name: rename, type: { txtName: { values: ["Test Taro", "Test!Jiro"] } }, click: btnSave }
    dialogs:                                     # 1.45A, uia only: dialogs that may open at any time (ids from screens dialogs)
      Busy:   { wait: 30s }                      # closes itself; actions and reach wait while it is open
      Notice: { do: { click: noticeLater }, max: 3 }   # the host answers it (recorded as action data.handler); at most max per scenario (default 5)
      Toast:  allow                              # may open; not an undefined state
    forbidden:                                   # one kind per item
      - { dialog: ErrorDialog, name: error dialog }
      - { process: crashed }                     # crashed | exited
      - { screen: Fatal }
      - { expect: { lstItems.items: { duplicates: true } } }
      - { expect: { toast.text: { contains: error } }, in: [Editing] }
      - { event: retried }
    events:
      issued:  { probe: ticket.issued }
  server:
    forbidden:
      - { log: { level: Error, pattern: "timeout" } }
    events:
      canceled: { log: { level: Information, pattern: '^canceled (?<num>A[0-9]{4})$' } }
constraints:
  - name: registered number shows on the display within 2s
    when: { terminal: app, enters: Sent }          # enters | changes: el.attr | event: name | adds: el.attr | removes: el.attr
    then: { terminal: display, reaches: Listing, within: 2s }   # reaches | event | expect: {…} ; reaches+event and expect+event not together
    data: { value: app.lblNumber.value, in: display.lstWaiting.items }   # in | notIn | equalTo | contains ; event side: event.<group>
agreements:
  - { name: display matches server, a: display.lstWaiting.items, b: db.open.items, settle: 2s, ignoreOrder: false }
```
Expected values: scalar = exact match (as string); list `[a, b]` = same items, same order (`[]` = empty); mapping: `equal, isNull, pattern, min, max, ignore, contains, notContains, duplicates, empty, list`. `min`/`max` on lists count items.

### known.yaml (optional, defs root)
```yaml
schema: 1
known:                                 # findings that match get a "known" mark; the verdict does not change
  - reason: slow display refresh (BUG-123)   # required
    scenario: call                     # optional filters: scenario / kind / terminal (exact)
    kind: constraint
    contains: "did not reach Listing"  # contains or pattern (regex) on the finding text: one is required
    until: 2027-01-31                  # optional; ignored (and reported as expired) after this date
```
If every finding of every not-passed scenario is known, `run` exits 0 and JUnit shows `skipped`. Do not use it to hide findings you have not looked at.

### scenarios/*.yaml
```yaml
schema: 1
scenario: register              # default: file name
title: register and show on the display
skip: false
setup:
  reset: [reset]
  launch: [server, display, app]          # in order; closed in reverse at the end
  launchWith:                             # 1.30A: this scenario's launch overrides (uia / log terminals in launch)
    app: { args: "--autopilot ${defs}/autopilot/register.txt", env: { APP_SEED: "3" } }   # args replace system.yaml's, env is merged
  dialogs: { app: { Notice: off } }       # 1.45A: override the model's dialog handling for this scenario (off removes it)
steps:
  - { on: app, reach: { state: Home, within: 10s } }
  - { on: app, do: { click: btnNew }, reach: { state: Editing, within: 3s } }
  - { on: app, do: { type: { txtName: "Test Taro" }, select: { cmbKind: "Normal" }, click: btnSubmit }, reach: { state: Sent, within: 5s }, capture: { num: lblNumber.value } }
  - { note: shows on display, reach: { terminal: display, state: Listing, within: 3s, expect: { lstWaiting.count: 1 } } }
  - { on: web, do: { type: { user: admin, password: "${secret:web-admin}" } } }
  - { on: web, do: { goto: /admin/items } }          # web only, alone in do, same origin as launch.url, no ${secret:}
  - { on: web, do: { reload: true } }
  - { on: app, do: { select: { cmbKind: { contains: Nor } } } }     # 1.68A: contains / pattern; two or more matches abort with the candidates
  - { on: web, do: { click: btnCancel, row: { column: No, equal: "${num}" } } }   # 1.68A: the table cell in that row
  - { check: { http: { url: "http://localhost:5080/api/items/${num}", expect: { status: done } }, within: 3s } }   # 1.64A: only origins in system.yaml or checkOrigins; within = GET / HEAD only
  - { check: { command: sync }, continueOnFailure: true, hold: 1s, tolerate: [{ reason: "BUG-9", kind: check-failed, contains: sync }] }   # 1.66A: also under the scenario; kept in the report, not counted
  - { check: { http: { url: "http://localhost:5080/api/latest" }, capture: { num: number } } }   # 1.69A: use ${num} later; for a command write capture: { num: last } (the last printed line). No value = undecided
  - { wait: 1s, never: { "done but not stored": off } }              # 1.65A: switch a model never rule for this step (setup.never for the scenario)
  - { on: app, do: { probe: "key return" }, reach: { state: Editing, within: 3s } }   # 1.31A: command to the target's probe (uia / log, alone in do)
  - { on: app, onlyIn: Editing, do: { click: btnBack } }
  - { on: app, do: { click: btnPause }, hold: 3s }
  - { do: { restart: server }, quiet: 1s }            # fault injection (allowed by faults)
  - parallel:
      - { on: app, do: { click: btnSubmit } }
      - { on: app2, do: { click: btnSubmit } }
    reach: { terminal: display, state: Listing, within: 3s }
  - parallel:                                         # 1.43A: sync = prepare on each agent, then call at the same time T
      - { on: app, do: { click: btnSubmit } }         # sync: on + exactly one element action, distinct terminals, uia / web only
      - { on: app2, do: { click: btnSubmit } }
    sync: true
  - { wait: 2s, continueOnFailure: false }
explore: { steps: 30, seed: 1, terminals: [app], parallel: 0.2, faults: [{ restart: server }], faultRate: 0.05, quiet: 500ms, stopOnFailure: true }
```
Order inside a step: `wait` → `onlyIn` → `do` (`expand` → `type` → `select` → `addSelect` → `click` → `collapse`; `addSelect` on uia terminals only; `expand` / `collapse` on uia and, since 1.69A, on web: `<details>`, `<summary>` or an element with `aria-expanded`, clicked only when needed) → `parallel` → `quiet` → `reach` → `capture` → `check` → `hold`. `check` (1.61A) runs a `commands` entry on the host and decides pass / fail from it: `check: { command: name, pass: exit0 | true, within: 5s, every: 1s, env: { TICKET: "${num}" } }` (`exit0`, the default: exit code 0 = pass, 1 = fail; `true`: the last line of standard output is True / False — use it for PowerShell, whose `-File` exits 0 even for `$false`). Pass screen values through `env` only. Use a check for what the screen does not show (a database row, a file).

---

## 5. Probe wire protocol (for new languages)

- Windows named pipe `\\.\pipe\statescope-probe` on the same PC (name overridable: the agent passes `STATESCOPE_PROBE_PIPE` to apps it launches — read that variable first). Be on only when `STATESCOPE_PROBE=1`, or when it is unset/`auto` and `STATESCOPE_PROBE_PIPE` is set; off for `0` (same rule as the bundled probes, 1.34A). One-way: target → agent; the agent never writes back on this pipe. Open write-only, or don't close when the read side ends (Node needs `allowHalfOpen: true`).
- Commands (1.31A): a second pipe `<name>.cmd` (e.g. `\\.\pipe\statescope-probe.cmd`) that the agent only writes to, one `{"cmd":"key return","id":12}` per line. Connect to it (read-only) only when the target registers a command handler; reconnect every 2 s. **Never use one pipe both ways**: with synchronous I/O (Python's `open()`), a pending read blocks writes on the same handle and reports stop.
- One JSON object per line, UTF-8, `\n`:
  - screen: `{"screen":"Board"}` (`null` withdraws)
  - value: `{"key":"cart.count","value":3}` (bool, number, string, null)
  - event: `{"event":"order.saved","data":{"id":"A1"}}`
- The agent maps a connection to a terminal by the **connecting process**: the process the terminal launched/attached, or a descendant. Reports from other processes are dropped (`no terminal runs this process` in the agent log).
- Accepted by terminal kind: `uia` and `log` take pipe screen/values/events; `web` takes only `window.StateProbe` in the page; `http` takes none. Values reach the record only for keys the model references; events only if listed under `events:` with `probe:`.
- Implement P-1…P-9 (§3 S-4). Verify with S-6 step 3–4.

---

## 6. Patterns that worked

- **Server truth vs. screen**: probe on the server where status is decided + agreement with the screen badge → separates "server decided wrong" from "screen not updated". Constraint from a server probe event to the screen (`then.expect`, 3 s) gives tighter deadlines than log-based triggers.
- **stdout-only servers**: `log: { stdout: true, format: json }`; when attaching instead, wrap the start as `cmd /c <start> >> "<file>" 2>&1` and read the file.
- **Login**: `${secret:name}` in `type`, value in `<defs>/secrets/name`.
- **Language-dependent web wording**: `launch.locale: en-US`; prefer URL, `data-testid`, classes, icon attributes.
- **Filtered web lists**: `{ css: '.list a.item:has(.badge.bg-danger) .name', all: true }` → names of red rows. CSS selector lists (`a, b`) express "either exists".
- **WPF row texts**: `x:Name` inside the DataTemplate + `{ id: RowStatus, path: [List], all: true }`. To filter by row state, bind a state-dependent AutomationId (`{Binding Status, StringFormat=row_{0}}`).
- **Pages with an unchanged title**: screen rule `exists: [<button only that page has>]`; never reuse an `x:Name` across pages.
- **Covered buttons (toasts)**: a state with `btnYes.covered: true` whose only action closes the toast; the uncovered state has `btnYes.covered: false`.
- **Two agents on one PC**: give one `--probe-pipe <other>`.
- **Two users of one screen**: `ops1`, `ops2` with `like: ops1`.
- **Slow periodic pages** (e.g. 15 s refresh): `within` longer than the period, or an agreement with a long `settle`.

## 7. Pitfalls (seen in practice)

- New keys in `system.yaml` that the desktop app's Setup does not edit survive saving, but comments do not (`system.yaml.bak` keeps the old file).
- A WPF `ListBox` virtualises: off-screen rows are invisible to UIA → `VirtualizingPanel.IsVirtualizing="False"` for short lists, or a probe.
- WinForms `ListBox` looks empty for 10–16 ms while rebuilt — handled by `transientSettle`; don't trigger on raw changes.
- Web pages may report `null` values for a moment during navigation; `undefinedSettle` / `transientSettle` absorb it — don't shorten them without reason.
- Probe values arrive slightly later than UIA values (≈0.5 s seen once): don't combine probe and UIA values in one state condition that must hold at the same instant.
- Process started via `cmd /c`: probe reports come from the child — fine (descendants are accepted).
- Console programs (`python.exe`, `node.exe`) launched by the agent get a pseudo console window (class `PseudoConsoleWindow`). Since 1.28B the agent ignores it; with 1.28A and older it showed up as an unnamed dialog (`dialog  is open`, no state matched) — use `pythonw.exe` there.
- Init commands run through `cmd /c`: a one-liner chained with `&` can silently do nothing and still report `ok`. Put them in a `.cmd` / `.ps1` file; check `exitCode` / `stdout` / `stderr` of the `command` event in `events.jsonl` (1.30A). Don't swap files to change a scenario's start-up: use `setup.launchWith`.
- `validate` fails when a `${secret:name}` file is missing (`secrets/` is not in Git: create it on each machine) and when a scenario injects a fault the terminal's `faults` does not allow.
- Screen saver running → each UI operation ≈2 s (since 1.45A an agent with `--keep-awake` closes it unless it is set by policy or locks on resume); display off → blank WPF screenshots; locked screen → host refuses to run.
- Git Bash rewrites arguments starting with `/` (`--goto /x`) into Windows paths: use PowerShell or `MSYS_NO_PATHCONV=1`.
- Windows PowerShell 5.1 reads BOM-less UTF-8 scripts as the ANSI code page: save scripts with non-ASCII text with a BOM, or keep them ASCII.
- Building from source while the agent runs fails (locked files): stop the agent first.

## 8. Commands

| Command | Use |
|---|---|
| `statescope token new <path>` | create the shared token |
| `statescope validate <defs>` | schema + cross-reference check |
| `statescope explore <defs> --terminal <t> --launch [--seconds 120]` | save element trees per screen (real values!) → `runs/explore/` |
| `statescope lint-ids <tree.json\|dir>` | elements without stable AutomationId |
| `statescope check <defs> --terminal <t> [--launch\|--attach] [--goto /p]` | selectors and states vs. the screen shown now |
| `statescope run <defs> [--system system.web.yaml] [--scenario a,b] [--attach t] [--watch] [--seed n --episodes n --shrink] [--junit file] [--history 10] [--no-notify]` | run and judge; exit 0 pass (or all findings known) / 1 usage / 3 not passed; `--junit` writes JUnit XML for CI; prints `history:` (new / again / fixed vs. earlier runs with the same labels) |
| `statescope observe <defs> [--seconds 60] [--draft [id]]` | judge manual operation; `--draft` also listens to the operations on uia terminals and writes a scenario draft `draft.yaml` into the run folder (review before copying to `scenarios/`) |
| `statescope draft <runDir> [--name id] [--defs dir] [--out file]` | write the draft of an `observe --draft` run again from its record |
| `statescope rejudge <runDir \| runsDir> [--defs dir] [--write]` | judge a past run (or every run in a folder; only changes are listed) with the current model |
| `statescope triage <runDir> [--dry-run]` | AI triage of review items via `claude -p` (budget ~50K tokens) |
| `statescope schema <dir>` | JSON Schemas of the definition files |
| `statescope mcp --defs <defs>` | MCP server (stdio) |

Agent: `StateScope.Agent.exe --token-file <f> [--port 7700] [--listen 127.0.0.1] [--allow <host ips>] [--name pc1] [--log <f>] [--no-tray] [--allow-attach] [--probe-pipe <name>]`.

## 9. Not supported / unverified

- Several PCs over a LAN (designed, not yet tested); host–agent traffic is unencrypted (LAN only).
- Authenticated APIs for `adapter: http`; elements inside dialogs (`uia`); event filters by value (put conditions into event names).
- Probes in languages other than C#, browser JS and Node.js (protocol in §5 should work; untried).
- Electron / CEF / Java / Qt apps via UIA (WebView2: one app checked, 1.49A); very large UIs (thousands of elements) right after screen changes.
