package com.tonbiattack.agentwake

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent

object WakeNotifier {
    const val CHANNEL_ID = "agent_wake_status"
    const val STATUS_ID = 1001
    const val OPEN_TARGET_ID = 1002
    const val START_REQUIRED_ID = 1003

    fun ensureChannel(context: Context) {
        val manager = context.getSystemService(NotificationManager::class.java) ?: return
        if (manager.getNotificationChannel(CHANNEL_ID) != null) return
        val channel = NotificationChannel(
            CHANNEL_ID,
            "Agent Wake の状態",
            NotificationManager.IMPORTANCE_LOW,
        ).apply {
            description = "待機・認識・一時停止などの状態と停止ボタン"
            setShowBadge(false)
            enableVibration(false)
            setSound(null, null)
        }
        manager.createNotificationChannel(channel)
    }

    fun statusNotification(context: Context, status: WakeStatus, actionable: Boolean): Notification {
        ensureChannel(context)
        val manager = context.getSystemService(NotificationManager::class.java)
        val openIntent = PendingIntent.getActivity(
            context,
            0,
            Intent(context, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val title = when (status.state) {
            WakeState.Listening -> "Agent Wake — 待機中"
            WakeState.Recognizing -> "Agent Wake — 認識中"
            WakeState.Launching -> "Agent Wake — 起動中"
            WakeState.Cooldown -> "Agent Wake — クールダウン"
            WakeState.Paused -> "Agent Wake — 一時停止"
            WakeState.Error -> "Agent Wake — エラー"
            WakeState.Stopped -> "Agent Wake — 停止中"
        }
        val builder = Notification.Builder(context, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.ic_btn_speak_now)
            .setContentTitle(title)
            .setContentText(status.message)
            .setStyle(Notification.BigTextStyle().bigText(status.message))
            .setContentIntent(openIntent)
            .setOnlyAlertOnce(true)
            .setOngoing(status.state != WakeState.Stopped && status.state != WakeState.Error)
            .setCategory(Notification.CATEGORY_SERVICE)
            .setShowWhen(false)
        if (status.state == WakeState.Listening || status.state == WakeState.Recognizing) {
            builder.setSubText("マイク使用中")
        }
        if (actionable) {
            if (status.state == WakeState.Paused || status.state == WakeState.Error) {
                val resumeIntent = Intent(context, WakeService::class.java).apply {
                    action = ServiceControl.ACTION_RESUME
                }
                val resumePending = PendingIntent.getService(
                    context,
                    3,
                    resumeIntent,
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
                )
                builder.addAction(
                    Notification.Action.Builder(null, "再開", resumePending).build(),
                )
            }
            val stopIntent = Intent(context, WakeService::class.java).apply {
                action = ServiceControl.ACTION_STOP
            }
            val stopPending = PendingIntent.getService(
                context,
                1,
                stopIntent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
            builder.addAction(
                Notification.Action.Builder(null, "停止", stopPending).build(),
            )
        }
        return builder.build()
    }

    fun updateStatus(context: Context, status: WakeStatus, actionable: Boolean) {
        val manager = context.getSystemService(NotificationManager::class.java) ?: return
        manager.notify(STATUS_ID, statusNotification(context, status, actionable))
    }

    fun cancelStatus(context: Context) {
        context.getSystemService(NotificationManager::class.java)?.cancel(STATUS_ID)
    }

    fun showStartRequired(context: Context, message: String) {
        ensureChannel(context)
        val manager = context.getSystemService(NotificationManager::class.java) ?: return
        val openPending = PendingIntent.getActivity(
            context,
            4,
            Intent(context, MainActivity::class.java).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val notification = Notification.Builder(context, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.ic_btn_speak_now)
            .setContentTitle("Agent Wake — 待機の開始が必要です")
            .setContentText(message)
            .setStyle(Notification.BigTextStyle().bigText(message))
            .setContentIntent(openPending)
            .setAutoCancel(true)
            .setCategory(Notification.CATEGORY_REMINDER)
            .build()
        manager.notify(START_REQUIRED_ID, notification)
    }

    fun showOpenTarget(context: Context, message: String, target: String, routeId: String? = null) {
        ensureChannel(context)
        val manager = context.getSystemService(NotificationManager::class.java) ?: return
        val openPending = TargetPendingIntent.create(context, target) ?: PendingIntent.getActivity(
            context,
            2,
            Intent(context, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val notification = Notification.Builder(context, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.ic_btn_speak_now)
            .setContentTitle("Agent Wake — 起動先を開く")
            .setContentText(message)
            .setStyle(Notification.BigTextStyle().bigText(message + "\nタップすると起動先を開きます。"))
            .setContentIntent(openPending)
            .setAutoCancel(true)
            .setCategory(Notification.CATEGORY_REMINDER)
            .build()
        manager.notify(OPEN_TARGET_ID, notification)
    }
}
