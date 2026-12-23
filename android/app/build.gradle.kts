import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    id("com.android.application")
    kotlin("android")
}

android {
    namespace = "dev.dockhub.phone"
    compileSdk = 35

    defaultConfig {
        applicationId = "dev.dockhub.phone"
        minSdk = 26
        targetSdk = 35
        // The version is DockHub's (src/v2/Directory.Build.props); 2.1.3 is code 20103.
        val version = Regex("<Version>([0-9.]+)</Version>").find(rootDir.resolve("../src/v2/Directory.Build.props").readText())!!.groupValues[1]
        val (major, minor, patch) = version.split(".").map(String::toInt)
        versionCode = major * 10000 + minor * 100 + patch
        versionName = version
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    // The release key comes from the release workflow (android/README.md); without it only debug builds are signed.
    val keystore = System.getenv("ANDROID_KEYSTORE_FILE")
    signingConfigs {
        if (keystore != null) create("release") {
            storeFile = file(keystore)
            storePassword = System.getenv("ANDROID_KEYSTORE_PASSWORD")
            keyAlias = "dockhub"
            keyPassword = System.getenv("ANDROID_KEYSTORE_PASSWORD")
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            if (keystore != null) signingConfig = signingConfigs.getByName("release")
        }
    }

    packaging {
        resources.excludes += "META-INF/*.kotlin_module"
    }
}

kotlin {
    compilerOptions { jvmTarget.set(JvmTarget.JVM_17) }
}

dependencies {
    implementation(project(":protocol"))
}
