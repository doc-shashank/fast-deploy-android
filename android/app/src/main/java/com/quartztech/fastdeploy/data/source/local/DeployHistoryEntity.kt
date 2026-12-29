package com.quartztech.fastdeploy.data.source.local

import androidx.room.Entity
import androidx.room.Index
import androidx.room.PrimaryKey

@Entity(
    tableName = "deploy_history",
    indices = [Index(value = ["packageName"])]
)
internal data class DeployHistoryEntity(
    @PrimaryKey(autoGenerate = true)
    val id: Long = 0,
    val packageName: String,
    val versionName: String,
    val versionCode: Long,
    val sha256: String,
    val hostName: String,
    val timestampEpochMs: Long,
    val outcome: String,
    val adbOutput: String
)
