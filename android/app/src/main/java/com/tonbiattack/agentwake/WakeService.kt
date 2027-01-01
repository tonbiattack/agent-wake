package com.tonbiattack.agentwake

import android.Manifest
import android.app.Service
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.media.AudioManager
import android.os.Build
import android.os.IBinder
import android.telephony.TelephonyCallback
import android.telephony.TelephonyManager
import java.time.Instant
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

/**
 * User-started foreground service that listens for configured wake phrases while
 * the app is in use / backgrounded with the persistent notification visible.
 *
 * - Audio is processed locally and never written or uploaded.
 * - The microphone is released before recognition and reacquired afterwards.
 * - Phone calls / audio focus loss release the mic and resume afterwards.
 * - Stop is always available from the notification and the app.
 * - Do not claim hands-free operation from a locked screen.
 */
class WakeService : Service() {
    private val stopRequested = AtomicBoolean(false)
    private val processing = AtomicBoolean(false)
    private val worker = Executors.newSingleThreadExecutor { runnable ->
        Thread(runnable, "wake-worker").apply { isDaemon = true }
    }
    private var engine: AndroidWakeEngine? = null

    @Volatile
    private var config: AppConfig = AppConfig()
    private var capture: AudioCapture? = null
    private val handler = android.os.Handler(android.os.Looper.getMainLooper())
    private var callRegistered = false
    private var telephonyCallback: TelephonyCallback? = null
    private var focusRequested = false
    @Volatile
    private var pausedForCall = false
    @Volatile
    private var pausedAfterLaunch = false
    @Volatile
    private var listening = false
    @Volatile
    private var resumeScheduled = false

    private val audioFocusListener = AudioManager.OnAudioFocusChangeListener { focusChange ->
        if (focusChange == AudioManager.AUDIOFOCUS_LOSS ||
            focusChange == AudioManager.AUDIOFOCUS_LOSS_TRANSIENT ||
            focusChange == AudioManager.AUDIOFOCUS_LOSS_TRANSIENT_CAN_DUCK
        ) {
            handleInterruption("通話・音声アプリにより一時停止しました。")
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        WakeNotifier.ensureChannel(this)
        registerInterruptionListeners()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ServiceControl.ACTION_STOP -> {
                stopSelfFromUser("停止しました。")
                return START_NOT_STICKY
            }

            ServiceControl.ACTION_RESUME -> {
                WakePreferences.setUserStopped(this, false)
                resumeListening(manual = true)
            }

            else -> {
                if (intent != null) WakePreferences.setUserStopped(this, false)
                startListening()
            }
        }
        return START_STICKY
    }

    private fun startListening() {
        if (capture != null || processing.get() || listening) return
        if (pausedAfterLaunch) {
            resumeListening(manual = true)
            return
        }
        if (pausedForCall) {
            resumeAfterCall()
            return
        }
        if (resumeScheduled) return
        config = runCatching { ConfigStore.loadOrCreateDefault(this) }.getOrElse { error ->
            failStart("設定を読み込めません: ${error.message}")
            return
        }
        val errors = ConfigValidator.validate(config)
        if (errors.isNotEmpty()) {
            failStart("設定エラー: " + errors.joinToString(" / "))
            return
        }
        if (!config.listening.enabled) {
            failStart("設定で待機が無効になっています。")
            return
        }
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            failStart("マイク権限がありません。アプリを開いて許可してください。")
            return
        }
        if (!ensureForeground()) {
            return
        }
        val engineInstance = engine ?: AndroidWakeEngine(this).also { engine = it }
        if (!engineInstance.isAvailable) {
            failStart(
                "音声認識モデルがありません: " + engineInstance.missingModelFiles().joinToString(", "),
            )
            return
        }
        stopRequested.set(false)
        pausedAfterLaunch = false
        listening = true
        publish(WakeState.Listening, "待機中")
        worker.execute {
            try {
                engineInstance.prepare()
            } catch (error: Throwable) {
                listening = false
                publish(WakeState.Error, "音声認識エンジンを初期化できません: ${error.message}")
                return@execute
            }
            startCapture()
        }
    }

    private fun resumeListening(manual: Boolean) {
        if (stopRequested.get() || pausedForCall) return
        if (capture != null || processing.get() || listening) return
        pausedAfterLaunch = false
        resumeScheduled = false
        config = runCatching { ConfigStore.loadOrCreateDefault(this) }.getOrElse { error ->
            publish(WakeState.Error, "設定を読み込めません: ${error.message}")
            return
        }
        val errors = ConfigValidator.validate(config)
        if (errors.isNotEmpty()) {
            publish(WakeState.Error, "設定エラー: " + errors.joinToString(" / "))
            return
        }
        if (!config.listening.enabled) {
            publish(WakeState.Stopped, "設定で待機が無効になっています。")
            return
        }
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            publish(WakeState.Error, "マイク権限がありません。アプリを開いて許可してください。")
            return
        }
        if (!ensureForeground()) {
            publish(WakeState.Error, "フォアグラウンドサービスを開始できません。")
            return
        }
        listening = true
        publish(WakeState.Listening, if (manual) "待機を再開しました。" else "待機中")
        worker.execute { startCapture() }
    }

    private fun ensureForeground(): Boolean {
        val status = WakeStatusBus.latest
        val notification = WakeNotifier.statusNotification(this, status, actionable = true)
        return try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                startForeground(
                    WakeNotifier.STATUS_ID,
                    notification,
                    ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE,
                )
            } else {
                startForeground(WakeNotifier.STATUS_ID, notification)
            }
            true
        } catch (error: Throwable) {
            publish(WakeState.Error, "通知を表示できません: ${error.message}")
            WakeNotifier.showStartRequired(
                this,
                "バックグラウンドでは待機を開始できませんでした。Agent Wake を開いて「待機を開始」を押してください。",
            )
            stopSelf()
            false
        }
    }

    /** Publishes a startup error and stops a service that never became foreground. */
    private fun failStart(message: String) {
        publish(WakeState.Error, message)
        stopSelf()
    }

    private fun startCapture() {
        if (stopRequested.get() || capture != null) return
        val newCapture = AudioCapture(this, config.microphone)
        capture = newCapture
        try {
            newCapture.start(
                onPcm = { pcm -> onPcm(pcm) },
                onError = { error -> onCaptureError(error) },
            )
        } catch (error: Throwable) {
            listening = false
            publish(WakeState.Error, "マイクを開始できません: ${error.message}")
            releaseCapture()
            stopForegroundCompat()
            stopSelf()
        }
    }

    private val detector: WakeDetector by lazy {
        WakeDetector(config.microphone).also { detector ->
            detector.onUtteranceReady = { utterance -> onUtteranceReady(utterance) }
        }
    }

    private fun onPcm(pcm: ByteArray) {
        if (stopRequested.get() || !listening) return
        detector.acceptAudio(pcm)
    }

    private fun onUtteranceReady(utterance: UtteranceAudio) {
        if (!processing.compareAndSet(false, true)) return
        listening = false
        releaseCapture()
        android.util.Log.i(
            "AgentWake",
            "utterance durationMs=${utterance.durationMs} speechMs=${utterance.speechMs} endedAt=${utterance.endedAt.toEpochMilli()}",
        )
        publish(WakeState.Recognizing, "発話を認識しています。")
        worker.execute {
            try {
                if (stopRequested.get()) return@execute
                if (config.microphone.releaseDelayMs > 0) {
                    Thread.sleep(config.microphone.releaseDelayMs.toLong())
                }
                val recognitionStartedAt = System.nanoTime()
                val text = engine?.recognizePcm(utterance.pcm) ?: ""
                val recognitionMs = (System.nanoTime() - recognitionStartedAt) / 1_000_000
                android.util.Log.i("AgentWake", "recognized text=$text recognitionMs=$recognitionMs")
                val router = WakeRouter(config.routes)
                val resolution = router.resolveText(
                    text,
                    culture = null,
                    confidenceThreshold = config.listening.confidenceThreshold,
                    ambiguityMargin = config.listening.ambiguityMargin,
                )
                android.util.Log.i(
                    "AgentWake",
                    "resolution route=${resolution.route?.id ?: "-"} ambiguous=${resolution.ambiguous} confidence=${resolution.confidence ?: "-"} candidates=${resolution.candidateRoutes.joinToString(",")}",
                )
                if (resolution.route == null) {
                    val message = if (resolution.ambiguous) {
                        "フレーズが曖昧でした: " + resolution.candidateRoutes.joinToString(", ")
                    } else {
                        "フレーズを認識できませんでした。"
                    }
                    onRecognitionFinished(WakeState.Cooldown, message, null)
                    return@execute
                }
                val route = resolution.route
                publish(WakeState.Launching, "起動しています: ${route.id}", route.id)
                val outcome = TargetLauncher(applicationContext).launch(route)
                if (!outcome.success) {
                    publish(WakeState.Error, outcome.message, route.id)
                    onRecognitionFinished(WakeState.Cooldown, outcome.message, route.id, alreadyPublished = true)
                    return@execute
                }
                // Android may block background activity starts even from a foreground
                // service. Keep a tappable fallback available in the shade.
                WakeNotifier.showOpenTarget(
                    applicationContext,
                    "起動先を開きました。表示されない場合はここをタップしてください。",
                    route.target.value,
                    route.id,
                )
                pausedAfterLaunch = true
                val message = outcome.message + " 待機は一時停止しました。再開は通知またはアプリから行えます。"
                publish(WakeState.Paused, message, route.id)
                onRecognitionFinished(
                    WakeState.Paused,
                    message,
                    route.id,
                    alreadyPublished = true,
                    resumeAfter = false,
                )
            } catch (error: Throwable) {
                publish(WakeState.Error, "エラー: ${error.message}")
                onRecognitionFinished(WakeState.Cooldown, "エラー", null, alreadyPublished = true)
            } finally {
                processing.set(false)
            }
        }
    }

    private fun onRecognitionFinished(
        state: WakeState,
        message: String,
        routeId: String?,
        alreadyPublished: Boolean = false,
        resumeAfter: Boolean = true,
    ) {
        if (!alreadyPublished) publish(state, message, routeId)
        if (!resumeAfter || stopRequested.get() || pausedForCall || pausedAfterLaunch) return
        resumeScheduled = true
        handler.postDelayed({
            resumeScheduled = false
            if (!stopRequested.get() && !pausedForCall && !pausedAfterLaunch) {
                publish(WakeState.Listening, "待機中")
                worker.execute { startCapture() }
            }
        }, config.listening.cooldownMs.toLong())
    }

    private fun handleInterruption(reason: String) {
        pausedForCall = true
        listening = false
        releaseCapture()
        publish(WakeState.Paused, reason + " 通話終了後に再開します。")
    }

    private fun onCaptureError(error: Throwable) {
        listening = false
        publish(WakeState.Error, "マイクエラー: ${error.message}")
        releaseCapture()
        if (stopRequested.get()) return
        handler.postDelayed({
            if (!stopRequested.get() && !pausedForCall && !pausedAfterLaunch) {
                listening = true
                publish(WakeState.Listening, "待機中")
                worker.execute { startCapture() }
            }
        }, 2000)
    }

    private fun releaseCapture() {
        val current = capture
        capture = null
        current?.stop()
    }

    private fun stopSelfFromUser(message: String) {
        WakePreferences.setUserStopped(this, true)
        stopRequested.set(true)
        listening = false
        pausedForCall = false
        pausedAfterLaunch = false
        resumeScheduled = false
        handler.removeCallbacksAndMessages(null)
        releaseCapture()
        publish(WakeState.Stopped, message)
        unregisterInterruptionListeners()
        stopForegroundCompat()
        stopSelf()
    }

    private fun stopForegroundCompat() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.N) {
            stopForeground(STOP_FOREGROUND_REMOVE)
        } else {
            @Suppress("DEPRECATION")
            stopForeground(true)
        }
    }

    private fun publish(state: WakeState, message: String, routeId: String? = null) {
        android.util.Log.i(
            "AgentWake",
            "state=${state.name} route=${routeId ?: "-"} message=$message",
        )
        val status = WakeStatus(state, message, routeId)
        WakeStatusBus.publish(status)
        WakeNotifier.updateStatus(this, status, actionable = true)
    }

    private fun registerInterruptionListeners() {
        val audioManager = getSystemService(AudioManager::class.java)
        audioManager?.requestAudioFocus(
            audioFocusListener,
            AudioManager.STREAM_MUSIC,
            AudioManager.AUDIOFOCUS_GAIN_TRANSIENT_MAY_DUCK,
        )
        focusRequested = true
        val telephony = getSystemService(TelephonyManager::class.java)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && telephony != null) {
            val callback = object : TelephonyCallback(), TelephonyCallback.CallStateListener {
                override fun onCallStateChanged(state: Int) {
                    when (state) {
                        TelephonyManager.CALL_STATE_RINGING,
                        TelephonyManager.CALL_STATE_OFFHOOK,
                        -> handleInterruption("通話中は待機を一時停止しました。")
                        TelephonyManager.CALL_STATE_IDLE -> resumeAfterCall()
                    }
                }
            }
            telephonyCallback = callback
            runCatching { telephony.registerTelephonyCallback(mainExecutor, callback) }
                .onSuccess { callRegistered = true }
        }
    }

    private fun resumeAfterCall() {
        if (!pausedForCall || stopRequested.get()) return
        pausedForCall = false
        if (pausedAfterLaunch) {
            publish(WakeState.Paused, "通話が終了しました。待機の再開は手動で行ってください。")
            return
        }
        listening = true
        publish(WakeState.Listening, "待機を再開しました。")
        worker.execute { startCapture() }
    }

    private fun unregisterInterruptionListeners() {
        val audioManager = getSystemService(AudioManager::class.java)
        if (focusRequested) {
            audioManager?.abandonAudioFocus(audioFocusListener)
            focusRequested = false
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && callRegistered) {
            val telephony = getSystemService(TelephonyManager::class.java)
            val callback = telephonyCallback
            if (telephony != null && callback != null) {
                runCatching { telephony.unregisterTelephonyCallback(callback) }
            }
            callRegistered = false
        }
    }

    override fun onDestroy() {
        stopRequested.set(true)
        handler.removeCallbacksAndMessages(null)
        releaseCapture()
        unregisterInterruptionListeners()
        worker.shutdownNow()
        engine?.close()
        engine = null
        WakeNotifier.cancelStatus(this)
        super.onDestroy()
    }
}

