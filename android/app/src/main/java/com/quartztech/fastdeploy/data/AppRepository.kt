package com.quartztech.fastdeploy.data

import android.content.Context
import android.content.pm.PackageManager
import android.graphics.drawable.Drawable
import android.os.Build
import com.quartztech.fastdeploy.bridge.CompleteInstallPayload
import com.quartztech.fastdeploy.bridge.IncomingInstallRequest
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.withContext

data class ManagedAppUiModel(
    val packageName: String,
    val appLabel: String,
    val versionName: String,
    val versionCode: Long,
    val sha256: String,
    val fileSizeBytes: Long,
    val lastHostName: String,
    val lastDeployedAtEpochMs: Long,
    val deployCount: Int,
    val isCurrentlyInstalled: Boolean,
    val icon: Drawable?
)

class AppRepository(
    private val context: Context,
    private val dao: ManagedAppDao
) {
    fun observeManagedApps(): Flow<List<ManagedAppUiModel>> {
        return dao.observeAllApps().map { entities ->
            entities.map { entity -> enrichWithPackageManager(entity) }
        }
    }

    fun observeHistory(packageName: String): Flow<List<DeployHistoryEntity>> {
        return dao.observeHistory(packageName)
    }

    fun isPackageCurrentlyInstalled(packageName: String): Boolean {
        return try {
            @Suppress("DEPRECATION")
            context.packageManager.getPackageInfo(packageName, 0)
            true
        } catch (_: PackageManager.NameNotFoundException) {
            false
        }
    }

    suspend fun recordDeployment(
        request: IncomingInstallRequest,
        completion: CompleteInstallPayload
    ) = withContext(Dispatchers.IO) {
        val now = System.currentTimeMillis()
        dao.insertHistory(
            DeployHistoryEntity(
                packageName = request.packageName,
                versionName = request.versionName,
                versionCode = request.versionCode,
                sha256 = request.sha256,
                hostName = request.hostName,
                timestampEpochMs = now,
                outcome = if (completion.success) "installed" else "failed",
                adbOutput = completion.adbOutput
            )
        )

        if (!completion.success) return@withContext

        val existing = dao.getApp(request.packageName)
        val liveLabel = resolveLiveLabel(request.packageName) ?: request.appLabel
        val updated = ManagedAppEntity(
            packageName = request.packageName,
            appLabel = liveLabel,
            versionName = request.versionName,
            versionCode = request.versionCode,
            sha256 = request.sha256,
            fileSizeBytes = request.fileSizeBytes,
            lastHostName = request.hostName,
            lastDeployedAtEpochMs = now,
            deployCount = (existing?.deployCount ?: 0) + 1
        )
        dao.upsertApp(updated)
    }

    suspend fun removeRecord(packageName: String) = withContext(Dispatchers.IO) {
        dao.deleteApp(packageName)
    }

    private fun enrichWithPackageManager(entity: ManagedAppEntity): ManagedAppUiModel {
        val pm = context.packageManager
        return try {
            val pkgInfo = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                pm.getPackageInfo(entity.packageName, PackageManager.PackageInfoFlags.of(0))
            } else {
                @Suppress("DEPRECATION")
                pm.getPackageInfo(entity.packageName, 0)
            }
            val appInfo = pkgInfo.applicationInfo
            val liveLabel = appInfo?.let { pm.getApplicationLabel(it).toString() } ?: entity.appLabel
            val icon = appInfo?.let { pm.getApplicationIcon(it) }
            val liveVersionName = pkgInfo.versionName ?: entity.versionName
            val liveVersionCode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                pkgInfo.longVersionCode
            } else {
                @Suppress("DEPRECATION")
                pkgInfo.versionCode.toLong()
            }

            ManagedAppUiModel(
                packageName = entity.packageName,
                appLabel = liveLabel,
                versionName = liveVersionName,
                versionCode = liveVersionCode,
                sha256 = entity.sha256,
                fileSizeBytes = entity.fileSizeBytes,
                lastHostName = entity.lastHostName,
                lastDeployedAtEpochMs = entity.lastDeployedAtEpochMs,
                deployCount = entity.deployCount,
                isCurrentlyInstalled = true,
                icon = icon
            )
        } catch (_: PackageManager.NameNotFoundException) {
            ManagedAppUiModel(
                packageName = entity.packageName,
                appLabel = entity.appLabel,
                versionName = entity.versionName,
                versionCode = entity.versionCode,
                sha256 = entity.sha256,
                fileSizeBytes = entity.fileSizeBytes,
                lastHostName = entity.lastHostName,
                lastDeployedAtEpochMs = entity.lastDeployedAtEpochMs,
                deployCount = entity.deployCount,
                isCurrentlyInstalled = false,
                icon = null
            )
        }
    }

    private fun resolveLiveLabel(packageName: String): String? {
        return try {
            val pm = context.packageManager
            val appInfo = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                pm.getApplicationInfo(packageName, PackageManager.ApplicationInfoFlags.of(0))
            } else {
                @Suppress("DEPRECATION")
                pm.getApplicationInfo(packageName, 0)
            }
            pm.getApplicationLabel(appInfo).toString()
        } catch (_: Exception) {
            null
        }
    }
}
