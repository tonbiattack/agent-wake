package com.tonbiattack.agentwake

import android.Manifest
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager

/**
 * Starts listening after a reboot or an app update when the configuration asks
 * for it. Android 14+ may reject a microphone foreground service started from
 * the background; in that case the notification offers a tap to open the app.
 */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED &&
            intent.action != Intent.ACTION_MY_PACKAGE_REPLACED
        ) {
            return
        }
        val appContext = context.applicationContext
        val config = runCatching { ConfigStore.loadOrCreateDefault(appContext) }.getOrNull() ?: return
        if (!config.behavior.startListeningOnStartup || !config.listening.enabled) return
        if (WakePreferences.isUserStopped(appContext)) return
        if (ConfigValidator.validate(config).isNotEmpty()) {
            WakeNotifier.showStartRequired(
                appContext,
                "設定が無効です。Agent Wake を開いて設定を確認してください。",
            )
            return
        }
        if (appContext.checkSelfPermission(Manifest.permission.RECORD_AUDIO) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            WakeNotifier.showStartRequired(
                appContext,
                "マイク権限がありません。Agent Wake を開いて許可してください。",
            )
            return
        }
        if (!BootStartPolicy.canStartMicrophoneService(intent.action, android.os.Build.VERSION.SDK_INT)) {
            android.util.Log.i(
                "AgentWake",
                "boot start deferred: microphone foreground service is not allowed from BOOT_COMPLETED on API ${android.os.Build.VERSION.SDK_INT}",
            )
            WakeNotifier.showStartRequired(
                appContext,
                "端末の起動後は、この通知をタップして待機を開始してください。",
            )
            return
        }
        try {
            ServiceControl.start(appContext)
        } catch (error: Throwable) {
            android.util.Log.w("AgentWake", "boot start failed", error)
            WakeNotifier.showStartRequired(
                appContext,
                "バックグラウンドでは待機を開始できませんでした。Agent Wake を開いて「待機を開始」を押してください。",
            )
        }
    }
}
