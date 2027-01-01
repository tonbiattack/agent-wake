import java.io.File
import java.net.URI
import java.security.MessageDigest
import java.util.Properties
import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

/**
 * sherpa-onnx 公式 AAR（VAD + オフライン認識 + ONNX Runtime）。
 * リポジトリに 58 MB のバイナリを入れないため、無ければ公式 GitHub Releases から取得する。
 * SHA-256 は公式リリース v2.0.4 のアセットで確認済み。
 */
val sherpaVersion = "2.0.4"
val sherpaAar = layout.projectDirectory.file("libs/sherpa-onnx-$sherpaVersion.aar")
val sherpaSha256 = "1A0408DD0B315E20C2F7A340476C56E5581E923F44E0DC38E9F7750640905EFC"

/**
 * Whisper tiny multilingual (MIT) is converted to sherpa-onnx by the upstream
 * project. Keep the 100+ MB model out of git and fetch it for local/CI builds.
 */
val whisperArchiveName = "sherpa-onnx-whisper-tiny.tar.bz2"
val whisperUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/$whisperArchiveName"
val whisperSha256 = "C46116994E539AA165266D96B325252728429C12535EB9D8B6A2B10F129E66B1"
val whisperModelFiles = listOf("tiny-encoder.int8.onnx", "tiny-decoder.int8.onnx", "tiny-tokens.txt")
val whisperModelsDir = layout.projectDirectory.dir("src/main/assets/models")
val whisperArchive = layout.buildDirectory.file("downloads/$whisperArchiveName")
val downloadWhisperModels by tasks.registering {
    description = "Download and extract the Whisper tiny multilingual model assets."
    group = "build setup"
    outputs.dir(whisperModelsDir)
    doLast {
        val modelsDir = whisperModelsDir.asFile
        if (whisperModelFiles.all { File(modelsDir, it).isFile }) return@doLast
        val archive = whisperArchive.get().asFile
        archive.parentFile.mkdirs()
        val current = if (archive.isFile) {
            MessageDigest.getInstance("SHA-256").digest(archive.readBytes())
                .joinToString("") { "%02X".format(it) }
        } else {
            ""
        }
        if (current != whisperSha256) {
            logger.lifecycle("Downloading $whisperUrl")
            URI(whisperUrl).toURL().openStream().use { input ->
                archive.outputStream().use { output -> input.copyTo(output) }
            }
            val actual = MessageDigest.getInstance("SHA-256").digest(archive.readBytes())
                .joinToString("") { "%02X".format(it) }
            if (actual != whisperSha256) {
                archive.delete()
                throw GradleException("Whisper model checksum mismatch: $actual")
            }
        }
        val extractDir = File(archive.parentFile, "whisper-extract")
        extractDir.deleteRecursively()
        extractDir.mkdirs()
        val tar = ProcessBuilder("tar", "-xjf", archive.absolutePath, "-C", extractDir.absolutePath)
            .inheritIO()
            .start()
        val code = tar.waitFor()
        if (code != 0) {
            extractDir.deleteRecursively()
            throw GradleException("Could not extract $whisperArchiveName (tar exit $code)")
        }
        val source = File(extractDir, "sherpa-onnx-whisper-tiny")
        modelsDir.mkdirs()
        whisperModelFiles.forEach { name ->
            val from = File(source, name)
            if (!from.isFile) throw GradleException("Model file missing in archive: $name")
            from.copyTo(File(modelsDir, name), overwrite = true)
        }
        extractDir.deleteRecursively()
    }
}

tasks.named("preBuild") { dependsOn(downloadWhisperModels) }

val downloadSherpaAar by tasks.registering {
    description = "Download the official sherpa-onnx AAR into app/libs if it is missing or stale."
    group = "build setup"
    outputs.file(sherpaAar)
    doLast {
        val file = sherpaAar.asFile
        if (file.isFile) {
            val actual = MessageDigest.getInstance("SHA-256")
                .digest(file.readBytes())
                .joinToString("") { "%02X".format(it) }
            if (actual == sherpaSha256) {
                return@doLast
            }
            logger.lifecycle("sherpa-onnx AAR checksum mismatch; re-downloading")
        }
        file.parentFile.mkdirs()
        val temp = File(file.parentFile, file.name + ".download")
        val url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/v$sherpaVersion/sherpa-onnx-$sherpaVersion.aar"
        logger.lifecycle("Downloading $url")
        URI(url).toURL().openStream().use { input ->
            temp.outputStream().use { output -> input.copyTo(output) }
        }
        val actual = MessageDigest.getInstance("SHA-256")
            .digest(temp.readBytes())
            .joinToString("") { "%02X".format(it) }
        if (actual != sherpaSha256) {
            temp.delete()
            throw GradleException("sherpa-onnx AAR checksum mismatch: $actual")
        }
        temp.renameTo(file)
    }
}

dependencies {
    implementation("org.jetbrains.kotlin:kotlin-stdlib:2.2.20")
    implementation(files(sherpaAar).builtBy(downloadSherpaAar))
    testImplementation("junit:junit:4.13.2")
    // Android の org.json は unit test の android.jar では実装されないため、JVM テスト用に差し替える。
    testImplementation("org.json:json:20240303")
}

val keystorePropertiesFile = File(System.getProperty("user.home"), ".agent-wake/keystore.properties")
val keystoreProperties = Properties().apply {
    if (keystorePropertiesFile.isFile) {
        keystorePropertiesFile.inputStream().use { load(it) }
    }
}
val agentWakeAbi = providers.gradleProperty("agentWakeAbi").orNull

android {
    namespace = "com.tonbiattack.agentwake"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.tonbiattack.agentwake"
        minSdk = 26
        targetSdk = 36
        versionCode = 2
        versionName = "0.2.0"
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        ndk {
            // 実機（arm64-v8a）とエミュレータ（x86_64）。release は -PagentWakeAbi=arm64-v8a で軽量化できる。
            abiFilters += (agentWakeAbi?.let { listOf(it) } ?: listOf("arm64-v8a", "x86_64"))
        }
    }

    signingConfigs {
        if (keystorePropertiesFile.isFile) {
            create("release") {
                storeFile = file(keystoreProperties.getProperty("storeFile"))
                storePassword = keystoreProperties.getProperty("storePassword")
                keyAlias = keystoreProperties.getProperty("keyAlias")
                keyPassword = keystoreProperties.getProperty("keyPassword")
            }
        }
    }

    buildFeatures {
        buildConfig = true
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.findByName("release")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlin {
        compilerOptions {
            jvmTarget.set(JvmTarget.JVM_17)
        }
    }

    packaging {
        resources {
            excludes += "/META-INF/{AL2.0,LGPL2.1}"
        }
    }

    testOptions {
        unitTests.isReturnDefaultValues = true
    }
}
