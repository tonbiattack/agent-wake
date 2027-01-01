package com.tonbiattack.agentwake

import android.content.Intent
import android.os.Build
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.ByteBuffer
import java.nio.ByteOrder

class AgentWakeConfigTest {
    @Test
    fun `default config is valid and round-trips`() {
        val config = ConfigStore.createDefault()
        assertEquals(0.65, config.listening.confidenceThreshold, 0.0001)
        val errors = ConfigValidator.validate(config)
        assertTrue(errors.joinToString(), errors.isEmpty())
        val roundTrip = ConfigStore.parse(ConfigStore.toJson(config))
        assertEquals(2, roundTrip.routes.size)
        assertEquals("ハロードット", roundTrip.routes[0].phrases[0].text)
        assertEquals("ハローミューズ", roundTrip.routes[1].phrases[0].text)
        assertEquals("com.openai.chatgpt", roundTrip.routes[0].target.value)
        assertEquals("com.facebook.aura", roundTrip.routes[1].target.value)
        assertEquals("launch_only", roundTrip.routes[0].voice.mode)
        assertEquals("launch_only", roundTrip.routes[1].voice.mode)
    }

    @Test
    fun `default config uses fast wake timing`() {
        val config = ConfigStore.createDefault()
        assertEquals(1500, config.listening.cooldownMs)
        assertEquals(2, config.microphone.speechStartFrames)
        assertEquals(150, config.microphone.silenceMs)
        assertEquals(150, config.microphone.minSpeechMs)
        assertEquals(200, config.microphone.trailingSilenceMs)
        assertEquals(50, config.microphone.releaseDelayMs)
    }

    @Test
    fun `config without confidence threshold uses whisper default`() {
        val config = ConfigStore.parse(JSONObject("""{"version":1,"routes":[]}"""))
        assertEquals(0.65, config.listening.confidenceThreshold, 0.0001)
    }

    @Test
    fun `validation rejects windows app id on android`() {
        val config = ConfigStore.createDefault().copy(
            routes = listOf(
                RouteConfig(
                    id = "dots",
                    phrases = listOf(PhraseConfig("ハロードット")),
                    target = TargetConfig("app", "OpenAI.Codex_2p2nqsd0c76g0!App"),
                ),
            ),
        )
        val errors = ConfigValidator.validate(config)
        assertTrue(errors.any { it.contains("Windows のアプリ ID") })
    }

    @Test
    fun `validation rejects duplicate phrases across routes`() {
        val routes = listOf(
            RouteConfig("a", "ja-JP", listOf(PhraseConfig("ハロードット")), TargetConfig("url", "https://example.com")),
            RouteConfig("b", "ja-JP", listOf(PhraseConfig("ハロードット")), TargetConfig("url", "https://example.com")),
        )
        val errors = ConfigValidator.validate(ConfigStore.createDefault().copy(routes = routes))
        assertTrue(errors.any { it.contains("重複") })
    }

    @Test
    fun `router resolves configured phrases and flags ambiguity`() {
        val routes = listOf(
            RouteConfig("a", "ja-JP", listOf(PhraseConfig("ハロードット")), TargetConfig()),
            RouteConfig("b", "ja-JP", listOf(PhraseConfig("ハローミューズ")), TargetConfig()),
        )
        val router = WakeRouter(routes)
        val resolved = router.resolve(
            listOf(PhraseMatch("ハロードット", "ja-JP", 1.0)),
            confidenceThreshold = 0.0,
            ambiguityMargin = 0.10,
        )
        assertEquals("a", resolved.route?.id)
        assertFalse(resolved.ambiguous)

        val ambiguous = router.resolve(
            listOf(
                PhraseMatch("ハロードット", "ja-JP", 0.95),
                PhraseMatch("ハローミューズ", "ja-JP", 0.90),
            ),
            confidenceThreshold = 0.0,
            ambiguityMargin = 0.10,
        )
        assertNull(ambiguous.route)
        assertTrue(ambiguous.ambiguous)
    }

    @Test
    fun `router respects culture and normalization`() {
        val routes = listOf(
            RouteConfig(
                "dots",
                "ja-JP",
                listOf(PhraseConfig("ハロードット"), PhraseConfig("Hey Dot", "en-US")),
                TargetConfig(),
            ),
        )
        val router = WakeRouter(routes)
        val english = router.resolve(
            listOf(PhraseMatch("hey dot", "en-US", 1.0)),
            0.0,
            0.1,
        )
        assertEquals("dots", english.route?.id)
        val wrongCulture = router.resolve(
            listOf(PhraseMatch("hey dot", "ja-JP", 1.0)),
            0.0,
            0.1,
        )
        assertNull(wrongCulture.route)
    }

    @Test
    fun `router matches spaced japanese recognition output`() {
        val routes = listOf(
            RouteConfig("dots", "ja-JP", listOf(PhraseConfig("ハロードット")), TargetConfig()),
            RouteConfig("muse", "ja-JP", listOf(PhraseConfig("ハローミューズ")), TargetConfig()),
        )
        val router = WakeRouter(routes)
        val dots = router.resolve(
            listOf(PhraseMatch("ハ ロ ー ド ッ ト", "ja-JP", 1.0)),
            0.0,
            0.1,
        )
        assertEquals("dots", dots.route?.id)
        val muse = router.resolve(
            listOf(PhraseMatch("ハロー ミューズ", "ja-JP", 1.0)),
            0.0,
            0.1,
        )
        assertEquals("muse", muse.route?.id)
        val english = router.resolve(
            listOf(PhraseMatch("heydot", "en-US", 1.0)),
            0.0,
            0.1,
        )
        assertNull(english.route)
    }

    @Test
    fun `fuzzy router accepts near-miss japanese and rejects greetings`() {
        val routes = listOf(
            RouteConfig("dots", "ja-JP", listOf(PhraseConfig("ハロードット")), TargetConfig()),
            RouteConfig("muse", "ja-JP", listOf(PhraseConfig("ハローミューズ")), TargetConfig()),
        )
        val router = WakeRouter(routes)
        val dots = router.resolveText("ハロウドッド", null, 0.65, 0.1)
        assertEquals("dots", dots.route?.id)
        val dotsWithLongVowel = router.resolveText("ハロウドッドッ", null, 0.65, 0.1)
        assertEquals("dots", dotsWithLongVowel.route?.id)
        val muse = router.resolveText("ハローミューズ", null, 0.65, 0.1)
        assertEquals("muse", muse.route?.id)
        assertNull(router.resolveText("こんにちは.goo", null, 0.65, 0.1).route)
        assertNull(router.resolveText("Hello, Muse.", null, 0.65, 0.1).route)
        assertTrue(RecognitionText.similarity("ハロウドッド", "ハロードット") >= 0.65)
        assertTrue(RecognitionText.similarity("ハロウドッドッ", "ハロードット") >= 0.65)
        assertEquals(0.0, RecognitionText.similarity("Hello, Muse.", "Hey Muse"), 0.0001)
    }

    @Test
    fun `detector emits utterance for loud synthetic speech`() {
        val detector = WakeDetector(MicrophoneConfig(frameMs = 20, rmsThreshold = 0.01))
        var utterance: UtteranceAudio? = null
        detector.onUtteranceReady = { utterance = it }
        val loud = pcmOf(20, 12000)
        val quiet = ByteArray(loud.size)
        repeat(15) { detector.acceptAudio(loud) }
        repeat(20) { detector.acceptAudio(quiet) }
        assertNotNull(utterance)
        assertTrue(utterance!!.speechMs >= 200)
    }

    @Test
    fun `boot completed defers microphone foreground service on android 14 plus`() {
        assertTrue(
            BootStartPolicy.canStartMicrophoneService(Intent.ACTION_BOOT_COMPLETED, Build.VERSION_CODES.TIRAMISU),
        )
        assertFalse(
            BootStartPolicy.canStartMicrophoneService(
                Intent.ACTION_BOOT_COMPLETED,
                Build.VERSION_CODES.UPSIDE_DOWN_CAKE,
            ),
        )
        assertFalse(
            BootStartPolicy.canStartMicrophoneService(Intent.ACTION_BOOT_COMPLETED, 36),
        )
        assertTrue(
            BootStartPolicy.canStartMicrophoneService(Intent.ACTION_MY_PACKAGE_REPLACED, 36),
        )
        assertFalse(BootStartPolicy.canStartMicrophoneService("unknown", 36))
    }

    private fun pcmOf(durationMs: Int, amplitude: Int): ByteArray {
        val samples = durationMs * 16
        val bytes = ByteArray(samples * 2)
        val buffer = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        for (i in 0 until samples) {
            buffer.putShort(amplitude.toShort())
        }
        return bytes
    }
}
