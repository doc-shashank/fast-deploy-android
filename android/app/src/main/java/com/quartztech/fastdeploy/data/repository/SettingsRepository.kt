package com.quartztech.fastdeploy.data.repository

import com.quartztech.fastdeploy.data.model.AppSettings
import com.quartztech.fastdeploy.data.source.settings.SettingsLocalDataSource
import kotlinx.coroutines.flow.Flow
import javax.inject.Inject

interface SettingsRepository {
    val settingsStream: Flow<AppSettings>
    fun getSettingsSync(): AppSettings
    fun setRequireUninstallApproval(required: Boolean)
    fun setRequireLogcatApproval(required: Boolean)
}

internal class DefaultSettingsRepository @Inject constructor(
    private val localDataSource: SettingsLocalDataSource
) : SettingsRepository {

    override val settingsStream: Flow<AppSettings> = localDataSource.settingsFlow

    override fun getSettingsSync(): AppSettings = localDataSource.getSettingsSync()

    override fun setRequireUninstallApproval(required: Boolean) {
        localDataSource.setRequireUninstallApproval(required)
    }

    override fun setRequireLogcatApproval(required: Boolean) {
        localDataSource.setRequireLogcatApproval(required)
    }
}
