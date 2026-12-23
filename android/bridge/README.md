# StateScope bridge (Android)

A small test APK that the agent installs **into the emulator** (never into the app under test) for `adapter: android` terminals. It runs as an instrumentation with `UiAutomation` (no root), listens on the emulator's loopback only, and answers the agent through `adb forward`. Protocol and rules: [spec 03 §3.1.6](../../docs/spec/03-symbols-and-protocol.md) (Japanese); design: [docs/proposals/android-support-2026-12-19.md](../../docs/proposals/android-support-2026-12-19.md).

- Operations: `hello` (token), `windows`, `tree`, `find`, `act` (`click` / `set_text`), `back`. One JSON object per line, one write per reply.
- Accessibility actions only: no input injection, no coordinate taps.
- The cache is cleared before `find` / `tree` / `act` (Compose returns stale values otherwise; `UiAutomation.clearCache()` exists on newer API levels only — replies say `fresh: false` where it is missing).
- Window roots are read with a 300 ms limit; a window whose app does not answer is reported as `blocked`.
- Logs (logcat tag `StateScopeBridge`) carry counts, times and error kinds only, never screen text.

## Build

Needs an Android SDK (platform `android-35` or newer, build-tools 35.0.0 or newer) and JDK 17+. No Gradle.

```
python -X utf8 android/bridge/build.py
```

The APK is written to `android/bridge/out/statescope-bridge.apk`, signed with a key made on this PC (`out/` is not tracked). Copy it next to the agent as `tools/android/statescope-bridge.apk`, or point `STATESCOPE_BRIDGE_APK` at it.

## Status

Built and run on API 35 and API 33 emulators once (1.63A local check: the protocol checks passed 35/35 and 33/35). 1.63B: the bridge works out the foreground activity from `dumpsys` until the app sends a window event, and `find` falls back to `refresh()` on the hit nodes where `clearCache()` is missing (API 33 and older; the reply says `how`). Name matching ignores case. 1.63B was re-checked (38/38 on both); 1.63D reads a JSON null as missing (`"id": null` hid every `name:` element) — not yet re-checked.

## License

MIT, as the rest of StateScope. The Android SDK used to build it is not bundled.
