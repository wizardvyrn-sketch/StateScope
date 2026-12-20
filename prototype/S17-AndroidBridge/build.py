"""S-17: build the bridge APK and the sample APK without Gradle (aapt2 + javac + d8 + zipalign + apksigner).

Needs ANDROID_SDK_ROOT (platform android-35, build-tools 35.0.0) and JAVA_HOME (JDK 17+).
Output: <here>/out/bridge.apk, <here>/out/sample.apk (debug-signed with a throw-away key in out/).
    python -X utf8 build.py
"""
import os
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
OUT = HERE / "out"
SDK = Path(os.environ["ANDROID_SDK_ROOT"])
JDK = Path(os.environ["JAVA_HOME"])
BT = SDK / "build-tools" / "35.0.0"
JAR = SDK / "platforms" / "android-35" / "android.jar"
EXE = ".exe" if os.name == "nt" else ""
BAT = ".bat" if os.name == "nt" else ""


def run(*cmd, cwd=None):
    r = subprocess.run([str(c) for c in cmd], cwd=cwd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if r.returncode != 0:
        print("FAILED:", " ".join(str(c) for c in cmd)[:200])
        print(r.stdout[-1500:], r.stderr[-1500:])
        sys.exit(1)
    return r.stdout


def build(name, src_root, has_res):
    w = OUT / name
    if w.exists():
        shutil.rmtree(w)
    (w / "classes").mkdir(parents=True)
    (w / "gen").mkdir()
    link = [BT / f"aapt2{EXE}", "link", "-o", w / "base.apk", "-I", JAR, "--manifest", src_root / "AndroidManifest.xml",
            "--java", w / "gen", "--min-sdk-version", "26", "--target-sdk-version", "35"]
    if has_res:
        run(BT / f"aapt2{EXE}", "compile", "--dir", src_root / "res", "-o", w / "res.zip")
        link += [w / "res.zip"]     # positional input (not -R: -R is an overlay and refuses new ids)
    run(*link)
    srcs = [str(p) for p in list((src_root / "src").rglob("*.java")) + list((w / "gen").rglob("*.java"))]
    run(JDK / "bin" / f"javac{EXE}", "--release", "17", "-encoding", "UTF-8", "-cp", JAR, "-d", w / "classes", *srcs)
    classes = [str(p) for p in (w / "classes").rglob("*.class")]
    (w / "dex").mkdir()
    run(BT / f"d8{BAT}", "--lib", JAR, "--min-api", "26", "--output", w / "dex", *classes)
    # add classes.dex to the linked apk
    with zipfile.ZipFile(w / "base.apk", "a") as z:
        z.write(w / "dex" / "classes.dex", "classes.dex")
    run(BT / f"zipalign{EXE}", "-p", "-f", "4", w / "base.apk", w / "aligned.apk")
    ks = OUT / "debug.keystore"
    if not ks.exists():
        run(JDK / "bin" / f"keytool{EXE}", "-genkeypair", "-keystore", ks, "-storepass", "android", "-keypass", "android",
            "-alias", "s17", "-keyalg", "RSA", "-keysize", "2048", "-validity", "3650", "-dname", "CN=S17 throwaway")
    final = OUT / f"{name}.apk"
    run(BT / f"apksigner{BAT}", "sign", "--ks", ks, "--ks-pass", "pass:android", "--key-pass", "pass:android", "--out", final, w / "aligned.apk")
    print(f"{name}.apk: {final.stat().st_size/1024:.1f} KB, classes {len(classes)}, java files {len(srcs)}")


if __name__ == "__main__":
    OUT.mkdir(exist_ok=True)
    build("bridge", HERE / "bridge", has_res=False)
    build("sample", HERE / "sample", has_res=True)
