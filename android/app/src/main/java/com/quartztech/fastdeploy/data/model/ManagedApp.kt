package com.quartztech.fastdeploy.data.model

data class ManagedApp(
    val packageName: String,
    val appLabel: String,
    val versionName: String,
    val versionCode: Long,
    val sha256: String,
    val fileSizeBytes: Long,
    val lastHostName: String,
    val lastDeployedAtEpochMs: Long,
    val deployCount: Int,
    val isCurrentlyInstalled: Boolean
)

data class DeployHistoryEntry(
    val id: Long,
    val packageName: String,
    val versionName: String,
    val versionCode: Long,
    val sha256: String,
    val hostName: String,
    val timestampEpochMs: Long,
    val outcome: String,
    val adbOutput: String
)

data class InstalledPackageSnapshot(
    val packageName: String,
    val appLabel: String,
    val versionName: String,
    val versionCode: Long
)
