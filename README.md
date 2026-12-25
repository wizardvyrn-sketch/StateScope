# StateScope

*English first — 日本語は後半*

StateScope makes debugging and regression-testing **multi-client systems** (several Windows / web terminals talking to a server) cheaper and deterministic.

- **How it works**: an agent on each test terminal turns the screen and app state into short text **state symbols** (screen ID + only the element values the model references, sent as diffs). A host drives scenarios across terminals and judges every step against a human-reviewed **expected-state model**.
- **Deterministic**: no AI at run time. The same record always gets the same verdict, and past runs can be re-judged after the model is corrected.
- **Where AI helps**: AI (Claude Code) analyses the target and drafts the models and scenarios, and triages "needs review" items after a run.
- **Not a replacement for unit tests**: unit tests check one function at a time with the other side mocked; StateScope checks the running system as its users see it, across terminals — notifications that never arrive, late displays, error dialogs shown for an instant, races, screens that disagree with the server ([details](#statescope-and-unit-tests-what-each-checks-and-why-use-both)).
- **What using both gives you**:
  - each kind of bug is caught at the cheapest level — logic by fast unit tests at every commit, integration and timing bugs by StateScope on the integrated build (nightly);
  - a StateScope finding shows where the bug is (server decision or screen update), so a unit test can pin the root cause and guard the fix;
  - "needs review" items expose gaps between the specification and the implementation;
  - checks that needed several people watching several screens run unattended, with evidence attached.

> **Status: 1.69B — pre-release.** Works end to end on the bundled sample system (WPF + WinForms + web + server), was evaluated on two open-source web applications, and was tried on an open-source native (Qt) multi-client system. Tested on the development PC, plus a sample run from the package on one more PC; many design choices are still tentative and the tool has not yet been used on a real project. Interfaces and file formats may change without notice. Version history: [docs/Version.md](docs/Version.md).

## What it does

- **Terminals**: WPF / WinForms apps (UI Automation), web apps (Playwright with installed Edge / Chrome, or Playwright's Firefox), server logs (file or stdout) and read-only JSON APIs.
- **Model** (YAML, reviewed by a human): named states per screen, forbidden states (error dialogs, crashes, error log lines, duplicates…), internal events (log lines, probe events), cross-terminal constraints ("the number registered on A appears on B within 2 s") and agreement rules ("the screen list always matches the server's").
- **Verdicts** per step and scenario: pass / fail / needs review / aborted. Undefined states are recorded and flagged, not guessed. A step can also run a check script on the host (`check:`, 1.61A) for what the screen does not show (a database row, a file): exit code 0 / 1, or a last line True / False (PowerShell). It can also decide from an HTTP answer (1.64A). Combinations across terminals that must never happen (`never:`, 1.65A) fail a run, and anomalies you expect in a scenario can be tolerated with a reason (`tolerate:`, 1.66A).
- **Records**: every symbol and action goes to `events.jsonl`; `rejudge` re-evaluates old runs (one run or a whole folder, listing only what changes) with a new model; `--junit` writes JUnit XML for CI. Nightly runs compare findings with earlier runs (new / again / fixed), mark known issues from `known.yaml` and can run a notification command. HTML reports with a timeline across terminals, a coverage map, evidence screenshots and element trees.
- **Development loop and exploration**: `check` (selectors and states against the screen shown now), `run --attach --watch` (re-run on save against apps you started), `observe` (judge manual tests; with `--draft` it also listens to the operations on WPF / WinForms screens and writes a scenario draft), automatic exploration from model actions (seeded, replayable, shrinkable) with fault injection.
- **Probes**: small parts for C#, browser JavaScript and Node.js that report screen IDs and internal state the screen does not show.
- **Desktop app** (WPF, Japanese / English): setup, run, live terminals, review triage — the same code as the command line.
- **AI integration**: a Claude Code skill and an AI setup guide for analysing a target and drafting definitions, an MCP server (`statescope mcp`), and post-run triage via `claude -p` with a token budget.

## StateScope and unit tests: what each checks, and why use both

StateScope does **not** replace unit tests. They look at different things and are meant to be used together.

| | Unit tests | StateScope |
|---|---|---|
| What is tested | One function or class at a time, in isolation; the other side (UI, network, other clients) is replaced by mocks | The **running system as its users see it**: real screens of several clients, server logs and data APIs, all at the same time |
| Typical bugs found | Wrong calculation, wrong branch, unhandled input in the code | Bugs that appear only when the pieces run together: a notification that never reaches another terminal, a display that updates too late, an error dialog shown for 0.3 s, duplicate numbers from a race, a screen that disagrees with the server's data, a crash on a particular input, a bug that needs an unusual order of operations |
| Expected result written as | Assertions in code, by developers | A human-reviewed **model** in YAML: states per screen, forbidden states, cross-terminal rules ("appears on B within 2 s"); drafted by AI from the real UI and specs |
| When it checks | At the points the test asserts | **Continuously** during the run: every modelled state, and forbidden states even between steps |
| Changes to the target | Test code beside the source | None needed (stable element IDs and probes are optional) |
| On failure | Assertion message and stack trace | Timeline across terminals, the rule that was broken, screenshot and element tree; past runs can be re-judged with a corrected model |
| Speed | Milliseconds; every commit, in CI | Seconds to minutes per scenario; nightly, and a re-run-on-save loop during development |
| Needs | The source code and a test framework | The built apps, a logged-on desktop per test PC, the agent |

Unlike scripted UI tests (Selenium / Playwright scripts), which check only what each script line asserts, StateScope watches all modelled terminals at once and judges the whole run deterministically against one model.

**Using both — the aim**

- **Each kind of bug at the cheapest level.** Logic is pinned down by fast unit tests at every commit. What only shows up when clients, server and timing interact is caught by StateScope, where mocks would give false confidence.
- **No overlap.** Do not write StateScope scenarios for every calculation branch (slow), and do not try to unit-test cross-terminal timing with mocks (brittle).
- **A loop between the two.** Unit tests run in CI on every commit; StateScope runs nightly on the integrated build. When StateScope finds a bug, its timeline, logs and probes show where it is (the server decided wrongly, or the screen was not updated); then add a unit test that reproduces the root cause, so the fix stays guarded by the fastest test.
- **The model as a living specification.** "Needs review" items (states the model does not know) reveal gaps between the specification and the implementation; they become new model states, unit-test cases, or bug reports.
- **Less manual multi-terminal testing.** Checks that used to need several people watching several screens run unattended, with evidence attached.

In the bundled sample, for example, a server exception on a name containing `!` is easy to catch with a unit test (StateScope also catches it through the server's error log), while a late notification to the display, a 0.3-second error dialog, a race that issues the same number twice, or a display list that disagrees with the server is what StateScope is for: each planted bug of this kind makes the intended scenario fail (`sample/eval.ps1`). The unit-test side of this comparison is reasoning about what a unit test can see, not a measurement.

## Install

Download the package `StateScope-<version>-win-x64.zip` (built with [`deploy/build.ps1`](deploy/README.md)), unblock it (Properties → Unblock), unpack it, and run the sample:

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
winget install Microsoft.DotNet.AspNetCore.10
powershell -ExecutionPolicy Bypass -File tools\run-sample.ps1
```

Requirements: Windows 10 / 11 x64; the agent runs in a logged-on, unlocked desktop session (not as a service). Web terminals use installed Edge or Chrome, or Playwright's Firefox (`tools\install-firefox.cmd`). The executables are not signed (Windows SmartScreen may warn).

## Build from source

```powershell
dotnet build StateScope.slnx          # .NET 10 SDK
dotnet test StateScope.slnx
dotnet run --project src/StateScope.Host -- token new sample/statescope/secrets/agent.token
# in another terminal:
src/StateScope.Agent/bin/Debug/net10.0-windows/StateScope.Agent.exe --token-file sample/statescope/secrets/agent.token --no-tray
dotnet run --project src/StateScope.Host -- run sample/statescope
# or the desktop app:
src/StateScope.Desktop/bin/Debug/net10.0-windows/StateScope.Desktop.exe --defs sample/statescope
# the distribution package:
powershell -ExecutionPolicy Bypass -File deploy/build.ps1
```

## Documentation

| For | Document |
|---|---|
| Users | **Manual** — installation, configuration, operation, troubleshooting: [English](docs/guide/en.html) · [日本語](docs/guide/ja.html) |
| AI assistants | **Target analysis and setup guide** (English): [docs/ai/setup-guide.md](docs/ai/setup-guide.md); Claude Code skills in [.claude/skills/](.claude/skills/) |
| Security | [SECURITY.md](SECURITY.md) |
| Developers | Index of the design and development documents (mostly Japanese): [docs/README.md](docs/README.md); building the package: [deploy/README.md](deploy/README.md) |

## Known limitations

- Linux (1.51A–1.52A): the agent runs on Linux for web (Playwright Chromium / Firefox), log and data-source terminals, and Qt desktop apps through AT-SPI (`adapter: atspi`, 1.52A; checked with PySide6 / Qt 6.12 Widgets only). Since 1.53A–1.54A probes (C#, Python, Node; Unix socket) and dialog handling (`dialogs:`) work on Linux too. Since 1.56A evidence screenshots are taken on X11 (libxcb; checked under Xvfb without a window manager only — Wayland-only windows are not captured). Since 1.57A Qt Quick (PySide6) and C++ Qt 6.4 Widgets were checked too (Qt 6.4 exposes no accessible ids: match by `name:`); reading a screen with about 2,000 visible elements takes about 0.7 s per poll. Not yet on Linux: GTK apps, a desktop app or tray. Checked only in a cloud container (Ubuntu 24.04, Xvfb) with `sample/statescope-linux` and `extensions/qt/sample`; not yet on a real Linux desktop (Wayland). The Qt sample terminals use PySide6 (LGPL-3.0), which lives outside the core in `extensions/qt/` and is not bundled.
- Android (1.62A–1.63E, in progress): `adapter: android` terminals (emulator only) are defined, the host / agent side is unit-tested with a fake adb and bridge, and the bridge APK in `android/bridge/` was built and tried on API 35 / API 33 emulators once (1.63A: one scenario passed 13/14 and 15/25; the causes were fixed in 1.63B; the re-check found that `name:` elements were never found, fixed in 1.63D). 1.63E / 1.63F re-check (2 scenarios × 20 runs on each of API 35 and API 33): 80/80 passed once the emulators had warmed up; right after boot it was 60/80, with the screen left undefined for 0.5–0.8 s during a screen change, and the 1.63E hold that targets this fired only once, so its effect is not confirmed. Still in progress: do not rely on it yet.
- Tested on the development PC (host, agent and sample on the same machine), on one more PC with the package, and with the sample split across two machines (a PC and a VirtualBox VM on it, `sample/lan/`). On the two machines, a planted race between two registrations 0.3 s apart is caught in 8 of 10 runs with `sync: true`; the misses come from the VM's UI Automation calls taking up to 0.3 s. Web terminals were checked with installed Edge and Chrome and with Playwright's Firefox. Multiple PCs over a LAN, the tray mode and starting at logon are untested.
- Communication between host and agent is LAN-only and **not encrypted** (shared-token auth + host-IP allow list). Do not expose the agent to untrusted networks. See [SECURITY.md](SECURITY.md).
- WPF evidence screenshots show a blank client area while the display is off, and UI Automation operations take about 2 s each while a screen saver runs (timing-sensitive checks can miss bugs). Start the agent with `--keep-awake` on test PCs: it keeps the display on and closes a running screen saver, without synthetic input. It does not get around an inactivity lock or a screen saver set by policy, nor one that asks for sign-in on resume. Screen saver closing was checked with one screen saver on one Windows 11 PC.
- Element lookup right after a screen change can be slow on very large UIs (thousands of elements); measured only on small screens. UIA `all: true` searches again at every read — narrow it with `path`.
- Modal dialogs: if the target opens a modal dialog while handling a UIA call (a text-changed handler during `type`, a WinForms button handler), its UI Automation stalls until the dialog closes; the action returns as pending and the run goes on. A standard dialog (`MessageBox`, class `#32770`) can be answered with a Win32 button element where the terminal allows it (`win32Dialogs: true`); a modal built with WPF / WinForms controls cannot be answered while it blocks (use a probe command). Actions wait instead of pressing elements in a window disabled by a modal, and a main window hidden behind a sign-in window is kept while that window matches a dialog rule. Dialogs that can open at any time can be handled in the model (`dialogs:` — `wait`, answer with `do`, or `allow`); web dialogs (`alert`) and modals with no reachable button are not covered. All of this was checked on the bundled sample and small WPF / WinForms test apps only (spikes S-8 and S-11), not on Win32 windows. Typing into a WPF text field through UI Automation brings the target window to the foreground.
- WPF standard controls were surveyed on one test app (spike S-9, `prototype/review/spike-S-9-2026-12-08.md`). Not yet possible: reading the off-screen rows of a virtualized list (selecting them works), typing into a rich text box. List items bound to objects are named by their `ToString()` unless the element says `itemName: text`; a closed combo box still shows `ToString()` for its selected item. Toggling a check box through UI Automation does not raise its `Click` event. Context menus cannot be opened (no synthetic input). WinForms and third-party controls were not surveyed.
- The desktop app was checked at 100% display scaling with one agent. Saving Setup rewrites `system.yaml` without its comments (the previous file is kept as `system.yaml.bak`).
- Observing manual tests: actions outside the watched screens trigger constraints only if the model ties them to an internal event. Data-source terminals (`adapter: http`) read only unauthenticated GET endpoints and poll, so very short intermediate states can be missed.
- Scenario drafts from manual operation (`observe --draft`, 1.48A) cover WPF and WinForms only (no web terminals yet), and only operations that show up as UI Automation or WinEvents events: keyboard shortcuts with no visible effect, drag, scroll, context menus and tree expansion are not recorded. Checked with small WPF / WinForms test apps operated by hand and on the bundled sample driven through UI Automation, not on other toolkits or a real project. A WPF button that disappears when pressed is identified from the keyboard focus. Drafts keep typed text as typed (password fields excepted): review them before committing.
- Apps with an embedded browser: WebView2 was checked on one WPF + React app (1.49A: reading and operating through UI Automation; `data-testid` is not visible to UI Automation, HTML `id` is). Saved element trees of the web part can be stale. Electron and CEF are untested.
- Rejudging a past run can only use values that were recorded.
- Script checks (`check:`, 1.61A) run on the host only and were checked with PowerShell on one Windows PC (the sample's `register`) and with `exit0` / `True` / `False` scripts on Linux; the two-machine configuration and the distribution ZIP were not rebuilt for 1.61B. A run stopped with the desktop app's Stop button leaves no `verdicts.json` (the triage screen then says there is no verdict); whether that is intended is not yet decided.
- 1.64A–1.69B: HTTP checks, `never:`, `tolerate:` and Japanese log encodings / dated logs were checked on Linux only (unit tests, the Linux part of the sample, a small web page in Chromium). Choosing items and table rows by text, and pressing the button inside a table row, were also checked through UI Automation with one WPF test app on one Windows VM; rows of a virtualized grid outside the screen are not found.
- 1.69B on Windows: the unit tests pass, but **not every end-to-end check has passed**. They were run only on one slow Windows VM, where the sample without planted bugs failed or needed review in 4 of 11 scenarios (mostly time limits and short undefined states) and 4 of the 7 self-test scenarios did not pass. Slowness of the VM is the likely cause; this has not been confirmed by a run on a faster PC. On that VM the browser driver sometimes ends by itself (cause unknown); since 1.69B it is started again once.
- Automatic exploration only picks actions written in the model and finds a bug only if a seed happens to walk the right order; a replay can differ from the original run when timing matters.
- Probes exist for C#, browser JavaScript, Node.js and Python; the Python and Node probes were checked only against a simulated agent in their own tests. The C#, Node and Python probes are on only when the agent launched the app (or `STATESCOPE_PROBE=1`): start an app by hand with `STATESCOPE_PROBE=1` to use it with `--attach`. Other languages must implement the pipe protocol themselves (described in the AI setup guide), and none has been tried.
- AI triage through `claude -p` was checked only with `--dry-run` (the prompt, not the quality of the answers), and the MCP server has not been used from an actual Claude Code session yet.
- The specification and development records are in Japanese; the manual is in English and Japanese, the AI setup guide in English.
- Most of the code and documents were written with an AI coding assistant (Claude Code) under human direction and review.

## Repository layout

| Folder | Contents |
|---|---|
| `src/StateScope.Core` | OS-independent core: definition types (the schema), judge, records, protocol, state symbols |
| `src/StateScope.Host` | Host: command line `statescope` and MCP server |
| `src/StateScope.Desktop` | Desktop app (WPF) |
| `src/StateScope.Agent` | Agent (Windows): UIA, web, log and HTTP adapters, probe endpoint |
| `src/StateScope.Probe`, `probes/node/`, `probes/python/` | Probe parts (C#, Node.js, Python) |
| `tests/` | Unit and CLI tests (xUnit) |
| `sample/` | Sample system with planted bugs, its definitions and an evaluation script |
| `selftest/` | Self-test: the previous version of StateScope tests this one (desktop app and agent) |
| `deploy/` | Building and scanning the distribution package |
| `docs/` | Manual, AI setup guide, specification and development records |
| `prototype/`, `scripts/`, `assets/` | Throwaway spikes, helper scripts, icons |

## License

MIT — see [LICENSE](LICENSE). Third-party packages keep their own licenses: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

---

## 日本語

複数のクライアント端末で構成されるシステムのデバッグと回帰試験を、効率よく、決定的に行うためのツール群。

- **仕組み**: 各端末のエージェントが、画面と状態を短いテキストの「**状態記号**」（画面 ID と、モデルが参照する要素の値だけ。差分で送る）にしてホストへ送る。ホストはシナリオに沿って各端末を動かし、人がレビューした「**あるべき状態モデル**」と照合して、ステップごとに判定する。
- **決定的**: 実行時に AI を使わない。同じ記録と同じモデルなら、いつでも同じ結果になる。モデルを直したら、過去の実行を再判定できる。
- **AI の使いどころ**: AI（Claude Code）は、対象の分析とモデル・シナリオの下書き、実行後の「要確認」の仕分けにだけ使う。
- **単体テストの代わりではない**: 単体テストは、関数を 1 つずつ、相手を偽物（モック）に置き換えて試す。StateScope は、動いているシステムを利用者から見えるとおりに、端末をまたいで試す。届かない通知、遅れる表示、一瞬だけ出るエラーのダイアログ、競合、サーバーと食い違う画面を捕まえる（[詳しく](#単体テストとの違いと併用のねらい)）。
- **併用の効果**:
  - バグの種類ごとに、いちばん安い段階で捕まえられる。ロジックはコミットごとの速い単体テストで、結合とタイミングのバグは結合したビルドで夜間に StateScope で。
  - StateScope の指摘で、バグの場所（サーバーの判断か、画面の更新か）が分かる。原因を再現する単体テストを足して、直した後も守れる。
  - 「要確認」が、仕様と実装のすき間を見せる。
  - 何人もで何台もの画面を見張っていた確認を、証拠付きで無人で流せる。

> **状態: 1.69B — 公開前の試行版。** 同梱のサンプルシステム（WPF・WinForms・Web・サーバー）で端から端まで動き、OSS の Web アプリ 2 つで評価し、OSS のネイティブ（Qt）のクライアント複数のシステムで試した。確かめたのは開発に使う PC と、配布物でサンプルを流したもう 1 台の PC だけで、多くの決定は仮案のまま、実案件での運用はまだ。形式や使い方は予告なく変わる。版の履歴は [docs/Version.md](docs/Version.md)。

### できること

- **端末**: WPF / WinForms のアプリ（UI Automation）、Web アプリ（Playwright。インストール済みの Edge / Chrome か Playwright の Firefox）、サーバーのログ（ファイルか標準出力）、読み取りの JSON API。
- **モデル**（YAML、人がレビューする）: 画面ごとの状態、禁止状態（エラーのダイアログ、異常終了、エラーのログ、重複など）、内部の出来事（ログの行、プローブ）、端末間の制約（「A で受け付けた番号が 2 秒以内に B に出る」）と一致の規則（「画面の一覧はサーバーの一覧と常に一致する」）。
- **判定**: ステップとシナリオごとに 合格 / 不合格 / 要確認 / 中断。未定義の状態は推測せず、記録して要確認にする。画面に出ない所（DB の行・ファイル）は、ステップの確認（`check:`、1.61A）でホストのスクリプトに確かめさせられる: 終了コード 0 / 1、または最後の行の True / False（PowerShell）。HTTP の応答でも決められる（1.64A）。端末をまたいで起きてはいけない組み合わせ（`never:`、1.65A）は不合格にし、シナリオで起きてよいと分かっている異常は理由つきで許せる（`tolerate:`、1.66A）。
- **記録**: すべての状態記号と操作を `events.jsonl` に残し、モデルを直したら `rejudge` で再判定する（1 つの実行か、フォルダの全部をまとめて。変わったものだけを出す）。`--junit` で CI 向けの JUnit の XML を書く。夜間の実行は、指摘を過去の実行と比べ（新しい・再発・直った）、`known.yaml` の既知の不具合に印を付け、通知のコマンドを実行できる。レポートに端末をまたいだ時系列の図、網羅の地図、証拠のスクリーンショットと要素ツリー。
- **開発中の確認と探索**: `check`（今の画面で要素の指定と状態を確かめる）、`run --attach --watch`（自分で起動したアプリで、保存のたびに流し直す）、`observe`（手動試験の見張り。`--draft` を付けると WPF / WinForms の画面の操作を聞いてシナリオの下書きを書く）、モデルに書いた操作からの自動の探索（種で再現、手順の縮小、故障の注入）。
- **プローブ**: 画面 ID や画面に出ない内部状態を申告する小さな部品（C#、ブラウザーの JS、Node.js、Python）。
- **デスクトップ画面**（WPF、日本語・英語）: 設定、実行、端末の今、要確認の仕分け（CLI と同じ処理）。
- **AI との連携**: 対象の分析と定義の下書きのための Claude Code のスキルと AI 向けの要領書、MCP サーバー（`statescope mcp`）、トークン上限付きの `claude -p` による実行後の仕分け。

### 単体テストとの違いと、併用のねらい

StateScope は単体テストの代わりでは**ない**。見るものが違い、併せて使うことを前提にしている。

| | 単体テスト | StateScope |
|---|---|---|
| 試すもの | 関数・クラスを 1 つずつ切り離して。相手（画面、通信、ほかのクライアント）は偽物（モック）に置き換える | **動いているシステムを、利用者から見えるとおりに**: 複数のクライアントの実際の画面、サーバーのログ、データの API を同時に |
| 見つけやすいバグ | 計算の誤り、分岐の誤り、コードの中で扱っていない入力 | 部品をつないで動かしたときにだけ出るもの: ほかの端末に届かない通知、遅れる表示、0.3 秒だけ出るエラーのダイアログ、競合で重なる番号、サーバーのデータと食い違う画面、特定の入力での異常終了、珍しい操作の順序でだけ出るバグ |
| 期待する結果の書き方 | 開発者がコードの中のアサーションで | 人がレビューする YAML の**モデル**: 画面ごとの状態、禁止状態、端末をまたぐ約束（「B に 2 秒以内に出る」）。実際の画面と仕様から AI が下書きする |
| いつ確かめるか | テストがアサートした時点 | 実行の間**ずっと**: モデルにあるすべての状態と、ステップの合間の禁止状態も |
| 対象への変更 | ソースの横にテストのコード | 要らない（安定した要素の ID とプローブは任意） |
| 失敗したとき | アサーションのメッセージとスタックトレース | 端末をまたいだ時系列の図、破られた約束、スクリーンショットと要素ツリー。モデルを直して過去の実行を再判定できる |
| 速さ | ミリ秒。コミットごとに CI で | 1 シナリオ数秒〜数分。夜間に、開発中は保存のたびに流し直す |
| 要るもの | ソースコードとテストの枠組み | ビルド済みのアプリ、試験 PC ごとにログオンしたデスクトップ、エージェント |

UI の操作を台本にした試験（Selenium・Playwright のスクリプト）は、台本の各行がアサートしたことしか見ない。StateScope はモデルにある端末を同時に見張り、実行の全体を 1 つのモデルで決定的に判定する。

**併用のねらい**

- **バグの種類ごとに、いちばん安い段階で捕まえる。** ロジックは、コミットごとの速い単体テストで押さえる。クライアント・サーバー・タイミングが絡んで初めて出るものは StateScope で捕まえる（モックで試すと「通ったのに本番で壊れる」になりやすい）。
- **重ねない。** 計算の分岐を一つずつ StateScope のシナリオにしない（遅い）。端末をまたぐタイミングをモックの単体テストで試そうとしない（壊れやすい）。
- **2 つの間で回す。** 単体テストはコミットごとに CI で、StateScope は結合したビルドで夜間に流す。StateScope が見つけたバグは、時系列の図・ログ・プローブで「サーバーの判断が誤った」のか「画面が更新されなかった」のかの場所が分かる。原因を再現する単体テストを足せば、直した後は最も速い試験で守られる。
- **モデルが、動く仕様書になる。** 「要確認」（モデルが知らない状態）は、仕様と実装のすき間を見せる。モデルの状態、単体テストのケース、バグの報告のどれかになる。
- **複数の端末を人が見張る手動の試験を減らす。** 何人もで何台もの画面を見ていた確認を、証拠付きで無人で流せる。

同梱のサンプルでいうと、名前に `!` を含むとサーバーが例外になるバグは単体テストで簡単に捕まえられる（StateScope もサーバーのエラーのログで捕まえる）。一方、表示への通知の遅れ、0.3 秒だけのエラーのダイアログ、同じ番号を 2 回出す競合、サーバーと食い違う表示の一覧は StateScope の出番で、これらの仕込んだバグはどれも狙ったシナリオを不合格にする（`sample/eval.ps1`）。比べた表の単体テストの側は、単体テストから何が見えるかの考察で、計測したものではない。

### 導入

配布物 `StateScope-<版>-win-x64.zip`（[`deploy/build.ps1`](deploy/README.md) で作る）を、プロパティで「許可する」にしてから展開し、上の 3 行（ランタイムの導入とサンプルの実行）を流す。Windows 10 / 11 x64。エージェントはログオンしてロックしていないデスクトップで動かす（サービスにはできない）。Web の端末はインストール済みの Edge か Chrome、または Playwright の Firefox（`tools\install-firefox.cmd`）。実行ファイルは署名していない（SmartScreen の警告が出ることがある）。

### ソースからビルドする

上の「Build from source」のとおり（.NET 10 SDK）。

### 文書

| 読む人 | 文書 |
|---|---|
| 利用者 | **マニュアル**（導入・設定・操作・困ったとき）: [日本語](docs/guide/ja.html) · [English](docs/guide/en.html) |
| AI | **デバッグ対象の分析・セットアップ要領書**（英語）: [docs/ai/setup-guide.md](docs/ai/setup-guide.md)。Claude Code のスキルは [.claude/skills/](.claude/skills/) |
| 安全 | [SECURITY.md](SECURITY.md) |
| 開発者 | 設計・開発の文書の索引（主に日本語）: [docs/README.md](docs/README.md)。配布物の作り方: [deploy/README.md](deploy/README.md) |

### 既知の制限

- Linux（1.51A〜1.52A）: Linux で動くエージェントは、Web（Playwright の Chromium / Firefox）・ログ・データ源の端末と、AT-SPI での Qt のデスクトップアプリ（`adapter: atspi`、1.52A。確かめたのは PySide6 / Qt 6.12 の Widgets だけ）。1.53A〜1.54A からプローブ（C#・Python・Node、Unix ソケット）とダイアログの扱い（`dialogs:`）も Linux で動く。1.56A から証拠のスクリーンショットを X11 で撮る（libxcb。確かめたのはウィンドウマネージャーの無い Xvfb だけ。Wayland だけの窓は写らない）。1.57A で Qt Quick（PySide6）と C++ の Qt 6.4 の Widgets も確かめた（Qt 6.4 は accessible id を出さないので `name:` で当てる）。表示中の要素が 2,000 ほどの画面は 1 回の読み取りに約 0.7 秒かかる。Linux でまだ無いもの: GTK のアプリ、デスクトップ画面・トレイ。確かめたのはクラウドのコンテナ（Ubuntu 24.04、Xvfb）での `sample/statescope-linux` と `extensions/qt/sample` だけで、実際の Linux のデスクトップ（Wayland）ではまだ。Qt のサンプルの端末は PySide6（LGPL-3.0）を使い、本体の外の `extensions/qt/` にあって同梱しない。
- Android（1.62A〜1.63E、作業中）: `adapter: android` の端末（エミュレータだけ）は定義でき、ホストとエージェントの側は偽の adb と橋渡しで単体テストし、`android/bridge/` の橋渡しの APK は API 35・API 33 のエミュレータで 1 回試した（1.63A: シナリオ 1 本が 14 回中 13 回・25 回中 15 回合格。原因は 1.63B で直した。再確認で `name:` の要素が見つからない不具合が見つかり、1.63D で直した）。1.63E・1.63F の再確認（API 35・33 で 2 シナリオを各 20 回）: エミュレータが温まった状態では 80/80 合格。起動直後は 60/80 で、画面の移り変わりの途中に 0.5〜0.8 秒の未定義が出た。これに対する 1.63E の「直前の画面を保つ」処理が働いたのは 1 回だけで、効果は確かめられていない。作業中なので、まだ頼らないこと。
- 確かめたのは、開発に使う PC（ホスト・エージェント・サンプルを同じ PC）、配布物で流したもう 1 台の PC、サンプルを 2 台（PC とその上の VirtualBox の VM、`sample/lan/`）に分けた構成だけ。2 台の構成では、0.3 秒差の 2 つの登録の競合（仕込みバグ）を `sync: true` で 10 回中 8 回見つけた。見逃しは VM の UI Automation の呼び出しが最大 0.3 秒かかるため。Web の端末は、インストール済みの Edge・Chrome と Playwright の Firefox で確かめた。LAN の複数の PC、トレイ常駐、ログオン時の起動は未確認。
- ホストとエージェントの通信は LAN 内専用で、**暗号化しない**（共有トークンの認証と、ホストの IP の許可）。信頼できないネットワークにエージェントを出さない（[SECURITY.md](SECURITY.md)）。
- ディスプレイの電源が切れている間は WPF の証拠のスクリーンショットの中身が白くなり、スクリーンセーバーの間は UIA の操作が 1 回 2 秒ほどかかる（時間に敏感な検出が弱くなる）。試験 PC ではエージェントを `--keep-awake` で起動する: 疑似の入力を使わずに、ディスプレイを点けたままにし、動いているスクリーンセーバーを閉じる。ポリシーで決まった無操作のロック・スクリーンセーバーと、再開時にサインインを求めるスクリーンセーバーは回避しない。スクリーンセーバーを閉じるのは、1 台の Windows 11 の 1 種類でだけ確かめた。
- 非常に大きな画面（数千の要素）では、画面が変わった直後の要素の探し直しが遅いことがある（小さな画面でだけ測った）。UIA の `all: true` は読むたびに探し直すので、`path` で範囲を絞る。
- モーダルのダイアログ: 対象が UIA の呼び出しの処理の中（`type` の入力の変更の処理、WinForms のボタンの処理など）でモーダルを開くと、閉じるまで対象の UI Automation が止まる。操作は「途中」で返って実行は続く。標準のダイアログ（`MessageBox`、クラス `#32770`）は、許可した端末（`win32Dialogs: true`）で Win32 のボタンの要素で答えられる。WPF / WinForms の部品で作ったモーダルは、止まっている間は答えられない（プローブの命令で答える）。モーダルで無効になった窓の要素は押さずに待ち、ログインの窓などの後ろに隠れた主ウィンドウは、その窓がダイアログの規則に当たる間は保つ。いつ出るか分からないダイアログは、モデルの `dialogs:` で扱える（`wait`・`do` で答える・`allow`）。Web のダイアログ（`alert`）と、押せるボタンの無いモーダルには使えない。どれも同梱のサンプルと小さな WPF / WinForms の試験用アプリ（スパイク S-8・S-11）でだけ確かめ、Win32 の窓では見ていない。UI Automation で WPF の入力欄に文字を入れると、対象の窓が前面に出る。
- WPF の標準コントロールは、1 つの試験用アプリで調べた（スパイク S-9、`prototype/review/spike-S-9-2026-12-08.md`）。まだできないこと: 仮想化した一覧の画面外の行を読むこと（選ぶことはできる）、リッチテキストへの入力。オブジェクトにバインドした一覧の項目の名前は、要素に `itemName: text`を書かなければ `ToString()` になる。閉じているコンボの選ばれた項目は `ToString()` のまま。UI Automation でチェックボックスを切り替えても `Click` のイベントは起きない。右クリックのメニューは開けない（疑似の入力を使わないため）。WinForms とサードパーティのコントロールは調べていない。
- デスクトップ画面は、表示倍率 100%・エージェント 1 台でだけ確かめた。設定の保存は `system.yaml` を書き直すので、コメントが残らない（元のファイルは `system.yaml.bak` に残す）。
- 手動試験の見張り: 見張っている画面の外の操作は、モデルが内部の出来事に結び付けたときだけ制約のきっかけになる。データ源の端末（`adapter: http`）は認証の無い GET だけを周期的に読むので、ごく短い途中の状態は読み落とす。
- 手動の操作からのシナリオの下書き（`observe --draft`、1.48A）は WPF と WinForms だけ（Web の端末はまだ）で、UI Automation か WinEvents のイベントに出る操作だけ。目に見える結果の無いキーボードのショートカット、ドラッグ、スクロール、右クリックのメニュー、ツリーの開閉は記録しない。確かめたのは、小さな WPF / WinForms の試験用アプリを手で操作した場合と、同梱のサンプルを UI Automation で動かした場合だけで、ほかの作り方や実案件では見ていない。押すと消える WPF のボタンは、キーボードのフォーカスから見分ける。下書きには打った文字がそのまま入る（パスワード欄を除く）ので、コミットする前に見直す。
- 埋め込みブラウザーのアプリ: WebView2 は WPF + React の 1 例で確かめた（1.49A: UI Automation での読み取りと操作。`data-testid` は UI Automation に出ず、HTML の `id` は出る）。Web の部分の要素ツリーの保存は古い内容のことがある。Electron と CEF は未確認。
- 過去の実行の再判定に使えるのは、記録にある値だけ。
- スクリプトの確認（`check:`、1.61A）はホストだけで動く。確かめたのは、Windows の 1 台の PC での PowerShell（サンプルの `register`）と、Linux での `exit0` / `True` / `False` のスクリプト。2 台構成と配布物の ZIP は 1.61B では作り直していない。デスクトップ画面の「止める」で中断した実行には `verdicts.json` が残らない（仕分けの画面は「判定が無い」と出る）。意図した動きかはまだ決めていない。
- 1.64A〜1.69B: HTTP の確認・`never:`・`tolerate:`・日本語の文字コードと日付ごとのログは、Linux でだけ確かめた（単体テスト、サンプルの Linux の部分、Chromium での小さなページ）。文字での項目と表の行の選択と、表の行の中のボタンを押す操作は、UI Automation でも確かめた（Windows の仮想マシン 1 台、WPF の試験用アプリ 1 つ）。仮想化した表の画面の外の行は見つからない。
- 1.69B の Windows での確認: 単体テストは合格したが、**端から端までの確認はすべて合格してはいない**。流したのは遅い仮想マシン 1 台だけで、不具合を入れていないサンプルの 11 シナリオのうち 4 つが不合格か要確認（多くは時間の制限と短い未定義）、自己試験の 7 シナリオのうち 4 つが合格しなかった。仮想マシンの遅さが原因と見ているが、速い PC で流して確かめてはいない。この仮想マシンではブラウザーの補助プログラムがときどき自然に終わる（原因は不明）。1.69B からは 1 回だけ起動し直す。
- 自動の探索は、モデルに書いた操作だけを選び、種がたまたま正しい順序を通ったときだけバグを見つける。タイミングに依るバグは、再現の手順で再現しないことがある。
- プローブは C#・ブラウザーの JavaScript・Node.js・Python。Python と Node のプローブは、自身のテストで模擬のエージェントに対してだけ確かめた。C#・Node・Python のプローブは、エージェントが起動したとき（か `STATESCOPE_PROBE=1`）だけ有効。手で起動したアプリを `--attach` で使うときは `STATESCOPE_PROBE=1` で起動する。ほかの言語はパイプの形（AI 向けの要領書に記載）に沿って自作する必要があり、まだ誰も試していない。
- `claude -p` による AI の仕分けは `--dry-run`（プロンプトの確認）だけで、答えの質は確かめていない。MCP サーバーは、実際の Claude Code からはまだ使っていない。
- 仕様書と開発の記録は日本語。マニュアルは日本語と英語、AI 向けの要領書は英語。
- コードと文書の多くは、人の指示とレビューのもとで AI のコーディング支援（Claude Code）が書いた。

### フォルダ

上の「Repository layout」の表のとおり。

### ライセンス

MIT（[LICENSE](LICENSE)）。依存パッケージはそれぞれのライセンスに従う（[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)）。
