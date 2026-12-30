package com.tonbiattack.agentwake

import android.content.Context
import android.content.res.AssetManager
import com.k2fsa.sherpa.onnx.OfflineModelConfig
import com.k2fsa.sherpa.onnx.OfflineRecognizer
import com.k2fsa.sherpa.onnx.OfflineRecognizerConfig
import com.k2fsa.sherpa.onnx.OfflineWhisperModelConfig
import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * Local speech recognition (sherpa-onnx + Whisper tiny multilingual).
 * Audio never leaves the device.
 *
 * The wake detector already isolates one utterance, so this engine decodes the
 * complete PCM buffer instead of splitting it with a second VAD. This is
 * important for short Japanese wake phrases, which a second VAD can truncate.
 */
class AndroidWakeEngine(context: Context) {
    private val appContext = context.applicationContext
    private var recognizer: OfflineRecognizer? = null

    /** Returns the names of required model assets that are missing. */
    fun missingModelFiles(): List<String> =
        MODEL_FILES.filterNot { appContext.assets.hasAsset(it) }

    val isAvailable: Boolean
        get() = missingModelFiles().isEmpty()

    fun prepare() {
        if (recognizer != null) return
        val assets = appContext.assets
        val missing = missingModelFiles()
        if (missing.isNotEmpty()) {
            throw IllegalStateException(
                "音声認識モデルがありません: ${missing.joinToString(", ")}。" +
                    "README の手順でモデルを assets/models に配置してください。",
            )
        }
        close()
        val recognizerConfig = OfflineRecognizerConfig().apply {
            modelConfig = OfflineModelConfig().apply {
                whisper = OfflineWhisperModelConfig().apply {
                    encoder = "models/tiny-encoder.int8.onnx"
                    decoder = "models/tiny-decoder.int8.onnx"
                    language = ""
                    task = "transcribe"
                }
                tokens = "models/tiny-tokens.txt"
                modelType = "whisper"
                numThreads = 2
                provider = "cpu"
            }
        }
        recognizer = OfflineRecognizer(assets, recognizerConfig)
    }

    /** Recognizes one utterance (16 kHz, 16-bit, mono PCM). */
    fun recognizePcm(pcm: ByteArray): String = decode(pcmToFloat(pcm)).trim()

    fun decode(samples: FloatArray): String {
        val localRecognizer = recognizer ?: throw IllegalStateException("recognizer is not ready")
        val stream = localRecognizer.createStream()
        try {
            stream.acceptWaveform(samples, 16000)
            localRecognizer.decode(stream)
            return localRecognizer.getResult(stream).text
        } finally {
            stream.release()
        }
    }

    fun close() {
        try {
            recognizer?.release()
        } catch (_: Throwable) {
        }
        recognizer = null
    }

    private fun AssetManager.hasAsset(path: String): Boolean =
        runCatching { open(path).use { true } }.getOrDefault(false)

    companion object {
        val MODEL_FILES = listOf(
            "models/tiny-encoder.int8.onnx",
            "models/tiny-decoder.int8.onnx",
            "models/tiny-tokens.txt",
        )

        fun pcmToFloat(pcm: ByteArray): FloatArray {
            val buffer = ByteBuffer.wrap(pcm).order(ByteOrder.LITTLE_ENDIAN)
            val count = pcm.size / 2
            val samples = FloatArray(count)
            for (index in 0 until count) {
                samples[index] = buffer.short / 32768.0f
            }
            return samples
        }
    }
}
