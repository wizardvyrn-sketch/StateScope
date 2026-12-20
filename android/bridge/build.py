"""Build the StateScope bridge APK without Gradle (aapt2 + javac + d8 + zipalign + apksigner). Spec 03 section 3.1.6.

Needs an Android SDK (platform android-35 or newer, build-tools 35.0.0 or newer) and a JDK 17+:
    ANDROID_HOME (or ANDROID_SDK_ROOT) and JAVA_HOME
    python -X utf8 android/bridge/build.py [--platform android-35] [--build-tools 35.0.0]
Output: android/bridge/out/statescope-bridge.apk, signed with a key made on this PC (out/bridge.keystore, not tracked).
An emulator that has a bridge signed with another key gets it reinstalled by the agent (adb uninstall + install).
The agent looks for the APK at tools/android/statescope-bridge.apk next to it, or at STATESCOPE_BRIDGE_APK.
"""
import argparse
import os
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
OUT = HERE / "out"
EXE = ".exe" if os.name == "nt" else ""
BAT = ".bat" if os.name == "nt" else ""


def run(*cmd):
    r = subprocess.run([str(c) for c in cmd], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if r.returncode != 0:
        print("FAILED:", Path(str(cmd[0])).name)
        print(r.stdout[-1500:], r.stderr[-1500:])
        sys.exit(1)
    return r.stdout


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--platform", default="android-35")
    ap.add_argument("--build-tools", default="35.0.0")
    a = ap.parse_args()
    sdk_root = os.environ.get("ANDROID_HOME") or os.environ.get("ANDROID_SDK_ROOT")
    if not sdk_root or not os.environ.get("JAVA_HOME"):
        sys.exit("set ANDROID_HOME (or ANDROID_SDK_ROOT) and JAVA_HOME")
    sdk, jdk = Path(sdk_root), Path(os.environ["JAVA_HOME"])
    bt, jar = sdk / "build-tools" / a.build_tools, sdk / "platforms" / a.platform / "android.jar"
    for p in (bt, jar):
        if not p.exists():
            sys.exit(f"missing: {p.relative_to(sdk)} (install it with sdkmanager)")

    w = OUT / "work"
    if w.exists():
        shutil.rmtree(w)
    (w / "classes").mkdir(parents=True)
    (w / "dex").mkdir()
    run(bt / f"aapt2{EXE}", "link", "-o", w / "base.apk", "-I", jar, "--manifest", HERE / "AndroidManifest.xml",
        "--min-sdk-version", "26", "--target-sdk-version", "35", "--version-code", "1", "--version-name", "1")
    srcs = [str(p) for p in (HERE / "src").rglob("*.java")]
    run(jdk / "bin" / f"javac{EXE}", "--release", "17", "-encoding", "UTF-8", "-cp", jar, "-d", w / "classes", *srcs)
    classes = [str(p) for p in (w / "classes").rglob("*.class")]
    run(bt / f"d8{BAT}", "--lib", jar, "--min-api", "26", "--output", w / "dex", *classes)
    with zipfile.ZipFile(w / "base.apk", "a") as z:
        z.write(w / "dex" / "classes.dex", "classes.dex")
    run(bt / f"zipalign{EXE}", "-p", "-f", "4", w / "base.apk", w / "aligned.apk")
    ks = OUT / "bridge.keystore"
    if not ks.exists():
        run(jdk / "bin" / f"keytool{EXE}", "-genkeypair", "-keystore", ks, "-storepass", "android", "-keypass", "android",
            "-alias", "bridge", "-keyalg", "RSA", "-keysize", "2048", "-validity", "3650", "-dname", "CN=StateScope Bridge (local)")
    final = OUT / "statescope-bridge.apk"
    run(bt / f"apksigner{BAT}", "sign", "--ks", ks, "--ks-pass", "pass:android", "--key-pass", "pass:android", "--out", final, w / "aligned.apk")
    print(f"statescope-bridge.apk: {final.stat().st_size / 1024:.1f} KB ({len(classes)} classes)")


if __name__ == "__main__":
    main()
