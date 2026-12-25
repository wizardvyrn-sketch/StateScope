# CLAUDE.md

This file guides Claude Code when working in this repository. It is self-contained: do not rely on the user's home-directory CLAUDE.md.

## Project

StateScope — a toolkit that makes debugging multi-client system software efficient. Agents on each test terminal turn the screen and app state into short text **state symbols** (screen ID + only the element values the model references, sent as diffs), and a debug host on a Windows PC drives scenarios and judges each step against a human-reviewed **expected-state model** — deterministically, without AI at run time. AI (Claude Code) is used only to draft models/scenarios from the real UI and specs, and to triage "needs review" items after a run. Main use: unattended nightly regression runs.

[Note] Please display prompt results and any questions in Japanese. Records kept during the software development process may be in English.

**Status: 1.69B** (fixes: a click on a table cell presses the button inside it; a browser driver that ended is started again once). One definition can serve a window and a browser (`--system <file>`, web `id:` and `expand`, 1.69A; `prototype/S19-WebFold`); checks can `capture` values; the report shows the OS / browser versions. Log terminals read Japanese encodings, dated files and times without a date (1.67A); items and table rows are chosen by their text (`contains` / `pattern` / `row:`, 1.68A — checked on web, the UIA part only builds so far). HTTP checks in a step (`check: { http: … }`, 1.64A), cross-terminal forbidden combinations (`never:`, 1.65A) and tolerated anomalies (`tolerate:`, 1.66A) extend the judge. Android emulator terminals (`adapter: android`, 1.62A) are in progress: Core `Android/` (`AndroidSession` with fake-able adb / bridge, window and death rules) and the agent's `AndroidAdapter` / `Adb` / `BridgeClient` exist, the bridge APK source is in `android/bridge/` (Java, no Gradle: `build.py`; run once on API 35 / 33 emulators in 1.63A; 1.63B fixes the launch activity, the reinstall retry, `do: { back: true }`, refresh() on API 33 and case-insensitive `name:` — re-check pending) (`docs/proposals/android-support-2026-12-19.md` §9, §9.5b). The MVP loop runs end to end on the sample system, with scenario checks by host scripts (`check:` in a step, pass by exit code or a True / False line, 1.61A), a WPF desktop app (setup / run / live / review), a dev loop (`run --attach` / `--watch`), live selector checks (`check`), observation of manual tests, internal events and whole-system consistency (data-source terminals, `agreements`), automatic exploration with replay / shrinking, fault injection, probes for C# / JS / Node.js / Python with a command pipe, a distribution package with user manuals (ja / en), a self-test, modal-dialog handling (D-0..D-3, `dialogs:` in the model), nightly operation (history, known issues, notify) and scenario drafts from recorded manual operation (`observe --draft`, listen only) and operation of embedded-browser (WebView2) elements owned by the target's child process, and a JSON index of the definitions for other tools (`export --index`, 1.50A) with per-scenario coverage in `coverage.json` (`scenarios`, 1.55A). Since 1.51A the agent also builds for `net10.0` and runs on Linux for web / log / data-source terminals (Windows-only parts are excluded by the csproj condition and `#if WINDOWS`; `sample/statescope-linux` runs in a cloud session). Since 1.52A Linux desktop apps (Qt first) are read and operated through AT-SPI (`adapter: atspi`, `AtspiAdapter` / `AtspiBus` over D-Bus with Tmds.DBus.Protocol; decisions in `Core/Accessibility/AxTree`); since 1.56A evidence screenshots on X11 come from libxcb (MIT, P/Invoke, `X11Capture`; pixel conversion and PNG in `Core/Imaging`); code that depends on Qt (LGPL) lives in the separate module `extensions/qt/` (Qt sample terminals, `run.sh`, `eval.sh`), never in the MIT core (`docs/proposals/linux-support-2026-12-13.md` §9). What each version added: `docs/Version.md`. Many choices are tentative (`[仮案-NN]`) and await the user's review. Resume point and next action: `docs/plan.md` — read it first.

## Documents (Japanese)

- `docs/spec/` — chapter-split spec 01..10 (10 = desktop app) (**source of truth for behaviour and the base for implementation**: every design / mechanism decision is written here, and code follows the spec; each chapter ends with its open items / tentative decisions).
- `docs/concept.md` — concept study: scope, architecture, risks, phases P-0..P-7 (background; spec wins on conflict).
- `docs/requirements-decisions.md` — every decision with its ID (K-n, 2.x-n, U-n). Wins over concept.md on conflict.
- `docs/plan.md` — progress checklist, current step, next action, the list of tentative decisions (`[仮案-NN]`: chosen option, alternatives, how it will be confirmed), what is unverified, and work-process gotchas (build, scripts). **No design decisions here** — they go into `docs/spec/`.
- `docs/Version.md` — version history.
- `docs/guide/ja.html` + `en.html` (shared `manual.css`, chooser `index.html`) — the user manual in Japanese and English: installation from the package, operational setup (token, agent options, test-PC settings, LAN), definitions, running, desktop app, AI integration, nightly runs, troubleshooting. Screenshots in `docs/guide/img/` are regenerated with `dotnet run scripts/guide_capture.cs -- app`, `-- desktop` (desktop app; uses a temp copy of the sample) and `-- page <report.html> <name>`. **Update both languages** when CLI output, options, definition syntax, screens or setup steps change.
- `docs/ai/setup-guide.md` — target analysis and setup guide for AI assistants (English, concise; shipped in the package with the skill `deploy/package/ai/statescope-setup/`). Its section 4 syntax reference must stay valid: keep it in step with the schema when definition syntax changes.
- `docs/README.md` — index of all documents (user vs. developer).
- `docs/tailoring.md` — tailoring guide: rules and steps for fitting StateScope to a target (adapters, selectors, when and how to add probes, the probe pipe protocol, arrangements that worked). The `statescope-tailor` skill points to it; update it when probes, adapters or definition features change.
- `docs/publishing.md` — publication policy and how a version is published to the public repository (checks, public branch, tag and release).
- `prototype/README.md` — P-0 spikes (S-1 done; S-2..S-5 handled as described there). `sample/README.md` — the sample system, its bugs and how to run it.

## Decided design (do not re-litigate; change only via the documents)

- **Stack**: C# / .NET 10 LTS. Host = CLI `statescope` + MCP server (official MCP C# SDK). Agent = Windows tray app started at logon (UI Automation needs an interactive desktop session, so never a Windows service). UIA through our own thin wrapper over the raw UIA3 COM interop (FlaUI was 2x slower in S-1, [仮案-06]); web through Playwright .NET (installed Chrome / Edge, Playwright's Firefox; no Safari).
- **Judgment is deterministic**: same record + same model = same verdict, so past runs can be re-judged (`rejudge`). Verdicts: pass / fail / needs review / aborted. Final state per step + forbidden states detected mid-way + cross-terminal constraints (order, time in whole seconds, data). Undefined state = record, continue, mark the step "needs review". Abort only on reach timeout (unless the step says continue-on-failure) or a missing / inoperable target element.
- **State symbols** (U-3): flat `"element.attribute": value` diffs with an envelope (kind, terminal, seq, time); a sequence gap makes the host request a full snapshot. Keys match the model's `expect` keys.
- **Definition files** are YAML text under Git; the C# types in Core are the single source of the schema (JSON Schema is generated from them); each file carries `schema: 1`.
- **Probe SDK**: C# via a local named pipe to the agent; JS via a Playwright exposed function (`window.StateProbe`, injected by the agent). It must never throw, block or change the target app; with no agent it does nothing.
- **Security** (LAN only, no TLS): shared token auth, connections only from the host IP, agents operate only the configured target app windows and allow-listed init commands. Password fields send only "filled / empty".
- **AI budget**: post-run triage via `claude -p`, at most ~50K tokens per run (tentative), identical undefined states merged first.

## Code layout

- `src/StateScope.Core` (net10.0, pure, OS-independent): `Definitions/` (YAML types = schema, `DefinitionSet` load/validate, `ExpectValue`), `Exploring/` (`Explorer` picks the next action from the live states with a seeded RNG, `Coverage`), `Judging/` (`TermState`, `Evaluator`, `ScreenResolver`, `Masks`, `Judge`), `Records/` (`RunEvent`, events.jsonl), `Protocol/` (WebSocket messages, `TerminalConfig`), `Symbols/` (envelope, diff, sequence tracking), `Verdict`.
- `src/StateScope.Host` (net10.0, exe `statescope`): `Cli` (entry point tests call), `Runner`, `Shrinker` (run --shrink), `Watch` (run --watch), `Check` (statescope check; analysis is `Core/Judging/LiveCheck`), `AgentClient`, `Reporter`, `Triage`, `Explore`, `McpTools`.
- `src/StateScope.Agent` (net10.0-windows, tray app or `--no-tray`): Kestrel WebSocket server (`Agent`), `TerminalRuntime` (poll loop), adapters `UiaAdapter` (raw UIA3 COM), `WebAdapter` (Playwright), `LogAdapter`, `HttpAdapter` (data source; value extraction in `Core/Symbols/HttpValues`); `ProcessHost`; `ProbeServer` (named pipe).
- `src/StateScope.Probe` (netstandard2.0): the C# probe SDK; references nothing else from StateScope.
- `probes/node/statescope-probe.js`: the Node.js probe (no dependencies; copied into a target). Same pipe protocol and contract as the C# SDK. Test: `node probes/node/test-statescope-probe.js` (1.34A).
- All three probes (C#, Node, Python) share one rule for when they are on (1.34A, U-1): `STATESCOPE_PROBE` = `0` off / `1` on / `auto` or unset = on only when `STATESCOPE_PROBE_PIPE` is set (the agent launched the app), on Windows and (since 1.53A) Linux, where the agent's .NET named pipe is the Unix socket `{temp}/CoreFxPipe_<name>` (the agent also passes `STATESCOPE_PROBE_SOCKET`; peer PID via `SO_PEERCRED`). Change the rule in all three together.
- `probes/python/statescope_probe.py`: the Python probe (standard library only; 1.31A) with its round-trip test `test_statescope_probe.py` (`python probes/python/test_statescope_probe.py`).
- `src/StateScope.Desktop` (net10.0-windows, WPF, exe `StateScope.Desktop`): the desktop app (spec 10). Pages `SetupPage` / `RunPage` / `LivePage` / `ReviewPage` call the same Host code as the CLI (`Runner`, `Triage.Run`, `Cli.Rejudge`, `LiveSession`) — never add a UI-only execution or judging path. Strings live in `Strings/ja.json` + `en.json` (`{loc:T key}` / `Loc.T`); keep both in sync (a test checks it) and never hard-code text in XAML. Shown paths go through `DisplayPaths.Of` (home folder → `%USERPROFILE%`). Elements have `x:Name` so UIA can drive them.
- `tests/StateScope.Core.Tests` (xUnit): judge, definitions, CLI, triage — no Windows UI needed.
- `selftest/` (self-test: StateScope definitions for StateScope itself — the desktop app and an agent under test; see `selftest/README.md` and the Self-test section below), `sample/` (sample system + `statescope/` definitions + `eval.ps1`), `prototype/` (throwaway spikes, not in the solution), `scripts/` (`selftest.ps1`, `third_party_notices.py`, `guide_capture.cs`, `make_icons.py`, `linux-session.sh`, `definition_key_usage.py` — which definition keys the regression definitions use, 1.55A), `assets/icon/` (app icons generated from the icon sheet by `make_icons.py`; used by the Desktop, Agent and Host exes), `.claude/skills/` (statescope-draft, statescope-tailor, statescope-triage).
- `deploy/`: `build.ps1` builds the distribution package (Release, framework-dependent win-x64) into `deploy/out/` (not tracked) and runs `scan.py` (personal / environment data in the ZIP, binaries included); `package/` holds files copied into the package root (README, `tools/`, the AI skill, `licenses/MIT.txt`). Layout: spec 02 §2.6.1.
- Root: `LICENSE` (MIT), `SECURITY.md`, `THIRD-PARTY-NOTICES.md` (generated — do not edit by hand), `Directory.Build.props` (shared build settings incl. path mapping).

## Conventions

- Keep decision logic (diffing, normalisation, judging, sequencing) in Core as pure functions so it is testable without Windows; OS / UIA / browser code stays in the Agent.
- Validate technical unknowns with throwaway spikes in `prototype/` before writing them into the design; spike results go to `prototype/review/`.
- Write design and mechanism decisions into `docs/spec/` first (or in the same change as the code); implement from the spec and keep them consistent. A tentative decision (one option picked among alternatives, still being verified) is marked `[仮案-NN]` in the spec and the code and listed in `docs/plan.md` with its alternatives and confirmation condition. When it is confirmed, remove the marks and move its row to "確定・解消した仮案". Grep `仮案-` before changing one; never reuse a number.
- Identifiers, CLI output, log fields and exception messages are English; documents and code comments may be Japanese.
- Never commit real run records (`runs/`, evidence images, element trees, logs, tokens): they may contain confidential screen values. Test data must be fictitious.
- **Do not drive the user's desktop with synthetic input.** Spikes and tests read and operate only windows they launched themselves (the spike's own window or the sample system), through UIA patterns (Invoke / Value), never SendKeys. The one exception (decision 2.7-6, 1.37A): on terminals with `win32Dialogs: true`, the agent may post `WM_COMMAND` to a button of a standard dialog (`#32770`) of the target process — no synthetic input, no focus change. A second one (1.45A, [仮案-79]): an agent started with `--keep-awake` closes a running screen saver (`WM_CLOSE` to its window, then ending the `.scr` process) — never one set by policy or one that locks on resume. Never claim a UI behaviour was verified unless it was observed; record what is unverified in `docs/plan.md`.
- **Windows checks from a cloud (Linux) session** (decided by the user 2026-12-13): when a change needs Windows confirmation (UIA, WPF / WinForms, the desktop app, the agent's Windows parts, anything the Linux gates cannot run), push the work branch and ask the user to run `sample/lan/gate-lan.ps1 -Vm <vm> -Pc <pc> -Branch <branch>` on the development PC (the PC host + the Windows VM; one line on the VM updates its package; `-WithPc` adds the single-PC gate, off by default because the user works on that PC). The user pastes the summary back; record it in `docs/plan.md` (版ごとの関門の結果). Do not claim Windows behaviour from Linux runs.
- Single-step sessions: one step → build + test → update `docs/plan.md` (check off, 現在のステップ / 次の作業, gotchas) → commit only when the user asks. Conversation history is not the continuity mechanism; `docs/plan.md` is. After a step, suggest `/clear` and resuming from plan.md.

## Commands

```bash
dotnet build StateScope.slnx
dotnet test StateScope.slnx
# Linux (1.51A, cloud session or Linux PC): the agent builds for net10.0; Windows-targeted projects restore with EnableWindowsTargeting
dotnet build src/StateScope.Agent -f net10.0 && dotnet build sample/Server
STATESCOPE_CHROMIUM=<chromium executable> src/StateScope.Agent/bin/Debug/net10.0/StateScope.Agent --token-file sample/statescope-linux/secrets/agent.token --no-tray &
dotnet run --project src/StateScope.Host -- run sample/statescope-linux
scripts/linux-session.sh -- <command>          # no display: Xvfb + D-Bus session + AT-SPI bus around the command
STATESCOPE_QT_PYTHON=<python with PySide6> extensions/qt/sample/run.sh [--scenario register]   # Qt sample (adapter: atspi), separate module
extensions/qt/sample/eval.sh                    # Qt sample: planted bugs crash-input / flash-dialog / double-register
dotnet run --project src/StateScope.Host -- help
dotnet run --project src/StateScope.Host -- validate sample/statescope
# end to end (opens the sample's WPF/WinForms windows top-left without focus; web runs headless):
dotnet run --project src/StateScope.Host -- token new sample/statescope/secrets/agent.token   # once
src/StateScope.Agent/bin/Debug/net10.0-windows/StateScope.Agent.exe --token-file sample/statescope/secrets/agent.token --no-tray   # separate terminal
dotnet run --project src/StateScope.Host -- run sample/statescope [--scenario register]
dotnet run --project src/StateScope.Host -- run sample/statescope --attach server,display --watch   # dev loop: borrow apps you started (agent needs --allow-attach), re-run on save / Enter
dotnet run --project src/StateScope.Host -- check sample/statescope --terminal reception [--launch] [--goto /path]  # selectors and model states vs. the screen shown now (--goto: web terminals)
dotnet run --project src/StateScope.Host -- observe sample/statescope --seconds 120                  # watch a manual test (reset/launch defaults: system.yaml observe:)
src/StateScope.Desktop/bin/Debug/net10.0-windows/StateScope.Desktop.exe --defs sample/statescope [--page run] [--lang en] [--settings <file>] [--no-splash]   # desktop app
powershell -File sample/eval.ps1      # detection per planted bug (~10 min)
powershell -File sample/nightly.ps1 [-Defs sample/statescope-lan]   # one unattended night (Task Scheduler); two machines: sample/lan/README.md (make-defs.ps1 writes statescope-lan/)
powershell -ExecutionPolicy Bypass -File scripts/selftest.ps1 [-Scenario a,b] [-NoBuild] [-Refresh]   # self-test (~1 min): the tester build drives this build
powershell -ExecutionPolicy Bypass -File deploy/build.ps1 [-NoZip] [-NoScan]   # distribution package -> deploy/out/ (stop the agent first)
python -X utf8 deploy/scan.py --tracked .                                      # personal / environment data in tracked files
powershell -ExecutionPolicy Bypass -File scripts/gate-windows.ps1 [-Level quick|full]   # Windows gate on one PC (build, unit, sample; full: + eval, self-test)
powershell -ExecutionPolicy Bypass -File sample/lan/gate-lan.ps1 -Vm <vm> -Pc <pc> [-Branch <branch>]   # check a version made in a cloud session on this PC + the VM (sample/lan/README.md D6); paste the summary back
python -X utf8 scripts/definition_key_usage.py [--unused]                      # which definition keys the sample / self-test definitions use (reference, not a gate; needs PyYAML)
```

Rebuilding while the agent or a run is using the binaries fails or breaks the run: stop them first.

## Self-test (StateScope tests StateScope)

Unit tests cover Core; the **self-test** covers what they cannot see: the desktop app, the agent, and the run flow end to end. The **tester** is the previous version (the last commit, built into `.selftest/tester/` by `scripts/selftest.ps1`); the **system under test** is this working tree's Debug build. Keeping the tester one version behind avoids the same bug on both sides.

**Quality gate for every version** (before committing it): `dotnet test` → `scripts/selftest.ps1` (all pass) → `run sample/statescope` (all pass); add `sample/eval.ps1` when judging, adapters or the sample change. After committing a version, run `scripts/selftest.ps1 -Refresh` so the next version is tested by this one. Report every gate result honestly in `docs/plan.md`.

**When you change one of these, review the self-test items listed with it** (definitions under `selftest/statescope/`):

| Change | Review in the self-test |
|---|---|
| Desktop XAML: `x:Name` / AutomationId, page layout, which page opens first, list virtualization | `screens/desktop.yaml` (page = a button only that page has), `model/desktop.yaml` states, scenario steps. Keep `x:Name` unique across pages (the agent reads by ID) |
| Desktop text in `Strings/en.json` that scenarios compare (`STATUS // …`, `RESULT // …`, `Verdict … //`, `N of M scenarios passed`) | `model/desktop.yaml` and scenario `expect` values |
| Desktop startup arguments, settings file, live view / run flow / review flow | `system.yaml` (`desktop` launch args) and the scenario for that page (`desktop-run`, `desktop-stop`, `live`, `review`) |
| Agent options, log line format or messages (`listening`, `host connected`), probe pipe | `system.yaml` (`sut-agent` args and log `pattern`), `model/desktop.yaml` (`sut-agent` events), `model/constraints.yaml` |
| Host CLI / Runner / Triage / rejudge output that the desktop shows (`rejudged with model`, scenario result lines) | `review` and `desktop-run` `contains` checks |
| Runner stopping on failure (`stopOnFailure`), the scenario result line (`[stopped: …]`) or `not executed (stopped)`; the sample bug `double-register` | `desktop-fail-stop` (the only self-test scenario that goes through a failing run) |
| The sample system (scenario IDs such as `name-hash`, number of terminals, system name) | `nav`, `desktop-run`, `model/desktop.yaml` (`Setup` expects the sample's name) |
| Definition schema or syntax (new / renamed keys) | The self-test definitions must stay readable by the **tester** version. Use a new feature in `selftest/` only after refreshing the tester to a version that has it |
| UIA adapter behaviour (element resolution, timing, screen rules) | Workarounds for the tester's old behaviour (`selftest/README.md` "テスター版の制約"). Remove them once the tester is refreshed past the fix, and re-run |
| Version bump / tester refresh | Run `selftest.ps1 -Refresh`, then the full self-test; remove workarounds that the new tester no longer needs; update `selftest/README.md` |

A self-test failure is either a product bug (fix it, note it in `selftest/README.md` "見つけたこと") or a stale self-test item (fix the definition per the table). Never weaken an expectation just to make it pass without saying why in the definition's comment.

## Publication

The tracked files are published: the public repository `wizardvyrn-sketch/StateScope` (MIT) gets each version as one commit on its own history, while the development history stays in a private repository (`origin`). Write everything for public readers. Policy and the publishing steps: `docs/publishing.md`.

- **No personal or environment data in tracked files**: no real names, Windows user names, home-directory paths (`C:` + `\Users\<name>`), machine names, e-mail addresses, tokens, internal host names, or names of customers / real systems under test. Use relative paths and placeholders (`<user>`, `example.com`, `pc1`). Check `git diff --cached` for these before every commit.
- **Test data, sample data and screenshots are fictitious.** Real run records (`runs/`, evidence, element trees, logs, `*.jsonl`, `*.db`) and secrets (`secrets/`, `*.token`) never go into Git; the `.gitignore` covers them — do not weaken it.
- **History stays private.** Never change the repo-local git identity, and never switch this repository to public: the public repository is updated from the public branch under the public identity (`docs/publishing.md`).
- **Licensing**: StateScope is MIT. Add only dependencies with permissive, MIT-compatible licenses (MIT, Apache-2.0, BSD); ask the user before adding anything else (GPL/LGPL, unclear or commercial). **Separate modules `extensions/<name>/`** (1.52A, [仮案-87]) may use LGPL components (dynamically linked or imported, never bundled; nothing GPL-only): the core (`src/`, `tests/`, `StateScope.slnx`, the package, the core gates) never references them, they talk to the core only through open contracts (AT-SPI, the probe pipe, definition YAML), and each states its dependencies' licenses at the top of its README. After adding or upgrading a package run `dotnet restore StateScope.slnx` then `python -X utf8 scripts/third_party_notices.py`, and commit the regenerated `THIRD-PARTY-NOTICES.md`. Do not copy code from elsewhere unless its license allows it and it is credited.
- **Public-facing text**: CLI output, log fields, exception messages and identifiers are English. `README.md` and `SECURITY.md` are English + Japanese — keep both halves in sync. Specs under `docs/` may stay Japanese.
- **Be honest in public documents**: keep the status line and *Known limitations* in `README.md` current (untested environments, tentative decisions, AI-written code). Never claim support, security guarantees or verification that did not happen.
- **Security-relevant changes** (transport, auth, what the agent may operate, what the host executes, what goes into records or AI prompts) update `SECURITY.md` and `docs/spec/09-debug-and-logs.md` in the same change.
- **Release builds must not embed local paths**: keep `Deterministic`, `PathMap` and Release `DebugType=none` in `Directory.Build.props`. Any binary distribution is built from a clean checkout of the public commit and the artifact itself is scanned before upload.
- **No mentions of the user's other projects or personal workflow** in tracked files.

## Version management

- `docs/Version.md` is the source of truth (history table); keep `AppInfo.Version` in `src/StateScope.Core/AppInfo.cs` in sync.
- Feature/improvement: bump the number (`0.1A` → `0.2A`); bug fix: bump the letter (`0.1A` → `0.1B`).

## Git

- Remote `origin` = `https://github.com/wizardvyrn-sketch/StateScope-dev` (**private**, development history), default branch `main`. The public repository `wizardvyrn-sketch/StateScope` (remote `public`) is updated from the branch `public-main` (`docs/publishing.md`); never push development history to it. The repo-local git identity is set; do not change it.
- Push only when the user asks. Never change the repository's visibility, add collaborators, create releases or enable integrations unless the user explicitly asks (publication follows `docs/publishing.md`).
