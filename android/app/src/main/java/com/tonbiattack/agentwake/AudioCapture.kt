package com.tonbiattack.agentwake

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.max

/**
 * 16 kHz / mono / 16-bit PCM capture from the microphone.
 * The audio stays in memory only long enough to feed the detector and recognizer.
 */
class AudioCapture(private val context: Context, private val micConfig: MicrophoneConfig) {
    private var record: AudioRecord? = null
    private var thread: Thread? = null
    @Volatile
    private var running = false

    fun start(onPcm: (ByteArray) -> Unit, onError: (Throwable) -> Unit) {
        if (context.checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            throw SecurityException("マイク権限がありません。")
        }
        val minBuffer = AudioRecord.getMinBufferSize(
            SAMPLE_RATE,
            AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_16BIT,
        )
        if (minBuffer <= 0) {
            throw IllegalStateException("この端末では 16 kHz の録音を開始できません。")
        }
        val frameSamples = max(160, SAMPLE_RATE * micConfig.frameMs / 1000)
        val bufferBytes = max(minBuffer, frameSamples * 2 * 4)
        val recorder = AudioRecord(
            MediaRecorder.AudioSource.VOICE_RECOGNITION,
            SAMPLE_RATE,
            AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_16BIT,
            bufferBytes,
        )
        if (recorder.state != AudioRecord.STATE_INITIALIZED) {
            recorder.release()
            throw IllegalStateException("マイクを初期化できません。別のアプリが使用中の可能性があります。")
        }
        record = recorder
        running = true
        try {
            recorder.startRecording()
        } catch (exception: Throwable) {
            running = false
            record = null
            recorder.release()
            throw exception
        }
        thread = Thread({ readLoop(recorder, frameSamples, onPcm, onError) }, "wake-audio").apply {
            isDaemon = true
            start()
        }
    }

    private fun readLoop(
        recorder: AudioRecord,
        frameSamples: Int,
        onPcm: (ByteArray) -> Unit,
        onError: (Throwable) -> Unit,
    ) {
        val samples = ShortArray(frameSamples)
        val bytes = ByteArray(frameSamples * 2)
        try {
            while (running && record === recorder) {
                val read = recorder.read(samples, 0, samples.size)
                if (read < 0) {
                    if (running) onError(IllegalStateException("マイクの読み取りに失敗しました ($read)。"))
                    return
                }
                if (read == 0) continue
                val buffer = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
                for (index in 0 until read) {
                    buffer.putShort(samples[index])
                }
                onPcm(bytes.copyOf(read * 2))
            }
        } catch (exception: Throwable) {
            if (running) onError(exception)
        }
    }

    fun stop() {
        running = false
        val current = record
        record = null
        if (current != null) {
            try {
                current.stop()
            } catch (_: Throwable) {
                // The endpoint may already be gone; release still runs.
            }
            try {
                current.release()
            } catch (_: Throwable) {
                // Nothing else to release.
            }
        }
        try {
            val currentThread = thread
            if (currentThread != null && currentThread !== Thread.currentThread()) {
                currentThread.join(1000)
            }
        } catch (_: InterruptedException) {
            Thread.currentThread().interrupt()
        }
        thread = null
    }

    companion object {
        const val SAMPLE_RATE = 16000
    }
}
