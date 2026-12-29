package com.quartztech.fastdeploy.di

import android.content.Context
import androidx.room.Room
import com.quartztech.fastdeploy.data.source.local.FastDeployDatabase
import com.quartztech.fastdeploy.data.source.local.ManagedAppDao
import dagger.Module
import dagger.Provides
import dagger.hilt.InstallIn
import dagger.hilt.android.qualifiers.ApplicationContext
import dagger.hilt.components.SingletonComponent
import javax.inject.Singleton

@Module
@InstallIn(SingletonComponent::class)
object DatabaseModule {

    @Provides
    @Singleton
    internal fun provideDatabase(
        @ApplicationContext context: Context
    ): FastDeployDatabase = Room.databaseBuilder(
        context,
        FastDeployDatabase::class.java,
        "fastdeploy.db"
    ).build()

    @Provides
    internal fun provideManagedAppDao(database: FastDeployDatabase): ManagedAppDao =
        database.managedAppDao()
}
