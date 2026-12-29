package com.quartztech.fastdeploy.data

import android.content.Context
import androidx.room.Database
import androidx.room.Room
import androidx.room.RoomDatabase

@Database(
    entities = [ManagedAppEntity::class, DeployHistoryEntity::class],
    version = 1,
    exportSchema = false
)
abstract class FastDeployDatabase : RoomDatabase() {
    abstract fun managedAppDao(): ManagedAppDao

    companion object {
        @Volatile
        private var instance: FastDeployDatabase? = null

        fun getInstance(context: Context): FastDeployDatabase {
            return instance ?: synchronized(this) {
                instance ?: Room.databaseBuilder(
                    context.applicationContext,
                    FastDeployDatabase::class.java,
                    "fastdeploy.db"
                ).build().also { instance = it }
            }
        }
    }
}
