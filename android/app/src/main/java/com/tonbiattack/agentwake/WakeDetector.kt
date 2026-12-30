package com.tonbiattack.agentwake

import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.time.Instant
import kotlin.math.max
import kotlin.math.roundToInt
import kotlin.math.sqrt

data class UtteranceAudio(
    val pcm: ByteArray,
    val durationMs: Long,
    val startedAt: Instant,
    val endedAt: Instant,
    val speechMs: Long,
)

/**
 * Energy-based voice activity detector for 16 kHz, 16-bit, mono PCM.
 * Direct port of AgentWake.Core.Wake.WakeDetector.
 */
class WakeDetector(private val config: MicrophoneConfig) {
    private val frameBytes = (BYTES_PER_SECOND * (config.frameMs / 1000.0)).roundToInt()
    private val preRoll = ArrayDeque<ByteArray>()
    private val carry = ByteArray(frameBytes)
    private var carryLength = 0
    private var utteranceFrames: MutableList<ByteArray>? = null
    private var consecutiveLoudFrames = 0
    private var silenceFrames = 0
    private var loudFrames = 0
    private var consecutiveQuietFrames = 0
    private var startedAt: Instant = Instant.EPOCH
    private var ignoreUntilSilence = false

    var onSpeechStarted: (() -> Unit)? = null
    var onUtteranceReady: ((UtteranceAudio) -> Unit)? = null

    val isInSpeech: Boolean get() = utteranceFrames != null

    fun reset() {
        preRoll.clear()
        utteranceFrames = null
        carryLength = 0
        consecutiveLoudFrames = 0
        silenceFrames = 0
        loudFrames = 0
        consecutiveQuietFrames = 0
        ignoreUntilSilence = false
    }

    fun acceptAudio(pcm: ByteArray, offsetInput: Int = 0, lengthInput: Int = pcm.size - offsetInput) {
        var offset = offsetInput
        val end = offsetInput + lengthInput
        if (carryLength > 0) {
            val take = minOf(frameBytes - carryLength, end - offset)
            System.arraycopy(pcm, offset, carry, carryLength, take)
            carryLength += take
            offset += take
            if (carryLength == frameBytes) {
                processFrame(carry.copyOf())
                carryLength = 0
            }
        }
        while (end - offset >= frameBytes) {
            processFrame(pcm.copyOfRange(offset, offset + frameBytes))
            offset += frameBytes
        }
        if (offset < end) {
            System.arraycopy(pcm, offset, carry, 0, end - offset)
            carryLength = end - offset
        }
    }

    private fun processFrame(frame: ByteArray) {
        val now = Instant.now()
        val current = utteranceFrames
        if (current == null) {
            if (ignoreUntilSilence) {
                if (isLoud(frame)) {
                    consecutiveQuietFrames = 0
                } else {
                    consecutiveQuietFrames++
                    if (consecutiveQuietFrames * config.frameMs >= config.silenceMs) {
                        ignoreUntilSilence = false
                        consecutiveQuietFrames = 0
                    }
                }
                return
            }

            addToPreRoll(frame)
            consecutiveLoudFrames = if (isLoud(frame)) consecutiveLoudFrames + 1 else 0
            if (consecutiveLoudFrames < config.speechStartFrames) return

            val frames = mutableListOf<ByteArray>()
            frames.addAll(preRoll)
            utteranceFrames = frames
            startedAt = now.minusMillis(preRoll.size.toLong() * config.frameMs)
            preRoll.clear()
            silenceFrames = 0
            loudFrames = consecutiveLoudFrames
            consecutiveLoudFrames = 0
            onSpeechStarted?.invoke()
        } else {
            current.add(frame)
            if (isLoud(frame)) {
                loudFrames++
                silenceFrames = 0
            } else {
                silenceFrames++
            }
            val totalMs = current.size.toLong() * config.frameMs
            val shouldFinishOnSilence = silenceFrames.toLong() * config.frameMs >= config.silenceMs
            if (shouldFinishOnSilence || totalMs >= config.maxSpeechMs) {
                val speechEndedAt = if (shouldFinishOnSilence) {
                    now.minusMillis(silenceFrames.toLong() * config.frameMs)
                } else {
                    now
                }
                finishUtterance(speechEndedAt, forceStopped = !shouldFinishOnSilence)
            }
        }
    }

    private fun finishUtterance(endedAt: Instant, forceStopped: Boolean) {
        val frames = utteranceFrames ?: return
        utteranceFrames = null
        val speechMs = loudFrames.toLong() * config.frameMs
        silenceFrames = 0
        loudFrames = 0
        if (forceStopped) {
            ignoreUntilSilence = true
            consecutiveQuietFrames = 0
        }
        if (speechMs < config.minSpeechMs) return

        val trailingFrames = (config.trailingSilenceMs / config.frameMs).toInt()
        val pcm = ByteArray((frames.size + trailingFrames) * frameBytes)
        var out = 0
        for (frame in frames) {
            System.arraycopy(frame, 0, pcm, out, frame.size)
            out += frame.size
        }
        val durationMs = (frames.size + trailingFrames).toLong() * config.frameMs
        onUtteranceReady?.invoke(UtteranceAudio(pcm, durationMs, startedAt, endedAt, speechMs))
    }

    private fun addToPreRoll(frame: ByteArray) {
        preRoll.addLast(frame)
        val maxFrames = max(1, config.preRollMs / config.frameMs)
        while (preRoll.size > maxFrames) preRoll.removeFirst()
    }

    private fun isLoud(frame: ByteArray): Boolean {
        if (frame.size < 2) return false
        val buffer = ByteBuffer.wrap(frame).order(ByteOrder.LITTLE_ENDIAN)
        val samples = frame.size / 2
        var sumSquares = 0.0
        for (i in 0 until samples) {
            val value = buffer.short / 32768.0
            sumSquares += value * value
        }
        val rms = sqrt(sumSquares / samples)
        return rms >= config.rmsThreshold
    }

    companion object {
        const val SAMPLE_RATE = 16000
        const val BYTES_PER_SAMPLE = 2
        const val BYTES_PER_SECOND = SAMPLE_RATE * BYTES_PER_SAMPLE
    }
}
