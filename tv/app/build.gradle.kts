plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

// Version comes from the build script: gradlew assembleRelease -Pvname=1.0.0 -Pvcode=1
val vname = (project.findProperty("vname") as String?) ?: "1.0.0"
val vcode = (project.findProperty("vcode") as String?)?.toInt() ?: 1

android {
    namespace = "com.xtreamlive.tv"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.xtreamlive.tv"
        minSdk = 24
        targetSdk = 35
        versionCode = vcode
        versionName = vname
    }

    // Release key lives outside the project (C:\Android\keys); the build script passes it in.
    signingConfigs {
        create("release") {
            System.getenv("XL_KEYSTORE")?.let {
                storeFile = file(it)
                storePassword = System.getenv("XL_KEYSTORE_PASS")
                keyAlias = "xtreamlive"
                keyPassword = System.getenv("XL_KEYSTORE_PASS")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = if (System.getenv("XL_KEYSTORE") != null) signingConfigs.getByName("release")
                            else signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
    buildFeatures { buildConfig = true }
}

dependencies {
    val media3 = "1.5.1"
    implementation("androidx.media3:media3-exoplayer:$media3")
    implementation("androidx.media3:media3-exoplayer-hls:$media3")
    implementation("androidx.media3:media3-ui:$media3")
    implementation("androidx.recyclerview:recyclerview:1.3.2")
    implementation("androidx.core:core-ktx:1.13.1")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.9.0")
}
