package com.tonbiattack.agentwake

import android.content.Context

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

/** Settings snapshot shared between Activity and Service. */
object ServiceControl {
    const val ACTION_START = "com.tonbiattack.agentwake.action.START"
    const val ACTION_STOP = "com.tonbiattack.agentwake.action.STOP"
    const val ACTION_RESUME = "com.tonbiattack.agentwake.action.RESUME"
    const val EXTRA_REASON = "reason"
}
