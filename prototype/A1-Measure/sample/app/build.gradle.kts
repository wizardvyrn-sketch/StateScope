plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.plugin.compose")
}

android {
    namespace = "dev.statescope.a1"
    compileSdk { version = release(37) { minorApiLevel = 2 } }     // the current androidx libraries need it; targetSdk stays 35 (the emulator image)
    buildToolsVersion = "35.0.0"

    defaultConfig {
        applicationId = "dev.statescope.a1"
        minSdk = 26
        targetSdk = 35
        versionCode = 1
        versionName = "a1"
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            // throw-away debug key only (this is a measurement app, never distributed)
            signingConfig = signingConfigs.getByName("debug")
        }
    }
    buildFeatures {
        compose = true
    }
}

dependencies {
    implementation(platform("androidx.compose:compose-bom:2026.12.00"))
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.compose.material3:material3")
    implementation("androidx.activity:activity-compose:1.13.1")
    implementation("androidx.recyclerview:recyclerview:1.4.0")
}
