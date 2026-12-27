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
 * Stage 1 ForegroundService scaffold. Truthfully reports ENGINE_NOT_YET_LINKED
 * until the real Jellyfin 12.0 engine is adapted and linked in later stages.
 */
class KiwaFishServerService : Service() {

    enum class EngineState { STOPPED, READY_PENDING_HTTP_HOST, TIMED_OUT }

    override fun onCreate() {
        super.onCreate()
        val manager = getSystemService(NotificationManager::class.java) ?: return
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_ID, getString(R.string.notif_channel_name), NotificationManager.IMPORTANCE_LOW),
        )
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            shutdown(EngineState.STOPPED)
            return START_NOT_STICKY
        }
        val dirs = EngineBridge.resolveDirectories(filesDir, cacheDir)
        dirs.ensureCreated()
        val notification = buildNotification()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
        currentState = EngineState.READY_PENDING_HTTP_HOST
        return START_NOT_STICKY
    }

    override fun onTimeout(startId: Int, fgsType: Int) {
        shutdown(EngineState.TIMED_OUT)
    }

    override fun onDestroy() {
        currentState = EngineState.STOPPED
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun shutdown(state: EngineState) {
        currentState = state
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    private fun buildNotification(): Notification {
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
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, getString(R.string.notif_action_stop), stopPending).build())
            .build()
    }

    companion object {
        const val ACTION_START = "com.kiwafish.app.action.START"
        const val ACTION_STOP = "com.kiwafish.app.action.STOP"
        private const val CHANNEL_ID = "kiwafish_stage1_channel"
        private const val NOTIFICATION_ID = 8096

        @Volatile
        var currentState: EngineState = EngineState.STOPPED
            private set
    }
}
