package com.quartztech.fastdeploy.data.source.local

import androidx.room.Dao
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.Query
import kotlinx.coroutines.flow.Flow

@Dao
internal interface ManagedAppDao {
    @Query("SELECT * FROM managed_apps ORDER BY lastDeployedAtEpochMs DESC")
    fun observeAllApps(): Flow<List<ManagedAppEntity>>

    @Query("SELECT * FROM managed_apps WHERE packageName = :packageName LIMIT 1")
    suspend fun getApp(packageName: String): ManagedAppEntity?

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun upsertApp(app: ManagedAppEntity)

    @Query("DELETE FROM managed_apps WHERE packageName = :packageName")
    suspend fun deleteApp(packageName: String)

    @Insert
    suspend fun insertHistory(entry: DeployHistoryEntity)

    @Query("SELECT * FROM deploy_history WHERE packageName = :packageName ORDER BY timestampEpochMs DESC LIMIT 50")
    fun observeHistory(packageName: String): Flow<List<DeployHistoryEntity>>
}
