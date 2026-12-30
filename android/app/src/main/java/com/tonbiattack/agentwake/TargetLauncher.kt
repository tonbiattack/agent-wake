package com.tonbiattack.agentwake

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.net.Uri

data class LaunchOutcome(val success: Boolean, val voiceStarted: Boolean, val message: String)

/**
 * Launches the target of a route.
 *
 * Android restrictions:
 * - Starting an activity from a background service is not reliable (Android 10+).
 *   When the launch fails or the target cannot be verified, the outcome carries the
 *   instruction to open the target from the posted notification (manual fallback).
 * - This app never starts the target's voice input. Dots/Muse voice screens must be
 *   opened by the user; no app-specific UI automation or accessibility service is used.
 * - Lock screen / authentication is never bypassed.
 */
class TargetLauncher(private val context: Context) {
    fun launch(route: RouteConfig): LaunchOutcome {
        val target = route.target
        val value = target.value.trim()
        if (value.isEmpty()) {
            return LaunchOutcome(false, false, "起動先が設定されていません。")
        }
        if (target.type == "url") {
            return launchUrl(value)
        }
        return launchApp(value, route.id)
    }

    private fun launchUrl(url: String): LaunchOutcome {
        return try {
            val intent = Intent(Intent.ACTION_VIEW, Uri.parse(url)).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            context.startActivity(intent)
            LaunchOutcome(
                success = true,
                voiceStarted = false,
                message = "URL を開きました。音声操作は手動で行ってください。",
            )
        } catch (exception: Exception) {
            val message = "URL を開けませんでした（${exception.message}）。通知から開いてください。"
            WakeNotifier.showOpenTarget(context, "URL を開けませんでした", url)
            LaunchOutcome(false, false, message)
        }
    }

    private fun launchApp(packageOrUri: String, routeId: String): LaunchOutcome {
        if (packageOrUri.startsWith("http://") || packageOrUri.startsWith("https://")) {
            return launchUrl(packageOrUri)
        }
        try {
            val packageManager = context.packageManager
            val intent: Intent
            if (packageOrUri.contains("://")) {
                intent = Intent(Intent.ACTION_VIEW, Uri.parse(packageOrUri))
            } else {
                intent = packageManager.getLaunchIntentForPackage(packageOrUri)
                    ?: return fallbackManual(packageOrUri, routeId, "アプリ $packageOrUri が見つかりません。")
            }
            intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_RESET_TASK_IF_NEEDED)
            context.startActivity(intent)
            val message = when (packageOrUri) {
                KnownAndroidTargets.DotsPackage ->
                    "Dots を開きました。音声操作はアプリ内で手動で行ってください。"
                KnownAndroidTargets.MusePackage ->
                    "Muse を開きました。音声入力は Muse の画面で手動で開始してください。"
                else ->
                    "起動先を開きました。音声操作は手動で行ってください。"
            }
            return LaunchOutcome(true, false, message)
        } catch (exception: Exception) {
            return fallbackManual(
                packageOrUri,
                routeId,
                "アプリを開けません（${exception.message}）。通知から開いてください。",
            )
        }
    }

    private fun fallbackManual(packageOrUri: String, routeId: String, message: String): LaunchOutcome {
        WakeNotifier.showOpenTarget(context, message, packageOrUri, routeId)
        return LaunchOutcome(false, false, message)
    }
}

/**
 * Builds a PendingIntent that opens the target from a notification. Used when the
 * background service cannot start the target activity directly.
 */
object TargetPendingIntent {
    fun create(context: Context, packageOrUri: String): PendingIntent? {
        val intent = if (packageOrUri.contains("://")) {
            Intent(Intent.ACTION_VIEW, Uri.parse(packageOrUri))
        } else {
            context.packageManager.getLaunchIntentForPackage(packageOrUri) ?: return null
        }
        intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        return PendingIntent.getActivity(
            context,
            packageOrUri.hashCode(),
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
    }
}
