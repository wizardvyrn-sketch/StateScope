# deploy/ — building the distribution package

*English first — 日本語は後半*

`build.ps1` builds the package that users unpack and run (layout: `docs/spec/02-components.md` §2.6.1):

```powershell
powershell -ExecutionPolicy Bypass -File deploy/build.ps1          # -> deploy/out/StateScope-<version>-win-x64.zip (+ .sha256)
python -X utf8 deploy/scan.py deploy/out/StateScope-<version>-win-x64.zip   # build.ps1 already runs it
python -X utf8 deploy/scan.py --tracked .                           # the repository's tracked files
```

- Needs the .NET 10 SDK and Python 3 (for the scan). Stop the agent and any running `statescope` first (their files get locked).
- `out/` is not tracked by Git. Never commit the package or put it anywhere public before the scan says `ok`; for a public release, rebuild it from the public commit (`docs/publishing.md` §3).
- `package/` holds the files copied as they are into the package root: the package README, `tools/` (`run-sample.ps1`, `install-firefox.cmd`), the Claude Code skill `ai/statescope-setup/SKILL.md` (the build adds `docs/ai/setup-guide.md` next to it) and `licenses/MIT.txt` (the build adds the Apache-2.0 text from the bundled Playwright).
- The build also copies the manual (`docs/guide/`), the AI setup guide (`docs/ai/setup-guide.md`), `LICENSE`, `THIRD-PARTY-NOTICES.md`, `SECURITY.md`, the probes and the sample system (its `system.yaml` is rewritten to point to `sample/apps/`), and checks the packaged sample with `statescope validate`.

## 日本語

`build.ps1` が、利用者が展開して使う配布物を作る（構成は `docs/spec/02-components.md` §2.6.1）。上のコマンドのとおり。

- .NET 10 SDK と Python 3（検査用）が要る。先にエージェントと実行中の `statescope` を止める（ファイルがロックされる）。
- `out/` は Git の対象外。検査が `ok` になる前の配布物は、コミットも公開もしない。公開の配布物は、公開用のコミットから作り直す（`docs/publishing.md` §3）。
- `package/` は配布物のルートにそのまま写すもの（配布物の README、`tools/`、Claude Code のスキル `ai/statescope-setup/SKILL.md`、`licenses/MIT.txt`）。マニュアル・AI 向けの要領書・ライセンス・プローブ・サンプル（`system.yaml` の起動のパスを `sample/apps/` に書き換える）は、ビルドが写す。写したサンプルは `statescope validate` で確かめる。
