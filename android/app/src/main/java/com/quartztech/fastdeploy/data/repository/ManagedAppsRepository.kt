package com.quartztech.fastdeploy.data.repository

import com.quartztech.fastdeploy.data.model.CompleteInstallPayload
import com.quartztech.fastdeploy.data.model.DeployHistoryEntry
import com.quartztech.fastdeploy.data.model.IncomingInstallRequest
import com.quartztech.fastdeploy.data.model.ManagedApp
import com.quartztech.fastdeploy.data.source.local.DeployHistoryEntity
import com.quartztech.fastdeploy.data.source.local.ManagedAppEntity
import com.quartztech.fastdeploy.data.source.local.ManagedAppLocalDataSource
import com.quartztech.fastdeploy.data.source.packages.InstalledPackageDataSource
import com.quartztech.fastdeploy.di.ApplicationScope
import com.quartztech.fastdeploy.di.IoDispatcher
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import javax.inject.Inject

interface ManagedAppsRepository {
    val managedAppsStream: Flow<List<ManagedApp>>
    fun observeHistory(packageName: String): Flow<List<DeployHistoryEntry>>
    fun isPackageInstalledSync(packageName: String): Boolean
    suspend fun recordDeployment(request: IncomingInstallRequest, completion: CompleteInstallPayload)
    suspend fun removeRecord(packageName: String)
}

internal class DefaultManagedAppsRepository @Inject constructor(
    private val localDataSource: ManagedAppLocalDataSource,
    private val installedPackageDataSource: InstalledPackageDataSource,
    @ApplicationScope private val externalScope: CoroutineScope,
    @IoDispatcher private val ioDispatcher: CoroutineDispatcher
) : ManagedAppsRepository {

    private val writeMutex = Mutex()

    override val managedAppsStream: Flow<List<ManagedApp>> = localDataSource
        .observeAllApps()
        .map { entities ->
            entities.map { entity ->
                val live = installedPackageDataSource.getInstalledPackage(entity.packageName)
                ManagedApp(
                    packageName = entity.packageName,
                    appLabel = live?.appLabel ?: entity.appLabel,
                    versionName = live?.versionName ?: entity.versionName,
                    versionCode = live?.versionCode ?: entity.versionCode,
                    sha256 = entity.sha256,
                    fileSizeBytes = entity.fileSizeBytes,
                    lastHostName = entity.lastHostName,
                    lastDeployedAtEpochMs = entity.lastDeployedAtEpochMs,
                    deployCount = entity.deployCount,
                    isCurrentlyInstalled = live != null
                )
            }
        }
        .flowOn(ioDispatcher)

    override fun observeHistory(packageName: String): Flow<List<DeployHistoryEntry>> =
        localDataSource.observeHistory(packageName)
            .map { list ->
                list.map { e ->
                    DeployHistoryEntry(
                        id = e.id,
                        packageName = e.packageName,
                        versionName = e.versionName,
                        versionCode = e.versionCode,
                        sha256 = e.sha256,
                        hostName = e.hostName,
                        timestampEpochMs = e.timestampEpochMs,
                        outcome = e.outcome,
                        adbOutput = e.adbOutput
                    )
                }
            }
            .flowOn(ioDispatcher)

    override fun isPackageInstalledSync(packageName: String): Boolean =
        installedPackageDataSource.isPackageInstalledSync(packageName)

    override suspend fun recordDeployment(
        request: IncomingInstallRequest,
        completion: CompleteInstallPayload
    ) {
        externalScope.async(ioDispatcher) {
            writeMutex.withLock {
                val now = System.currentTimeMillis()
                localDataSource.insertHistory(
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

                if (!completion.success) return@withLock

                val existing = localDataSource.getApp(request.packageName)
                val live = installedPackageDataSource.getInstalledPackage(request.packageName)
                localDataSource.upsertApp(
                    ManagedAppEntity(
                        packageName = request.packageName,
                        appLabel = live?.appLabel ?: request.appLabel,
                        versionName = live?.versionName ?: request.versionName,
                        versionCode = live?.versionCode ?: request.versionCode,
                        sha256 = request.sha256,
                        fileSizeBytes = request.fileSizeBytes,
                        lastHostName = request.hostName,
                        lastDeployedAtEpochMs = now,
                        deployCount = (existing?.deployCount ?: 0) + 1
                    )
                )
            }
        }.await()
    }

    override suspend fun removeRecord(packageName: String) {
        withContext(ioDispatcher) {
            writeMutex.withLock {
                localDataSource.deleteApp(packageName)
            }
        }
    }
}
