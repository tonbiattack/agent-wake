package com.tonbiattack.agentwake

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings
import android.text.InputType
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import java.io.File

/**
 * Main screen: current state, start/stop, microphone permission, settings JSON editor
 * with validation + safe save, and an on-device WAV recognition check.
 */
class MainActivity : Activity() {
    private lateinit var stateText: TextView
    private lateinit var configText: EditText
    private lateinit var messageText: TextView
    private val statusListener: (WakeStatus) -> Unit = { status ->
        runOnUiThread { renderStatus(status) }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(buildUi())
        WakeStatusBus.register(statusListener)
        ensureNotificationPermission()
        val loaded = runCatching { ConfigStore.loadOrCreateDefault(this) }.getOrElse {
            Toast.makeText(this, "設定を読み込めません: ${it.message}", Toast.LENGTH_LONG).show()
            AppConfig()
        }
        configText.setText(ConfigStore.serialize(loaded))
        autoStartIfConfigured(loaded)
        intent?.getStringExtra(EXTRA_DEBUG_WAV)?.takeIf { it.isNotBlank() }?.let { path ->
            // Developer/testing hook: adb shell am start -n .../.MainActivity --es debug_wav /sdcard/Download/x.wav
            decodeWavFile(path)
        }
        intent?.getStringExtra(EXTRA_DEBUG_ROUTE)?.takeIf { it.isNotBlank() }?.let { routeId ->
            debugLaunchRoute(routeId)
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        intent.getStringExtra(EXTRA_DEBUG_WAV)?.takeIf { it.isNotBlank() }?.let { path ->
            decodeWavFile(path)
        }
        intent.getStringExtra(EXTRA_DEBUG_ROUTE)?.takeIf { it.isNotBlank() }?.let { routeId ->
            debugLaunchRoute(routeId)
        }
    }

    private fun debugLaunchRoute(routeId: String) {
        Thread {
            val message = try {
                val config = ConfigStore.loadOrCreateDefault(applicationContext)
                val route = config.routes.firstOrNull { it.id == routeId }
                if (route == null) {
                    "route が見つかりません: $routeId"
                } else {
                    val outcome = TargetLauncher(applicationContext).launch(route)
                    "success=${outcome.success} voiceStarted=${outcome.voiceStarted} message=${outcome.message}"
                }
            } catch (exception: Throwable) {
                "起動テストのエラー: ${exception.message}"
            }
            android.util.Log.i("AgentWakeDebug", "route=$routeId $message")
        }.start()
    }

    private fun decodeWavFile(path: String) {
        val file = if (path.startsWith("/")) File(path) else File(filesDir, path)
        if (!file.isFile) {
            showMessage("WAV が見つかりません: $path")
            return
        }
        showMessage("認識中...")
        Thread {
            val startedAt = System.nanoTime()
            val message = try {
                val pcm = WavReader.readPcm16k(file.readBytes())
                val config = ConfigStore.loadOrCreateDefault(applicationContext)
                val text = recognizeLikeService(pcm, config)
                val route = matchRoute(text, config)
                if (route != null) {
                    "認識結果: $text / route: ${route.id}"
                } else {
                    "認識結果: $text / route: (なし)"
                }
            } catch (exception: Throwable) {
                "認識エラー: ${exception.message}"
            }
            val elapsedMs = (System.nanoTime() - startedAt) / 1_000_000
            val result = "$message / ${elapsedMs}ms"
            android.util.Log.i("AgentWakeDebug", "wav=$path $result")
            runOnUiThread { showMessage(result) }
        }.start()
    }

    /**
     * Mirrors the service path (energy VAD -> local recognizer) so the developer
     * WAV hook exercises detection and not only the recognizer.
     */
    private fun recognizeLikeService(pcm: ByteArray, config: AppConfig): String {
        val detector = WakeDetector(config.microphone)
        var utterance: UtteranceAudio? = null
        detector.onUtteranceReady = { utterance = it }
        val frameBytes = (16000 * config.microphone.frameMs / 1000) * 2
        val padded = pcm + ByteArray(16000 * 2 * 2) // 2 s of trailing silence
        var offset = 0
        while (offset < padded.size) {
            val length = minOf(frameBytes, padded.size - offset)
            detector.acceptAudio(padded, offset, length)
            offset += length
        }
        val engine = AndroidWakeEngine(applicationContext)
        try {
            engine.prepare()
            val audio = utterance
            return if (audio != null) engine.recognizePcm(audio.pcm) else engine.recognizePcm(pcm)
        } finally {
            engine.close()
        }
    }

    private fun matchRoute(text: String, config: AppConfig): RouteConfig? {
        val resolution = WakeRouter(config.routes).resolveText(
            text,
            culture = null,
            confidenceThreshold = config.listening.confidenceThreshold,
            ambiguityMargin = config.listening.ambiguityMargin,
        )
        return resolution.route
    }

    private fun buildUi(): ScrollView {
        val padding = (resources.displayMetrics.density * 16).toInt()
        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(padding, padding, padding, padding)
        }
        val title = TextView(this).apply {
            text = "Agent Wake"
            textSize = 26f
        }
        stateText = TextView(this).apply {
            textSize = 18f
            setPadding(0, padding / 2, 0, padding / 2)
        }
        val startButton = Button(this).apply {
            text = "待機を開始"
            setOnClickListener { startWakeService() }
        }
        val stopButton = Button(this).apply {
            text = "停止"
            setOnClickListener {
                startService(Intent(this@MainActivity, WakeService::class.java).apply {
                    action = ServiceControl.ACTION_STOP
                })
            }
        }
        val permissionButton = Button(this).apply {
            text = "マイク権限を確認"
            setOnClickListener { ensureMicrophonePermission() }
        }
        val batteryButton = Button(this).apply {
            text = "常駐設定（電池最適化）"
            setOnClickListener { requestBatteryOptimizationExemption() }
        }
        val appSettingsButton = Button(this).apply {
            text = "アプリ設定を開く"
            setOnClickListener { openAppSettings() }
        }
        val routesLabel = TextView(this).apply {
            text = "設定 (config.json)"
            textSize = 18f
            setPadding(0, padding, 0, padding / 4)
        }
        configText = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE
            setTextIsSelectable(true)
            minLines = 12
            textSize = 12f
        }
        val validateButton = Button(this).apply {
            text = "検証"
            setOnClickListener {
                val result = parseAndValidate(configText.text.toString())
                showMessage(result.second ?: "設定は有効です。")
            }
        }
        val saveButton = Button(this).apply {
            text = "保存"
            setOnClickListener {
                val (config, error) = parseAndValidate(configText.text.toString())
                if (config == null) {
                    showMessage(error ?: "設定が無効です。")
                    return@setOnClickListener
                }
                try {
                    ConfigStore.save(ConfigStore.configFile(this@MainActivity), config)
                    showMessage("設定を保存しました。待機中なら停止してから再開してください。")
                } catch (exception: Exception) {
                    showMessage("保存に失敗しました: ${exception.message}")
                }
            }
        }
        messageText = TextView(this).apply {
            textSize = 14f
            setPadding(0, padding / 2, 0, padding / 2)
        }
        val debugLabel = TextView(this).apply {
            text = "開発用: WAV を端末で認識テスト"
            textSize = 16f
            setPadding(0, padding, 0, padding / 4)
        }
        val wavPath = EditText(this).apply {
            hint = "/sdcard/Download/wake-test.wav"
            textSize = 14f
        }
        val decodeButton = Button(this).apply {
            text = "WAV を認識"
        }
        decodeButton.setOnClickListener {
            decodeWavFile(wavPath.text.toString().trim())
        }
        root.addView(title)
        root.addView(stateText)
        root.addView(startButton)
        root.addView(stopButton)
        root.addView(permissionButton)
        root.addView(batteryButton)
        root.addView(appSettingsButton)
        root.addView(routesLabel)
        root.addView(configText)
        root.addView(validateButton)
        root.addView(saveButton)
        root.addView(messageText)
        root.addView(debugLabel)
        root.addView(wavPath)
        root.addView(decodeButton)
        return ScrollView(this).apply { addView(root) }
    }

    private fun parseAndValidate(json: String): Pair<AppConfig?, String?> {
        return try {
            val config = ConfigStore.load(json)
            val errors = ConfigValidator.validate(config)
            if (errors.isEmpty()) config to null else null to errors.joinToString("\n")
        } catch (exception: Exception) {
            null to "JSON を解析できません: ${exception.message}"
        }
    }

    private fun renderStatus(status: WakeStatus) {
        val label = when (status.state) {
            WakeState.Listening -> "待機中"
            WakeState.Recognizing -> "認識中"
            WakeState.Launching -> "起動中"
            WakeState.Cooldown -> "クールダウン"
            WakeState.Paused -> "一時停止"
            WakeState.Error -> "エラー"
            WakeState.Stopped -> "停止中"
        }
        val lines = mutableListOf(label)
        if (status.message.isNotBlank() && status.message != label) {
            lines.add(status.message)
        }
        if (status.state == WakeState.Listening || status.state == WakeState.Recognizing) {
            lines.add("（マイク使用中）")
        }
        stateText.text = lines.joinToString("\n")
    }

    private fun startWakeService(manual: Boolean = true) {
        if (manual) WakePreferences.setUserStopped(this, false)
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            if (manual) {
                requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), REQUEST_MIC)
            }
            return
        }
        try {
            ServiceControl.start(this)
        } catch (error: Throwable) {
            showMessage("待機を開始できません: ${error.message}")
        }
    }

    /**
     * On app launch, resume listening if the configuration asks for it and the
     * user has not pressed Stop. This also covers a boot start blocked by the OS.
     */
    private fun autoStartIfConfigured(config: AppConfig) {
        if (WakeStatusBus.latest.state != WakeState.Stopped) return
        if (!config.behavior.startListeningOnStartup || !config.listening.enabled) return
        if (WakePreferences.isUserStopped(this)) return
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) return
        startWakeService(manual = false)
    }

    private fun requestBatteryOptimizationExemption() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return
        val powerManager = getSystemService(PowerManager::class.java)
        if (powerManager?.isIgnoringBatteryOptimizations(packageName) == true) {
            showMessage("電池最適化は解除済みです。")
            return
        }
        try {
            startActivity(
                Intent(
                    Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS,
                    Uri.parse("package:$packageName"),
                ),
            )
        } catch (error: Throwable) {
            showMessage("電池最適化の設定を開けませんでした。アプリ設定から手動で許可してください。")
            openAppSettings()
        }
    }

    private fun openAppSettings() {
        try {
            startActivity(
                Intent(
                    Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                    Uri.parse("package:$packageName"),
                ),
            )
        } catch (error: Throwable) {
            showMessage("アプリ設定を開けませんでした: ${error.message}")
        }
    }

    private fun ensureMicrophonePermission() {
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), REQUEST_MIC)
        } else {
            showMessage("マイク権限は許可されています。")
        }
    }

    private fun ensureNotificationPermission() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQUEST_NOTIFICATION)
        }
    }

    private fun showMessage(message: String) {
        messageText.text = message
    }

    override fun onRequestPermissionsResult(
        requestCode: Int,
        permissions: Array<out String>,
        grantResults: IntArray,
    ) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == REQUEST_MIC) {
            if (grantResults.firstOrNull() == PackageManager.PERMISSION_GRANTED) {
                showMessage("マイク権限を許可しました。")
                startWakeService()
            } else {
                publishDenied()
            }
        }
    }

    private fun publishDenied() {
        WakeStatusBus.publish(
            WakeStatus(WakeState.Error, "マイク権限がありません。設定から許可してください。", null),
        )
    }

    override fun onDestroy() {
        WakeStatusBus.unregister(statusListener)
        super.onDestroy()
    }

    companion object {
        private const val REQUEST_MIC = 1
        private const val REQUEST_NOTIFICATION = 2
        const val EXTRA_DEBUG_WAV = "debug_wav"
        const val EXTRA_DEBUG_ROUTE = "debug_route"
    }
}
