# source this (Git Bash). The work folder holds the SDK, JDK, Gradle and the AVD; nothing is installed system-wide.
W=${A1_WORK:?set A1_WORK to the work folder that holds sdk/ jdk/ gradle-dist/ avd/}
WW=$(cygpath -w "$W" 2>/dev/null || echo "$W")
export ANDROID_SDK_ROOT="$WW\\sdk" ANDROID_HOME="$WW\\sdk" JAVA_HOME="$WW\\jdk\\jdk-21.0.13.1+2"
export GRADLE_USER_HOME="$WW\\gradle-home" ANDROID_USER_HOME="$WW\\android-home" ANDROID_AVD_HOME="$WW\\avd"
export MSYS_NO_PATHCONV=1
GRADLE="$W/gradle-dist/gradle-9.9.4/bin/gradle.bat"
ADB="$W/sdk/platform-tools/adb.exe"
