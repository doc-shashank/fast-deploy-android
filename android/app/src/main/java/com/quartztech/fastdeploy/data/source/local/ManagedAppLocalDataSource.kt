package com.quartztech.fastdeploy.data.source.local

import com.quartztech.fastdeploy.di.IoDispatcher
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.withContext
import javax.inject.Inject

internal interface ManagedAppLocalDataSource {
    fun observeAllApps(): Flow<List<ManagedAppEntity>>
    fun observeHistory(packageName: String): Flow<List<DeployHistoryEntity>>
    suspend fun getApp(packageName: String): ManagedAppEntity?
    suspend fun upsertApp(app: ManagedAppEntity)
    suspend fun deleteApp(packageName: String)
    suspend fun insertHistory(entry: DeployHistoryEntity)
}

internal class RoomManagedAppLocalDataSource @Inject constructor(
    private val dao: ManagedAppDao,
    @IoDispatcher private val ioDispatcher: CoroutineDispatcher
) : ManagedAppLocalDataSource {

    override fun observeAllApps(): Flow<List<ManagedAppEntity>> =
        dao.observeAllApps().flowOn(ioDispatcher)

    override fun observeHistory(packageName: String): Flow<List<DeployHistoryEntity>> =
        dao.observeHistory(packageName).flowOn(ioDispatcher)

    override suspend fun getApp(packageName: String): ManagedAppEntity? =
        withContext(ioDispatcher) { dao.getApp(packageName) }

    override suspend fun upsertApp(app: ManagedAppEntity) =
        withContext(ioDispatcher) { dao.upsertApp(app) }

    override suspend fun deleteApp(packageName: String) =
        withContext(ioDispatcher) { dao.deleteApp(packageName) }

    override suspend fun insertHistory(entry: DeployHistoryEntity) =
        withContext(ioDispatcher) { dao.insertHistory(entry) }
}
