# S-17: Android の橋渡し（試作）

結果は [../review/spike-S-17-2026-12-19.md](../review/spike-S-17-2026-12-19.md)。検討は [android-support-2026-12-19.md](../../docs/proposals/android-support-2026-12-19.md)。使い捨て。製品のコードは変えていない。

| 部品 | 内容 |
|---|---|
| `bridge/` | 橋渡し（Java、Android の API だけ、約 270 行）。`am instrument` で起動し、`UiAutomation` で窓の一覧・木・意味の操作・窓の通知イベントを、loopback の TCP の 1 行 1 件の JSON で返す。座標のタップは持たない |
| `sample/` | 見本アプリ（Button・EditText・CheckBox・Spinner・一覧・AlertDialog・1 秒で消えるダイアログ・権限・ブロック・クラッシュ。`--ei n 500` で追加のラベル） |
| `build.py` | Gradle なしのビルド（aapt2 + javac + d8 + zipalign + apksigner）。`ANDROID_SDK_ROOT`（platform android-35・build-tools 35.0.0）と `JAVA_HOME`（JDK 17 以上）が要る |
| `s17lib.py` | adb の包み、`uiautomator dump`（方式 A）、橋渡しの客 |
| `measure_a.py` / `measure_b.py` / `measure_b2.py` | 測定（A、B、B の追加の確認）。結果は `out/result-*.json`（追跡の外） |

```
python -X utf8 build.py                       # out/bridge.apk, out/sample.apk
adb install -r out/bridge.apk; adb install -r out/sample.apk
python -X utf8 measure_a.py                   # 橋渡しを動かさずに
python -X utf8 measure_b.py                   # 橋渡しは measure_b.py が起動する
python -X utf8 measure_b2.py
```

エミュレータは `-no-snapshot-save`、窓なしで足りる（API 35、Google APIs、x86_64。ハードウェア支援が要る）。`measure_b2.py` の外からの kill の試験だけ、Google APIs のイメージの `su 0` を使う。
