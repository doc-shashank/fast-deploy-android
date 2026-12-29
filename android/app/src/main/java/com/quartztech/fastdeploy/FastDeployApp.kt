package com.quartztech.fastdeploy

import android.app.Application
import com.quartztech.fastdeploy.bridge.BridgeCoordinator
import com.quartztech.fastdeploy.data.AppRepository
import com.quartztech.fastdeploy.data.FastDeployDatabase
import com.quartztech.fastdeploy.notifications.InstallNotificationHelper

class FastDeployApp : Application() {
    lateinit var repository: AppRepository
        private set

    lateinit var bridgeCoordinator: BridgeCoordinator
        private set

    override fun onCreate() {
        super.onCreate()
        val db = FastDeployDatabase.getInstance(this)
        val notifications = InstallNotificationHelper(this).apply { ensureChannel() }
        repository = AppRepository(this, db.managedAppDao())
        bridgeCoordinator = BridgeCoordinator(
            repository = repository,
            notifications = notifications,
            appVersion = BuildConfig.VERSION_NAME
        )
    }
}
