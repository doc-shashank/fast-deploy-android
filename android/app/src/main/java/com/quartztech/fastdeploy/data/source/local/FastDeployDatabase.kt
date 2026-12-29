package com.quartztech.fastdeploy.data.source.local

import androidx.room.Database
import androidx.room.RoomDatabase

@Database(
    entities = [ManagedAppEntity::class, DeployHistoryEntity::class],
    version = 1,
    exportSchema = false
)
internal abstract class FastDeployDatabase : RoomDatabase() {
    abstract fun managedAppDao(): ManagedAppDao
}
