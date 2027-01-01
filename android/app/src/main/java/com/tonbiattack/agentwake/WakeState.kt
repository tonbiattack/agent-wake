package com.tonbiattack.agentwake

import android.content.Context
import android.content.Intent
import android.os.Build

enum class WakeState {
    Stopped,
    Listening,
    Recognizing,
    Launching,
    Cooldown,
    Paused,
    Error,
}

data class WakeStatus(
    val state: WakeState,
    val message: String,
    val routeId: String?,
    val atMillis: Long = System.currentTimeMillis(),
)

/** Process-wide observer so MainActivity can render service state without binding. */
object WakeStatusBus {
    private val listeners = java.util.concurrent.CopyOnWriteArraySet<(WakeStatus) -> Unit>()
    @Volatile
    var latest: WakeStatus = WakeStatus(WakeState.Stopped, "停止中", null)

    fun register(listener: (WakeStatus) -> Unit) {
        listeners.add(listener)
        listener(latest)
    }

    fun unregister(listener: (WakeStatus) -> Unit) {
        listeners.remove(listener)
    }

    fun publish(status: WakeStatus) {
        latest = status
        listeners.forEach { it(status) }
    }
}

/**
 * Android 14+ forbids starting a microphone foreground service from
 * BOOT_COMPLETED. Keep the policy in one place so it can be unit tested.
 */
object BootStartPolicy {
    fun canStartMicrophoneService(action: String?, sdkInt: Int): Boolean {
        if (action == Intent.ACTION_MY_PACKAGE_REPLACED) return true
        if (action != Intent.ACTION_BOOT_COMPLETED) return false
        return sdkInt < Build.VERSION_CODES.UPSIDE_DOWN_CAKE
    }
}

/** Settings snapshot shared between Activity and Service. */
object ServiceControl {
    const val ACTION_START = "com.tonbiattack.agentwake.action.START"
    const val ACTION_STOP = "com.tonbiattack.agentwake.action.STOP"
    const val ACTION_RESUME = "com.tonbiattack.agentwake.action.RESUME"
    const val EXTRA_REASON = "reason"

    /** Starts the microphone foreground service. Callers must hold RECORD_AUDIO. */
    fun start(context: Context) {
        val intent = Intent(context, WakeService::class.java).apply {
            action = ACTION_START
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            context.startForegroundService(intent)
        } else {
            context.startService(intent)
        }
    }
}

/**
 * Persists whether the user explicitly stopped listening. This prevents an
 * app-launch or boot receiver from silently overriding that decision.
 */
object WakePreferences {
    private const val PREFS = "agent_wake"
    private const val USER_STOPPED = "user_stopped"

    fun isUserStopped(context: Context): Boolean =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(USER_STOPPED, false)

    fun setUserStopped(context: Context, stopped: Boolean) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            .edit()
            .putBoolean(USER_STOPPED, stopped)
            .apply()
    }
}
