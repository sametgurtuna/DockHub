buildscript {
    repositories {
        gradlePluginPortal()
        mavenCentral()
        google()
    }
    dependencies {
        // Beside the Kotlin plugin, so the app module's plugins see each other; only where there is an Android SDK.
        if (gradle.extra["android"] == true) classpath("com.android.tools.build:gradle:8.7.3")
    }
}

plugins {
    kotlin("jvm") version "2.0.21" apply false
}
