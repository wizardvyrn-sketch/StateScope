# StateScope — distribution package (Windows x64)

*English first — 日本語は後半*

StateScope makes debugging and regression-testing multi-client systems (Windows desktop apps, web apps and servers working together) deterministic: an agent on each test PC turns the screens into short text state symbols, and the host judges every step against a human-reviewed expected-state model — no AI at run time.

**Manual**: [docs/guide/en.html](docs/guide/en.html) (English) · [docs/guide/ja.html](docs/guide/ja.html) (日本語)
**Setting StateScope up for your system with an AI assistant**: [docs/ai/setup-guide.md](docs/ai/setup-guide.md) and the Claude Code skill in `ai/statescope-setup/`.

## Requirements

- Windows 10 / 11, x64. The agent must run in a logged-on, unlocked desktop session (not as a service).
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) and **ASP.NET Core Runtime 10** (both x64). With winget:
  ```powershell
  winget install Microsoft.DotNet.DesktopRuntime.10
  winget install Microsoft.DotNet.AspNetCore.10
  ```
- For web terminals: Microsoft Edge or Google Chrome installed, or Playwright's Firefox (`tools\install-firefox.cmd`, about 100 MB download).

## Try it with the bundled sample (one PC, about 1 minute)

Before unpacking, right-click the ZIP → Properties → check **Unblock** (the files are not signed; Windows SmartScreen may warn when an executable starts). Then, in the unpacked folder:

```powershell
powershell -ExecutionPolicy Bypass -File tools\run-sample.ps1
```

It creates a shared token, starts the agent, runs the 7 sample scenarios (small windows of the sample apps open at the top-left of the screen; do not close them), prints `result: pass` and the path of `report.html`, and stops the agent. Add `-Bugs flash-dialog` to see a planted bug being caught.

## Contents

| Folder | What |
|---|---|
| `bin/host/statescope.exe` | Host: command line and MCP server (`statescope help`) |
| `bin/agent/StateScope.Agent.exe` | Agent: one per test PC |
| `bin/desktop/StateScope.Desktop.exe` | Desktop app (setup, run, live view, review) |
| `probes/` | Probe parts: C# (`StateScope.Probe.dll`, netstandard2.0), Node.js (`statescope-probe.js`) and Python (`statescope_probe.py`, 1.31A) |
| `sample/` | Sample system (`apps/`) and its definitions (`statescope/`) |
| `docs/` | Manual (`guide/`), AI setup guide (`ai/setup-guide.md`) |
| `ai/statescope-setup/` | Claude Code skill — copy it into `<your project>/.claude/skills/` |
| `tools/` | `run-sample.ps1`, `install-firefox.cmd` |

## Status and limitations

Pre-release. Tested on a single PC (host, agent and sample on the same machine); multiple PCs over a LAN are untested. Host–agent traffic is LAN-only and not encrypted — read [SECURITY.md](SECURITY.md). Most of the code and documents were written with an AI coding assistant (Claude Code) under human direction and review. Known limitations: see the manual, section "Known limitations".

License: MIT ([LICENSE](LICENSE)). Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and `licenses/`.

---

## 日本語

複数の端末（Windows のアプリ、Web の画面、サーバー）が連動するシステムのデバッグと回帰試験を、決定的に行うためのツール。各試験 PC のエージェントが画面を短いテキストの状態記号にし、ホストが人のレビューしたあるべき状態モデルと照合して、ステップごとに判定する（実行時に AI を使わない）。

**マニュアル**: [docs/guide/ja.html](docs/guide/ja.html)（日本語） · [docs/guide/en.html](docs/guide/en.html)（English）
**AI で自分のシステムに合わせて設定する**: [docs/ai/setup-guide.md](docs/ai/setup-guide.md)（英語）と、Claude Code のスキル `ai/statescope-setup/`。

## 必要なもの

- Windows 10 / 11（x64）。エージェントは、ログオンしてロックしていないデスクトップで動かす（サービスにはできない）。
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) と **ASP.NET Core Runtime 10**（どちらも x64）。winget なら上の 2 行。
- Web の端末には、インストール済みの Microsoft Edge か Google Chrome。Playwright の Firefox を使うなら `tools\install-firefox.cmd`（約 100 MB をダウンロード）。

## 同梱のサンプルで試す（1 台の PC、1 分ほど）

展開する前に、ZIP を右クリック →「プロパティ」→「許可する」にチェック（署名していないため。起動のときに Windows SmartScreen の警告が出ることがある）。展開したフォルダで:

```powershell
powershell -ExecutionPolicy Bypass -File tools\run-sample.ps1
```

共有トークンを作り、エージェントを起動し、サンプルの 7 シナリオを流して（画面の左上にサンプルの小さなウィンドウが出る。閉じない）、`result: pass` と `report.html` の場所を出し、エージェントを止める。`-Bugs flash-dialog` を付けると、仕込んだバグを見つける様子が見られる。

## 中身

上の表（Contents）のとおり。`ai/statescope-setup/` は、自分のプロジェクトの `.claude/skills/` に写して使う。

## 状態と制限

公開前の試行版。確かめたのは 1 台の PC（ホスト・エージェント・サンプルを同じ PC に置く）だけで、LAN の複数の PC では未確認。ホストとエージェントの通信は LAN 内専用で暗号化しない（[SECURITY.md](SECURITY.md)）。コードと文書の多くは、人の指示とレビューのもとで AI（Claude Code）が書いた。既知の制限はマニュアルの「既知の制限」。

ライセンス: MIT（[LICENSE](LICENSE)）。第三者の部品: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) と `licenses/`。
