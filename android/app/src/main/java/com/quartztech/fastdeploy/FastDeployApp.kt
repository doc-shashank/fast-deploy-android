package com.quartztech.fastdeploy

import android.app.Application
import com.quartztech.fastdeploy.data.source.notifications.InstallNotificationDataSource
import dagger.hilt.android.HiltAndroidApp
import javax.inject.Inject

@HiltAndroidApp
class FastDeployApp : Application() {

    @Inject
    internal lateinit var notifications: InstallNotificationDataSource

    override fun onCreate() {
        super.onCreate()
        notifications.ensureChannel()
    }
}
