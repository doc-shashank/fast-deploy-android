package com.quartztech.fastdeploy.di

import com.quartztech.fastdeploy.data.repository.DefaultDeployBridgeRepository
import com.quartztech.fastdeploy.data.repository.DefaultManagedAppsRepository
import com.quartztech.fastdeploy.data.repository.DefaultSettingsRepository
import com.quartztech.fastdeploy.data.repository.DeployBridgeRepository
import com.quartztech.fastdeploy.data.repository.ManagedAppsRepository
import com.quartztech.fastdeploy.data.repository.SettingsRepository
import com.quartztech.fastdeploy.data.source.local.ManagedAppLocalDataSource
import com.quartztech.fastdeploy.data.source.local.RoomManagedAppLocalDataSource
import com.quartztech.fastdeploy.data.source.notifications.AndroidInstallNotificationDataSource
import com.quartztech.fastdeploy.data.source.notifications.InstallNotificationDataSource
import com.quartztech.fastdeploy.data.source.packages.AndroidInstalledPackageDataSource
import com.quartztech.fastdeploy.data.source.packages.InstalledPackageDataSource
import com.quartztech.fastdeploy.data.source.settings.SettingsLocalDataSource
import com.quartztech.fastdeploy.data.source.settings.SharedPrefsSettingsLocalDataSource
import dagger.Binds
import dagger.Module
import dagger.hilt.InstallIn
import dagger.hilt.components.SingletonComponent
import javax.inject.Singleton

@Module
@InstallIn(SingletonComponent::class)
abstract class DataModule {

    @Binds
    @Singleton
    internal abstract fun bindManagedAppLocalDataSource(
        impl: RoomManagedAppLocalDataSource
    ): ManagedAppLocalDataSource

    @Binds
    @Singleton
    internal abstract fun bindInstalledPackageDataSource(
        impl: AndroidInstalledPackageDataSource
    ): InstalledPackageDataSource

    @Binds
    @Singleton
    internal abstract fun bindInstallNotificationDataSource(
        impl: AndroidInstallNotificationDataSource
    ): InstallNotificationDataSource

    @Binds
    @Singleton
    internal abstract fun bindManagedAppsRepository(
        impl: DefaultManagedAppsRepository
    ): ManagedAppsRepository

    @Binds
    @Singleton
    internal abstract fun bindDeployBridgeRepository(
        impl: DefaultDeployBridgeRepository
    ): DeployBridgeRepository

    @Binds
    @Singleton
    internal abstract fun bindSettingsLocalDataSource(
        impl: SharedPrefsSettingsLocalDataSource
    ): SettingsLocalDataSource

    @Binds
    @Singleton
    internal abstract fun bindSettingsRepository(
        impl: DefaultSettingsRepository
    ): SettingsRepository
}
