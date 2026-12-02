import java.util.Properties

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}
android {
    namespace = "com.gadgetcue.macdockcompanion"
    compileSdk = 35
    defaultConfig {
        applicationId = "com.gadgetcue.macdockcompanion"
        minSdk = 26
        targetSdk = 35
        versionCode = 1
        versionName = "1.0"
    }
    signingConfigs {
        create("release") {
            // The key and its password stay on this PC (git-ignored).
            val props = Properties().apply { rootProject.file("keystore/keystore.properties").inputStream().use { load(it) } }
            storeFile = rootProject.file("keystore/macdock-release.jks")
            storePassword = props.getProperty("storePassword")
            keyAlias = "macdock"
            keyPassword = props.getProperty("storePassword")
            enableV1Signing = true
            enableV2Signing = true
            enableV3Signing = true
        }
    }
    buildTypes {
        release { signingConfig = signingConfigs.getByName("release") }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
}
