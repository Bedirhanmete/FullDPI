plugins {
    id("com.android.application")
}

android {
    namespace = "com.fulldpi.mobile"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.fulldpi.mobile"
        minSdk = 29
        targetSdk = 36
        versionCode = 2
        versionName = "0.2"
    }

    buildTypes {
        release {
            isMinifyEnabled = false
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

dependencies {
    testImplementation("junit:junit:4.13.2")
}
