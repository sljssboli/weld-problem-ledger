plugins {
    id("com.android.application")
    // The Flutter Gradle Plugin must be applied after the Android and Kotlin Gradle plugins.
    id("dev.flutter.flutter-gradle-plugin")
}

// 正式签名：在仓库根目录放 android/key.properties（不入库）或在 CI 中由 secrets 生成。
// 未提供时回退 debug 签名，保证本地/CI 都能直接构建 release APK。
import java.io.FileInputStream
import java.util.Properties

val keystorePropertiesFile = rootProject.file("key.properties")
val keystoreProperties = Properties()
val hasReleaseKeystore = keystorePropertiesFile.exists()
if (hasReleaseKeystore) {
    FileInputStream(keystorePropertiesFile).use { keystoreProperties.load(it) }
}

// storeFile 可相对 mobile/android（rootProject）或 mobile/android/app（本模块）放置，两处都能找到
val releaseKeystoreFile: java.io.File? = if (hasReleaseKeystore) {
    val name = keystoreProperties["storeFile"] as String
    rootProject.file(name).takeIf { it.exists() } ?: file(name)
} else {
    null
}
val useReleaseKeystore = releaseKeystoreFile != null && releaseKeystoreFile.exists()

android {
    namespace = "com.weldledger.problem_ledger_app"
    compileSdk = flutter.compileSdkVersion
    ndkVersion = flutter.ndkVersion

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    defaultConfig {
        applicationId = "com.weldledger.problem_ledger_app"
        // You can update the following values to match your application needs.
        // For more information, see: https://flutter.dev/to/review-gradle-config.
        minSdk = 26
        targetSdk = flutter.targetSdkVersion
        // Uses the version code from pubspec.yaml. When using split APKs, 1000 * ABI_VERSION
        // is added automatically by Flutter. (https://developer.android.com/studio/build/configure-apk-splits#configure-APK-versions)
        // You can force using the value of versionCode by specifying the `-P force-version-code-ignoring-abi=true`
        // flag during build.
        versionCode = flutter.versionCode
        versionName = flutter.versionName
    }

    signingConfigs {
        if (useReleaseKeystore) {
            create("release") {
                keyAlias = keystoreProperties["keyAlias"] as String
                keyPassword = keystoreProperties["keyPassword"] as String
                storeFile = releaseKeystoreFile
                storePassword = keystoreProperties["storePassword"] as String
                // keytool 默认生成 PKCS12；如放的是 JKS 可在 key.properties 里加 storeType=JKS
                storeType = (keystoreProperties["storeType"] as String?) ?: "PKCS12"
            }
        }
    }

    lint {
        // camera_android_camerax 的 lintVital 在 CI 上触发 lint 内部异常（JavaDocParser NoSuchMethodError），
        // 发布构建跳过 lint 检查；单元测试与 Dart analyze 仍然在 CI 中执行。
        checkReleaseBuilds = false
        abortOnError = false
    }

    buildTypes {
        release {
            val releaseSigning = if (useReleaseKeystore) {
                signingConfigs.getByName("release")
            } else {
                signingConfigs.getByName("debug")
            }
            // 强制 v1(JAR)+v2+v3 三种签名同时写入 APK：
            // minSdk 26 时 AGP 默认只写 v2，部分旧设备/国产 ROM 的安装器只认 v1（META-INF/*.RSA|SF），
            // 会提示“安装包没有签名文件”；Android 11+ 又要求 v2 及以上，所以三种都要有。
            releaseSigning.enableV1Signing = true
            releaseSigning.enableV2Signing = true
            releaseSigning.enableV3Signing = true
            signingConfig = releaseSigning
        }
    }
}

kotlin {
    compilerOptions {
        jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17
    }
}

flutter {
    source = "../.."
}
