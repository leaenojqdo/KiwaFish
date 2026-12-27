package com.kiwafish.app

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder

/**
 * ForegroundService delegating lifecycle state and resource cleanup to EngineController.
 * Survives UI navigation and configuration changes, handles Android 15 onTimeout(),
 * and releases tracked SAF file descriptors cleanly on shutdown.
 */
class KiwaFishServerService : Service() {

    private lateinit var controller: EngineController

    override fun onCreate() {
        super.onCreate()
        controller = EngineController.getInstance(applicationContext)
        val manager = getSystemService(NotificationManager::class.java) ?: return
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_ID, getString(R.string.notif_channel_name), NotificationManager.IMPORTANCE_LOW),
        )
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            shutdown(KiwaFishLifecycleState.STOPPED)
            return START_NOT_STICKY
        }

        val notification = buildNotification()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }

        controller.prepareEngineStart()
        return START_NOT_STICKY
    }

    override fun onTimeout(startId: Int, fgsType: Int) {
        shutdown(KiwaFishLifecycleState.TIMED_OUT)
    }

    override fun onDestroy() {
        controller.markStopped(KiwaFishLifecycleState.STOPPED)
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun shutdown(state: KiwaFishLifecycleState) {
        controller.markStopped(state)
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    private fun buildNotification(): Notification {
        val openPending = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val stopPending = PendingIntent.getService(
            this,
            1,
            Intent(this, KiwaFishServerService::class.java).apply { action = ACTION_STOP },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        return Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.ic_media_play)
            .setContentTitle(getString(R.string.notif_title))
            .setContentText(getString(R.string.notif_text))
            .setContentIntent(openPending)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, getString(R.string.notif_action_stop), stopPending).build())
            .build()
    }

    companion object {
        const val ACTION_START = "com.kiwafish.app.action.START"
        const val ACTION_STOP = "com.kiwafish.app.action.STOP"
        private const val CHANNEL_ID = "kiwafish_stage3_channel"
        private const val NOTIFICATION_ID = 8096
    }
}
