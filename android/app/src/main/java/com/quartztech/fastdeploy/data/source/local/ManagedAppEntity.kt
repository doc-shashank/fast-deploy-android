package com.quartztech.fastdeploy.data.source.local

import androidx.room.Entity
import androidx.room.PrimaryKey

@Entity(tableName = "managed_apps")
internal data class ManagedAppEntity(
    @PrimaryKey
    val packageName: String,
    val appLabel: String,
    val versionName: String,
    val versionCode: Long,
    val sha256: String,
    val fileSizeBytes: Long,
    val lastHostName: String,
    val lastDeployedAtEpochMs: Long,
    val deployCount: Int
)
