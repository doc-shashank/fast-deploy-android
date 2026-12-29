package com.quartztech.fastdeploy.data.source.notifications

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.quartztech.fastdeploy.MainActivity
import com.quartztech.fastdeploy.data.model.BridgeRequestAction
import com.quartztech.fastdeploy.data.model.IncomingInstallRequest
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject

internal interface InstallNotificationDataSource {
    fun ensureChannel()
    fun showIncomingInstallNotification(request: IncomingInstallRequest)
    fun dismissIncomingNotification()
}

internal class AndroidInstallNotificationDataSource @Inject constructor(
    @ApplicationContext private val context: Context
) : InstallNotificationDataSource {

    override fun ensureChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                CHANNEL_ID,
                "Incoming Deployments",
                NotificationManager.IMPORTANCE_HIGH
            ).apply {
                description = "Alerts when FastDeploy CLI requests installation approval"
            }
            val manager = context.getSystemService(NotificationManager::class.java)
            manager?.createNotificationChannel(channel)
        }
    }

    override fun showIncomingInstallNotification(request: IncomingInstallRequest) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            return
        }

        ensureChannel()
        val intent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP
        }
        val pendingIntent = PendingIntent.getActivity(
            context,
            NOTIFICATION_ID,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val (title, text) = when (request.action) {
            BridgeRequestAction.UNINSTALL ->
                "Approve uninstall: ${request.appLabel}" to "${request.packageName} from ${request.hostName}"
            BridgeRequestAction.LOGCAT ->
                "Approve logcat access" to "${request.filterSummary.ifBlank { "Device logs" }} from ${request.hostName}"
            BridgeRequestAction.INSTALL ->
                "Approve install: ${request.appLabel}" to "${request.packageName} (${request.versionName}) from ${request.hostName}"
        }

        val notification = NotificationCompat.Builder(context, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.stat_sys_download_done)
            .setContentTitle(title)
            .setContentText(text)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_CALL)
            .setAutoCancel(true)
            .setContentIntent(pendingIntent)
            .build()

        NotificationManagerCompat.from(context).notify(NOTIFICATION_ID, notification)
    }

    override fun dismissIncomingNotification() {
        NotificationManagerCompat.from(context).cancel(NOTIFICATION_ID)
    }

    companion object {
        private const val CHANNEL_ID = "fastdeploy_incoming_installs"
        private const val NOTIFICATION_ID = 47832
    }
}
