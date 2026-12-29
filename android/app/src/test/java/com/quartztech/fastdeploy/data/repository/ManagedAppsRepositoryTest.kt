package com.quartztech.fastdeploy.data.repository

import com.quartztech.fastdeploy.data.model.CompleteInstallPayload
import com.quartztech.fastdeploy.data.model.IncomingInstallRequest
import com.quartztech.fastdeploy.data.model.InstalledPackageSnapshot
import com.quartztech.fastdeploy.data.source.local.DeployHistoryEntity
import com.quartztech.fastdeploy.data.source.local.ManagedAppEntity
import com.quartztech.fastdeploy.data.source.local.ManagedAppLocalDataSource
import com.quartztech.fastdeploy.data.source.packages.InstalledPackageDataSource
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ManagedAppsRepositoryTest {

    @Test
    fun recordDeployment_persistsAppAndHistoryAndEnrichesWithLivePackageInfo() = runTest {
        val dispatcher = StandardTestDispatcher(testScheduler)
        val local = FakeLocalDataSource()
        val packages = FakeInstalledPackageDataSource(
            installed = mapOf(
                "com.example.demo" to InstalledPackageSnapshot("com.example.demo", "Live Demo Name", "2.0.0", 20)
            )
        )
        val repo = DefaultManagedAppsRepository(local, packages, TestScope(dispatcher), dispatcher)

        val request = IncomingInstallRequest(
            requestId = "req-1",
            packageName = "com.example.demo",
            appLabel = "Fallback Name",
            versionName = "2.0.0",
            versionCode = 20,
            fileSizeBytes = 1024,
            sha256 = "a".repeat(64),
            hostName = "WORKSTATION",
            timeoutSeconds = 60,
            requestedAtUtc = "2026-12-29T10:00:00Z"
        )

        repo.recordDeployment(request, CompleteInstallPayload(true, "Success", "2026-12-29T10:00:02Z"))

        val apps = repo.managedAppsStream.first()
        assertEquals(1, apps.size)
        assertEquals("Live Demo Name", apps[0].appLabel)
        assertTrue(apps[0].isCurrentlyInstalled)
        assertEquals(1, apps[0].deployCount)

        val history = repo.observeHistory("com.example.demo").first()
        assertEquals(1, history.size)
        assertEquals("installed", history[0].outcome)
    }

    @Test
    fun recordDeployment_failedInstall_recordsHistoryWithoutUpsertingManagedApp() = runTest {
        val dispatcher = StandardTestDispatcher(testScheduler)
        val local = FakeLocalDataSource()
        val packages = FakeInstalledPackageDataSource(emptyMap())
        val repo = DefaultManagedAppsRepository(local, packages, TestScope(dispatcher), dispatcher)

        val request = IncomingInstallRequest(
            requestId = "req-fail",
            packageName = "com.example.bad",
            appLabel = "Bad App",
            versionName = "1.0.0",
            versionCode = 1,
            fileSizeBytes = 512,
            sha256 = "b".repeat(64),
            hostName = "WORKSTATION",
            timeoutSeconds = 60,
            requestedAtUtc = "2026-12-29T10:00:00Z"
        )

        repo.recordDeployment(request, CompleteInstallPayload(false, "INSTALL_FAILED_UPDATE_INCOMPATIBLE", "2026-12-29T10:00:02Z"))

        assertTrue(repo.managedAppsStream.first().isEmpty())
        val history = repo.observeHistory("com.example.bad").first()
        assertEquals(1, history.size)
        assertEquals("failed", history[0].outcome)
        assertFalse(repo.isPackageInstalledSync("com.example.bad"))
    }

    @OptIn(ExperimentalCoroutinesApi::class)
    @Test
    fun managedAppsStream_reEmitsWhenPackageUninstalledExternally() = runTest {
        val dispatcher = StandardTestDispatcher(testScheduler)
        val local = FakeLocalDataSource()
        val packages = FakeInstalledPackageDataSource(
            installed = mutableMapOf(
                "com.example.demo" to InstalledPackageSnapshot("com.example.demo", "Demo App", "1.0.0", 1)
            )
        )
        val repo = DefaultManagedAppsRepository(local, packages, TestScope(dispatcher), dispatcher)

        val request = IncomingInstallRequest(
            requestId = "req-uninstall",
            packageName = "com.example.demo",
            appLabel = "Demo App",
            versionName = "1.0.0",
            versionCode = 1,
            fileSizeBytes = 1024,
            sha256 = "c".repeat(64),
            hostName = "WORKSTATION",
            timeoutSeconds = 60,
            requestedAtUtc = "2026-12-29T10:00:00Z"
        )
        repo.recordDeployment(request, CompleteInstallPayload(true, "Success", "2026-12-29T10:00:02Z"))

        val emissions = mutableListOf<List<com.quartztech.fastdeploy.data.model.ManagedApp>>()
        val collectJob = launch(dispatcher) {
            repo.managedAppsStream.collect { emissions.add(it) }
        }
        advanceUntilIdle()
        assertTrue(emissions.isNotEmpty())
        assertTrue(emissions.last().single().isCurrentlyInstalled)

        // Simulate external uninstall without touching Room table
        packages.packages.remove("com.example.demo")
        // Trigger refresh hook if implemented
        ManagedAppsRepository::class.java.methods
            .firstOrNull { it.name == "refreshInstalledStatus" && it.parameterCount == 0 }
            ?.invoke(repo)
        advanceUntilIdle()

        assertFalse(
            "managedAppsStream should re-emit with isCurrentlyInstalled == false after external uninstall",
            emissions.last().single().isCurrentlyInstalled
        )
        collectJob.cancel()
    }

    private class FakeLocalDataSource : ManagedAppLocalDataSource {
        private val apps = MutableStateFlow<List<ManagedAppEntity>>(emptyList())
        private val history = MutableStateFlow<List<DeployHistoryEntity>>(emptyList())

        override fun observeAllApps(): Flow<List<ManagedAppEntity>> = apps
        override fun observeHistory(packageName: String): Flow<List<DeployHistoryEntity>> =
            history.map { list -> list.filter { it.packageName == packageName } }

        override suspend fun getApp(packageName: String): ManagedAppEntity? =
            apps.value.firstOrNull { it.packageName == packageName }

        override suspend fun upsertApp(app: ManagedAppEntity) {
            apps.value = apps.value.filterNot { it.packageName == app.packageName } + app
        }

        override suspend fun deleteApp(packageName: String) {
            apps.value = apps.value.filterNot { it.packageName == packageName }
        }

        override suspend fun insertHistory(entry: DeployHistoryEntity) {
            history.value = history.value + entry.copy(id = (history.value.size + 1).toLong())
        }
    }

    private class FakeInstalledPackageDataSource(
        installed: Map<String, InstalledPackageSnapshot>
    ) : InstalledPackageDataSource {
        val packages: MutableMap<String, InstalledPackageSnapshot> = installed.toMutableMap()
        override suspend fun getInstalledPackage(packageName: String): InstalledPackageSnapshot? = packages[packageName]
        override fun isPackageInstalledSync(packageName: String): Boolean = packages.containsKey(packageName)
    }
}
