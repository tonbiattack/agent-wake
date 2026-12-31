package com.tonbiattack.agentwake

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/**
 * Shared configuration shape with the Windows implementation (docs/spec.md §5).
 * The Android default routes use Android package names; the JSON shape is the same.
 */
data class ListeningConfig(
    val enabled: Boolean = true,
    val device: String = "default",
    val cooldownMs: Int = 3000,
    val confidenceThreshold: Double = 0.65,
    val ambiguityMargin: Double = 0.10,
    val feedbackSound: Boolean = true,
)

data class MicrophoneConfig(
    val frameMs: Int = 20,
    val rmsThreshold: Double = 0.01,
    val speechStartFrames: Int = 3,
    val silenceMs: Int = 300,
    val preRollMs: Int = 200,
    val minSpeechMs: Int = 200,
    val maxSpeechMs: Int = 8000,
    val trailingSilenceMs: Int = 300,
    val releaseDelayMs: Int = 250,
)

data class PhraseConfig(
    val text: String = "",
    val culture: String? = null,
)

data class TargetConfig(
    /** "app" or "url". On Android an app value is a package name or a URI. */
    val type: String = "app",
    val value: String = "",
)

data class VoiceConfig(
    /** auto, dictation, conversation, or launch_only. */
    val mode: String = "auto",
)

data class RouteConfig(
    val id: String = "",
    val culture: String = "ja-JP",
    val phrases: List<PhraseConfig> = emptyList(),
    val target: TargetConfig = TargetConfig(),
    val voice: VoiceConfig = VoiceConfig(),
)

data class BehaviorConfig(
    val startListeningOnStartup: Boolean = true,
    val launchTimeoutSeconds: Int = 15,
    val dotTimeoutSeconds: Int = 10,
    val dotPollMilliseconds: Int = 250,
)

data class AppConfig(
    val version: Int = 1,
    val listening: ListeningConfig = ListeningConfig(),
    val microphone: MicrophoneConfig = MicrophoneConfig(),
    val routes: List<RouteConfig> = emptyList(),
    val behavior: BehaviorConfig = BehaviorConfig(),
)

object KnownAndroidTargets {
    /** ChatGPT Android app package (Dots lives inside it). Must be verified on a real device. */
    const val DotsPackage = "com.openai.chatgpt"

    /** Muse Android app package (verified on OPPO Reno7 A, 2026-12-31: launcher is .main.AuraMainActivity). */
    const val MusePackage = "com.facebook.aura"
}

object ConfigStore {
    const val FileName = "config.json"

    fun configFile(context: Context): File = File(context.filesDir, FileName)

    fun loadOrCreateDefault(context: Context): AppConfig {
        val file = configFile(context)
        if (!file.isFile) {
            val created = createDefault()
            save(file, created)
            return created
        }
        return load(file.readText())
    }

    fun load(json: String): AppConfig = parse(JSONObject(json))

    fun save(file: File, config: AppConfig) {
        file.parentFile?.mkdirs()
        val temporary = File(file.parentFile, file.name + ".tmp")
        temporary.writeText(serialize(config))
        if (!temporary.renameTo(file)) {
            file.delete()
            if (!temporary.renameTo(file)) {
                throw IllegalStateException("設定を保存できません: ${file.absolutePath}")
            }
        }
    }

    fun createDefault(): AppConfig = AppConfig(
        routes = listOf(
            RouteConfig(
                id = "dots",
                culture = "ja-JP",
                phrases = listOf(
                    PhraseConfig("ハロードット"),
                    PhraseConfig("Hey Dot", "en-US"),
                ),
                target = TargetConfig("app", KnownAndroidTargets.DotsPackage),
                voice = VoiceConfig("launch_only"),
            ),
            RouteConfig(
                id = "muse",
                culture = "ja-JP",
                phrases = listOf(
                    PhraseConfig("ハローミューズ"),
                    PhraseConfig("Hey Muse", "en-US"),
                ),
                target = TargetConfig("app", KnownAndroidTargets.MusePackage),
                voice = VoiceConfig("launch_only"),
            ),
        ),
    )

    fun serialize(config: AppConfig): String = toJson(config).toString(2)

    fun parse(root: JSONObject): AppConfig {
        val listening = root.optJSONObject("listening") ?: JSONObject()
        val microphone = root.optJSONObject("microphone") ?: JSONObject()
        val behavior = root.optJSONObject("behavior") ?: JSONObject()
        val routesArray = root.optJSONArray("routes") ?: JSONArray()
        val routes = mutableListOf<RouteConfig>()
        for (index in 0 until routesArray.length()) {
            val item = routesArray.optJSONObject(index) ?: continue
            val phrasesArray = item.optJSONArray("phrases") ?: JSONArray()
            val phrases = mutableListOf<PhraseConfig>()
            for (phraseIndex in 0 until phrasesArray.length()) {
                val phrase = phrasesArray.optJSONObject(phraseIndex) ?: continue
                phrases.add(
                    PhraseConfig(
                        text = phrase.optString("text", ""),
                        culture = phrase.optString("culture", "").ifEmpty { null },
                    ),
                )
            }
            val target = item.optJSONObject("target") ?: JSONObject()
            val voice = item.optJSONObject("voice") ?: JSONObject()
            routes.add(
                RouteConfig(
                    id = item.optString("id", ""),
                    culture = item.optString("culture", "ja-JP"),
                    phrases = phrases,
                    target = TargetConfig(
                        type = target.optString("type", "app"),
                        value = target.optString("value", ""),
                    ),
                    voice = VoiceConfig(voice.optString("mode", "auto")),
                ),
            )
        }
        return AppConfig(
            version = root.optInt("version", 1),
            listening = ListeningConfig(
                enabled = listening.optBoolean("enabled", true),
                device = listening.optString("device", "default"),
                cooldownMs = listening.optInt("cooldownMs", 3000),
                confidenceThreshold = listening.optDouble("confidenceThreshold", 0.65),
                ambiguityMargin = listening.optDouble("ambiguityMargin", 0.10),
                feedbackSound = listening.optBoolean("feedbackSound", true),
            ),
            microphone = MicrophoneConfig(
                frameMs = microphone.optInt("frameMs", 20),
                rmsThreshold = microphone.optDouble("rmsThreshold", 0.01),
                speechStartFrames = microphone.optInt("speechStartFrames", 3),
                silenceMs = microphone.optInt("silenceMs", 300),
                preRollMs = microphone.optInt("preRollMs", 200),
                minSpeechMs = microphone.optInt("minSpeechMs", 200),
                maxSpeechMs = microphone.optInt("maxSpeechMs", 8000),
                trailingSilenceMs = microphone.optInt("trailingSilenceMs", 300),
                releaseDelayMs = microphone.optInt("releaseDelayMs", 250),
            ),
            routes = routes,
            behavior = BehaviorConfig(
                startListeningOnStartup = behavior.optBoolean("startListeningOnStartup", true),
                launchTimeoutSeconds = behavior.optInt("launchTimeoutSeconds", 15),
                dotTimeoutSeconds = behavior.optInt("dotTimeoutSeconds", 10),
                dotPollMilliseconds = behavior.optInt("dotPollMilliseconds", 250),
            ),
        )
    }

    fun toJson(config: AppConfig): JSONObject {
        val root = JSONObject()
        root.put("version", config.version)
        root.put(
            "listening",
            JSONObject()
                .put("enabled", config.listening.enabled)
                .put("device", config.listening.device)
                .put("cooldownMs", config.listening.cooldownMs)
                .put("confidenceThreshold", config.listening.confidenceThreshold)
                .put("ambiguityMargin", config.listening.ambiguityMargin)
                .put("feedbackSound", config.listening.feedbackSound),
        )
        root.put(
            "microphone",
            JSONObject()
                .put("frameMs", config.microphone.frameMs)
                .put("rmsThreshold", config.microphone.rmsThreshold)
                .put("speechStartFrames", config.microphone.speechStartFrames)
                .put("silenceMs", config.microphone.silenceMs)
                .put("preRollMs", config.microphone.preRollMs)
                .put("minSpeechMs", config.microphone.minSpeechMs)
                .put("maxSpeechMs", config.microphone.maxSpeechMs)
                .put("trailingSilenceMs", config.microphone.trailingSilenceMs)
                .put("releaseDelayMs", config.microphone.releaseDelayMs),
        )
        root.put(
            "behavior",
            JSONObject()
                .put("startListeningOnStartup", config.behavior.startListeningOnStartup)
                .put("launchTimeoutSeconds", config.behavior.launchTimeoutSeconds)
                .put("dotTimeoutSeconds", config.behavior.dotTimeoutSeconds)
                .put("dotPollMilliseconds", config.behavior.dotPollMilliseconds),
        )
        val routesArray = JSONArray()
        config.routes.forEach { route ->
            val item = JSONObject()
                .put("id", route.id)
                .put("culture", route.culture)
                .put("target", JSONObject().put("type", route.target.type).put("value", route.target.value))
                .put("voice", JSONObject().put("mode", route.voice.mode))
            val phrases = JSONArray()
            route.phrases.forEach { phrase ->
                val entry = JSONObject().put("text", phrase.text)
                if (!phrase.culture.isNullOrBlank()) {
                    entry.put("culture", phrase.culture)
                }
                phrases.put(entry)
            }
            item.put("phrases", phrases)
            routesArray.put(item)
        }
        root.put("routes", routesArray)
        return root
    }
}

object ConfigValidator {
    private val routeIdPattern = Regex("^[A-Za-z0-9][A-Za-z0-9_-]*$")
    private val culturePattern = Regex("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$")
    private val packageNamePattern = Regex("^[A-Za-z][A-Za-z0-9_]*(\\.[A-Za-z0-9_]+)+$")
    private val uriPattern = Regex("^[A-Za-z][A-Za-z0-9+.-]*://\\S+$")
    private val windowsAumidPattern = Regex("^[A-Za-z0-9][A-Za-z0-9._-]*![A-Za-z0-9][A-Za-z0-9._-]*$")

    fun validate(config: AppConfig): List<String> {
        val errors = mutableListOf<String>()
        if (config.version != 1) {
            errors.add("version: 1 のみ対応しています（現在 ${config.version}）。")
        }
        validateListening(config.listening, errors)
        validateMicrophone(config.microphone, errors)
        validateBehavior(config.behavior, errors)
        validateRoutes(config.routes, errors)
        return errors
    }

    private fun validateListening(listening: ListeningConfig, errors: MutableList<String>) {
        if (listening.device.isBlank()) {
            errors.add("listening.device: default またはマイク番号を指定してください。")
        } else if (!listening.device.equals("default", ignoreCase = true)
            && (listening.device.toIntOrNull() ?: -1) < 0
        ) {
            errors.add("listening.device: default または 0 以上の整数を指定してください。")
        }
        if (listening.cooldownMs !in 0..600_000) {
            errors.add("listening.cooldownMs: 0〜600000 の範囲で指定してください。")
        }
        if (listening.confidenceThreshold.isNaN() || listening.confidenceThreshold !in 0.0..1.0) {
            errors.add("listening.confidenceThreshold: 0〜1 の範囲で指定してください。")
        }
        if (listening.ambiguityMargin.isNaN() || listening.ambiguityMargin !in 0.0..1.0) {
            errors.add("listening.ambiguityMargin: 0〜1 の範囲で指定してください。")
        }
    }

    private fun validateMicrophone(mic: MicrophoneConfig, errors: MutableList<String>) {
        if (mic.frameMs !in 10..50) errors.add("microphone.frameMs: 10〜50 の範囲で指定してください。")
        if (mic.rmsThreshold.isNaN() || mic.rmsThreshold !in 0.0..1.0) {
            errors.add("microphone.rmsThreshold: 0〜1 の範囲で指定してください。")
        }
        if (mic.speechStartFrames !in 1..100) errors.add("microphone.speechStartFrames: 1〜100 の範囲で指定してください。")
        if (mic.silenceMs !in 50..5000) errors.add("microphone.silenceMs: 50〜5000 の範囲で指定してください。")
        if (mic.preRollMs !in 0..2000) errors.add("microphone.preRollMs: 0〜2000 の範囲で指定してください。")
        if (mic.minSpeechMs !in 20..5000) errors.add("microphone.minSpeechMs: 20〜5000 の範囲で指定してください。")
        if (mic.maxSpeechMs !in 1000..30000) errors.add("microphone.maxSpeechMs: 1000〜30000 の範囲で指定してください。")
        if (mic.maxSpeechMs <= mic.minSpeechMs) errors.add("microphone.maxSpeechMs: minSpeechMs より大きい値にしてください。")
        if (mic.trailingSilenceMs !in 0..2000) errors.add("microphone.trailingSilenceMs: 0〜2000 の範囲で指定してください。")
        if (mic.releaseDelayMs !in 0..5000) errors.add("microphone.releaseDelayMs: 0〜5000 の範囲で指定してください。")
    }

    private fun validateBehavior(behavior: BehaviorConfig, errors: MutableList<String>) {
        if (behavior.launchTimeoutSeconds !in 1..120) errors.add("behavior.launchTimeoutSeconds: 1〜120 の範囲で指定してください。")
        if (behavior.dotTimeoutSeconds !in 1..120) errors.add("behavior.dotTimeoutSeconds: 1〜120 の範囲で指定してください。")
        if (behavior.dotPollMilliseconds !in 50..5000) errors.add("behavior.dotPollMilliseconds: 50〜5000 の範囲で指定してください。")
    }

    private fun validateRoutes(routes: List<RouteConfig>, errors: MutableList<String>) {
        if (routes.isEmpty()) {
            errors.add("routes: 1 件以上のルートを定義してください。")
            return
        }
        val seenIds = mutableSetOf<String>()
        val seenPhrases = mutableMapOf<String, String>()
        routes.forEachIndexed { routeIndex, route ->
            val prefix = "routes[$routeIndex]"
            if (route.id.isBlank()) {
                errors.add("$prefix.id: 必須です。")
            } else if (!routeIdPattern.matches(route.id)) {
                errors.add("$prefix.id: 英数字・_・- のみ使えます（先頭は英数字）。")
            } else if (!seenIds.add(route.id.lowercase())) {
                errors.add("$prefix.id: ルート ID '${route.id}' が重複しています。")
            }
            if (!culturePattern.matches(route.culture)) {
                errors.add("$prefix.culture: 有効な言語タグを指定してください（例: ja-JP）。")
            }
            if (route.phrases.isEmpty()) {
                errors.add("$prefix.phrases: 1 件以上のフレーズを指定してください。")
            } else {
                route.phrases.forEachIndexed { phraseIndex, phrase ->
                    val phrasePrefix = "$prefix.phrases[$phraseIndex]"
                    val text = phrase.text.trim()
                    if (text.isEmpty()) {
                        errors.add("$phrasePrefix.text: 必須です。")
                    } else if (text.length > 100) {
                        errors.add("$phrasePrefix.text: 100 文字以内にしてください。")
                    } else {
                        val culture = phrase.culture?.takeIf { it.isNotBlank() } ?: route.culture
                        if (!culturePattern.matches(culture)) {
                            errors.add("$phrasePrefix.culture: 有効な言語タグを指定してください。")
                        }
                        val normalized = RecognitionText.normalize(text)
                        if (normalized.isEmpty()) {
                            errors.add("$phrasePrefix.text: 空白のみのフレーズは使えません。")
                        } else {
                            val owner = seenPhrases.putIfAbsent(normalized, phrasePrefix)
                            if (owner != null) {
                                errors.add("$phrasePrefix.text: フレーズ '$text' は $owner と重複しています。")
                            }
                        }
                    }
                }
            }
            validateTarget(route.target, "$prefix.target", errors)
            if (route.voice.mode !in setOf("auto", "dictation", "conversation", "launch_only")) {
                errors.add("$prefix.voice.mode: auto / dictation / conversation / launch_only のいずれかを指定してください。")
            }
        }
    }

    private fun validateTarget(target: TargetConfig, prefix: String, errors: MutableList<String>) {
        val value = target.value.trim()
        when (target.type) {
            "app" -> {
                if (value.isEmpty()) {
                    errors.add("$prefix.value: 必須です。")
                } else if (windowsAumidPattern.matches(value)) {
                    errors.add("$prefix.value: Windows のアプリ ID は Android では使えません。パッケージ名または URI を指定してください。")
                } else if (!packageNamePattern.matches(value) && !uriPattern.matches(value)) {
                    errors.add("$prefix.value: Android のパッケージ名または URI を指定してください。")
                }
            }

            "url" -> {
                val uri = runCatching { java.net.URI(value) }.getOrNull()
                if (uri == null || (uri.scheme != "http" && uri.scheme != "https") || !uri.userInfo.isNullOrEmpty()) {
                    errors.add("$prefix.value: 認証情報を含まない http(s) URL を指定してください。")
                }
            }

            else -> errors.add("$prefix.type: app または url を指定してください。")
        }
    }
}
