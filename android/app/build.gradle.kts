plugins {
    id("com.android.application")
}

android {
    namespace = "com.kiwafish.app"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.aistudio.kiwafish.kfwsh"
        minSdk = 26
        targetSdk = 36
        versionCode = 1
        versionName = "0.1.0-stage1"
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        buildConfig = true
    }
}
