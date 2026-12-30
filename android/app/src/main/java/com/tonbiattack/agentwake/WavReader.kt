package com.tonbiattack.agentwake

import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * Minimal WAV reader used by the on-device "recognize a recorded WAV" test path.
 * Accepts 8/16-bit PCM mono or stereo; resamples to 16 kHz if needed.
 */
object WavReader {
    fun readPcm16k(bytes: ByteArray): ByteArray {
        if (bytes.size < 44 || String(bytes, 0, 4, Charsets.US_ASCII) != "RIFF" ||
            String(bytes, 8, 4, Charsets.US_ASCII) != "WAVE"
        ) {
            throw IllegalArgumentException("WAV ファイルではありません。")
        }
        val buffer = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        var offset = 12
        var audioFormat = 1
        var channels = 1
        var sampleRate = 16000
        var bitsPerSample = 16
        var dataStart = -1
        var dataSize = 0
        while (offset + 8 <= bytes.size) {
            val id = String(bytes, offset, 4, Charsets.US_ASCII)
            val size = buffer.getInt(offset + 4)
            val body = offset + 8
            when (id) {
                "fmt " -> {
                    audioFormat = buffer.getShort(body).toInt() and 0xFFFF
                    channels = buffer.getShort(body + 2).toInt() and 0xFFFF
                    sampleRate = buffer.getInt(body + 4)
                    bitsPerSample = buffer.getShort(body + 14).toInt() and 0xFFFF
                }

                "data" -> {
                    dataStart = body
                    dataSize = minOf(size, bytes.size - body)
                    break
                }
            }
            offset = body + size + (size and 1)
        }
        if (audioFormat != 1) {
            throw IllegalArgumentException("PCM 以外の WAV には対応していません (format=$audioFormat)。")
        }
        if (dataStart < 0 || channels !in 1..2 || bitsPerSample !in setOf(8, 16)) {
            throw IllegalArgumentException("未対応の WAV 形式です。")
        }
        val bytesPerSample = bitsPerSample / 8
        val frameSize = bytesPerSample * channels
        val frameCount = dataSize / frameSize
        val mono = ShortArray(frameCount)
        for (frame in 0 until frameCount) {
            val base = dataStart + frame * frameSize
            var sum = 0
            for (channel in 0 until channels) {
                val position = base + channel * bytesPerSample
                val value = if (bitsPerSample == 16) {
                    buffer.getShort(position).toInt()
                } else {
                    ((bytes[position].toInt() and 0xFF) - 128) shl 8
                }
                sum += value
            }
            mono[frame] = (sum / channels).toShort()
        }
        val targetSampleRate = WakeDetector.SAMPLE_RATE
        val output: ShortArray = if (sampleRate == targetSampleRate) {
            mono
        } else {
            val ratio = targetSampleRate.toDouble() / sampleRate
            val outCount = maxOf(1, (frameCount * ratio).toInt())
            ShortArray(outCount) { index ->
                val source = (index / ratio).toInt().coerceAtMost(frameCount - 1)
                mono[source]
            }
        }
        val pcm = ByteArray(output.size * 2)
        val outBuffer = ByteBuffer.wrap(pcm).order(ByteOrder.LITTLE_ENDIAN)
        for (sample in output) outBuffer.putShort(sample)
        return pcm
    }
}
