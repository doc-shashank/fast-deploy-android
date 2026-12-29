package com.quartztech.fastdeploy.data.repository

import com.quartztech.fastdeploy.data.model.ActiveDeployState
import com.quartztech.fastdeploy.data.model.AppSettings
import com.quartztech.fastdeploy.data.model.ApprovalStatus
import com.quartztech.fastdeploy.data.model.BridgeRequestAction
import com.quartztech.fastdeploy.data.model.CompleteInstallPayload
import com.quartztech.fastdeploy.data.model.DeployHistoryEntry
import com.quartztech.fastdeploy.data.model.IncomingInstallRequest
import com.quartztech.fastdeploy.data.model.ManagedApp
import com.quartztech.fastdeploy.data.source.bridge.LocalBridgeServer
import com.quartztech.fastdeploy.data.source.notifications.InstallNotificationDataSource
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.emptyFlow
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class DeployBridgeRepositoryTest {

    private fun sampleRequest(id: String = "req-1", timeoutSeconds: Int = 10) = IncomingInstallRequest(
        requestId = id,
        packageName = "com.example.demo",
        appLabel = "Demo App",
        versionName = "1.0.0",
        versionCode = 1,
        fileSizeBytes = 1024,
        sha256 = "a".repeat(64),
        hostName = "TEST-PC",
        timeoutSeconds = timeoutSeconds,
        requestedAtUtc = "2026-12-29T10:00:00Z"
    )

    private fun stopInternalServer(repo: DefaultDeployBridgeRepository) {
        val field = DefaultDeployBridgeRepository::class.java.getDeclaredField("server")
        field.isAccessible = true
        (field.get(repo) as LocalBridgeServer).stop()
    }

    @Test
    fun activateSession_cancelsPriorIdleShutdownSoNewSessionStaysAlive() = runTest {
        val dispatcher = StandardTestDispatcher(testScheduler)
        val externalScope = TestScope(dispatcher)
        val repo = DefaultDeployBridgeRepository(
            managedAppsRepository = FakeManagedAppsRepository(),
            settingsRepository = FakeSettingsRepository(),
            notifications = FakeNotificationDataSource(),
            externalScope = externalScope,
            ioDispatcher = dispatcher
        )
        try {
            repo.activateSession("tok-1")
            externalScope.runCurrent()
            assertTrue(repo.isListening.value)

            repo.onIncomingRequest(sampleRequest("req-1"))
            repo.onCancelRequest("req-1") // schedules 5s idle shutdown

            // Immediately activate session 2 before 5s elapses
            repo.activateSession("tok-2")
            externalScope.runCurrent()

            // Advance past the 5s window of session 1's shutdown timer
            externalScope.advanceTimeBy(6_000L)
            externalScope.runCurrent()

            assertTrue("Session 2 should still be listening after session 1's 5s idle timer", repo.isListening.value)
            assertEquals("tok-2", repo.expectedToken())
        } finally {
            stopInternalServer(repo)
        }
    }

    @Test
    fun activateSession_sameTokenReplayedAfterCompletion_isIgnored() = runTest {
        val dispatcher = StandardTestDispatcher(testScheduler)
        val externalScope = TestScope(dispatcher)
        val repo = DefaultDeployBridgeRepository(
            managedAppsRepository = FakeManagedAppsRepository(),
            settingsRepository = FakeSettingsRepository(),
            notifications = FakeNotificationDataSource(),
            externalScope = externalScope,
            ioDispatcher = dispatcher
        )
        try {
            repo.activateSession("tok-replay")
            externalScope.runCurrent()
            assertTrue(repo.isListening.value)

            val req = sampleRequest("req-replay")
            repo.onIncomingRequest(req)
            repo.approve(req.requestId)
            repo.onCompleteRequest(req.requestId, CompleteInstallPayload(true, "Success", "2026-12-29T10:00:05Z"))

            // Advance past 8s completion idle shutdown
            externalScope.advanceTimeBy(10_000L)
            externalScope.runCurrent()
            assertFalse(repo.isListening.value)
            assertNull(repo.expectedToken())

            // Simulate config-change replay of the same stale intent token
            repo.activateSession("tok-replay")
            externalScope.runCurrent()

            assertFalse("Replayed stale token must not reactivate bridge", repo.isListening.value)
            assertNull("Replayed stale token must remain ignored", repo.expectedToken())
        } finally {
            stopInternalServer(repo)
        }
    }

    @Test
    fun incomingRequest_withoutCliCancel_autoTimesOutToIdle() = runTest {
        val dispatcher = StandardTestDispatcher(testScheduler)
        val externalScope = TestScope(dispatcher)
        val repo = DefaultDeployBridgeRepository(
            managedAppsRepository = FakeManagedAppsRepository(),
            settingsRepository = FakeSettingsRepository(),
            notifications = FakeNotificationDataSource(),
            externalScope = externalScope,
            ioDispatcher = dispatcher
        )
        try {
            repo.activateSession("tok-timeout")
            externalScope.runCurrent()

            val req = sampleRequest("req-timeout", timeoutSeconds = 10)
            repo.onIncomingRequest(req)
            assertTrue(repo.activeState.value is ActiveDeployState.AwaitingConfirmation)

            // Advance past timeoutSeconds + grace without CLI calling /cancel
            externalScope.advanceTimeBy(15_000L)
            externalScope.runCurrent()

            assertEquals(ActiveDeployState.Idle, repo.activeState.value)
            assertEquals(ApprovalStatus.CANCELLED, repo.getRequestStatus(req.requestId))
        } finally {
            stopInternalServer(repo)
        }
    }

    @Test
    fun approvedRequest_withoutCliComplete_transitionsOutOfInstallingOnTimeoutOrDismiss() = runTest {
        val dispatcher = StandardTestDispatcher(testScheduler)
        val externalScope = TestScope(dispatcher)
        val repo = DefaultDeployBridgeRepository(
            managedAppsRepository = FakeManagedAppsRepository(),
            settingsRepository = FakeSettingsRepository(),
            notifications = FakeNotificationDataSource(),
            externalScope = externalScope,
            ioDispatcher = dispatcher
        )
        try {
            // Case 1: Watchdog timeout leaves Installing state
            repo.activateSession("tok-install-timeout")
            externalScope.runCurrent()
            val req1 = sampleRequest("req-install-1")
            repo.onIncomingRequest(req1)
            repo.approve(req1.requestId)
            assertTrue(repo.activeState.value is ActiveDeployState.Installing)

            externalScope.advanceTimeBy(200_000L)
            externalScope.runCurrent()
            assertFalse(
                "Installing state must time out when CLI never calls /complete",
                repo.activeState.value is ActiveDeployState.Installing
            )

            // Case 2: Explicit dismissStalledInstall() leaves Installing state immediately
            repo.activateSession("tok-install-dismiss")
            externalScope.runCurrent()
            val req2 = sampleRequest("req-install-2")
            repo.onIncomingRequest(req2)
            repo.approve(req2.requestId)
            assertTrue(repo.activeState.value is ActiveDeployState.Installing)

            val dismissMethod = DeployBridgeRepository::class.java.methods
                .firstOrNull { it.name == "dismissStalledInstall" && it.parameterCount == 0 }
            assertNotNull("DeployBridgeRepository must expose dismissStalledInstall()", dismissMethod)
            dismissMethod!!.invoke(repo)

            assertEquals(ActiveDeployState.Idle, repo.activeState.value)
        } finally {
            stopInternalServer(repo)
        }
    }

    @Test
    fun completedRequests_evictStaleEntriesFromMemory() = runTest {
        val dispatcher = StandardTestDispatcher(testScheduler)
        val externalScope = TestScope(dispatcher)
        val repo = DefaultDeployBridgeRepository(
            managedAppsRepository = FakeManagedAppsRepository(),
            settingsRepository = FakeSettingsRepository(),
            notifications = FakeNotificationDataSource(),
            externalScope = externalScope,
            ioDispatcher = dispatcher
        )
        try {
            repo.activateSession("tok-evict")
            externalScope.runCurrent()

            for (i in 1..50) {
                val req = sampleRequest("req-$i")
                repo.onIncomingRequest(req)
                repo.approve(req.requestId)
                repo.onCompleteRequest(req.requestId, CompleteInstallPayload(true, "Success", "2026-12-29T10:00:00Z"))
            }
            externalScope.runCurrent()

            val requestsField = DefaultDeployBridgeRepository::class.java.getDeclaredField("requests").apply { isAccessible = true }
            val statusesField = DefaultDeployBridgeRepository::class.java.getDeclaredField("statuses").apply { isAccessible = true }
            val requestsMap = requestsField.get(repo) as Map<*, *>
            val statusesMap = statusesField.get(repo) as Map<*, *>

            assertTrue("Completed requests should be evicted from memory, but found ${requestsMap.size}", requestsMap.isEmpty())
            assertTrue("Statuses map should be bounded (<= 32), but found ${statusesMap.size}", statusesMap.size <= 32)
        } finally {
            stopInternalServer(repo)
        }
    }

    @Test
    fun uninstallAndLogcatApproval_respectAndroidSettings() = runTest {
        val dispatcher = StandardTestDispatcher(testScheduler)
        val externalScope = TestScope(dispatcher)
        val settingsRepo = FakeSettingsRepository()
        val repo = DefaultDeployBridgeRepository(
            managedAppsRepository = FakeManagedAppsRepository(),
            settingsRepository = settingsRepo,
            notifications = FakeNotificationDataSource(),
            externalScope = externalScope,
            ioDispatcher = dispatcher
        )
        try {
            repo.activateSession("tok-settings")
            externalScope.runCurrent()

            // Default: uninstall requires approval (ON), logcat does not (OFF)
            val uninstPrompt = sampleRequest("u-1").copy(action = BridgeRequestAction.UNINSTALL)
            assertEquals(ApprovalStatus.PENDING, repo.onIncomingRequest(uninstPrompt))
            val awaiting = repo.activeState.value as ActiveDeployState.AwaitingConfirmation
            assertFalse("Unmanaged package should be flagged isManagedApp=false", awaiting.isManagedApp)
            repo.deny("u-1")

            val logcatAuto = sampleRequest("l-1").copy(action = BridgeRequestAction.LOGCAT)
            assertEquals(ApprovalStatus.APPROVED, repo.onIncomingRequest(logcatAuto))
            assertEquals(ActiveDeployState.Idle, repo.activeState.value)

            // Flip both settings
            settingsRepo.setRequireUninstallApproval(false)
            settingsRepo.setRequireLogcatApproval(true)

            val uninstAuto = sampleRequest("u-2").copy(action = BridgeRequestAction.UNINSTALL)
            assertEquals(ApprovalStatus.APPROVED, repo.onIncomingRequest(uninstAuto))
            assertEquals(ActiveDeployState.Idle, repo.activeState.value)

            val logcatPrompt = sampleRequest("l-2").copy(action = BridgeRequestAction.LOGCAT)
            assertEquals(ApprovalStatus.PENDING, repo.onIncomingRequest(logcatPrompt))
            assertTrue(repo.activeState.value is ActiveDeployState.AwaitingConfirmation)
            repo.approve("l-2")
            assertEquals(ActiveDeployState.Idle, repo.activeState.value)
        } finally {
            stopInternalServer(repo)
        }
    }

    private class FakeSettingsRepository(
        initial: AppSettings = AppSettings()
    ) : SettingsRepository {
        private val flow = MutableStateFlow(initial)
        override val settingsStream: Flow<AppSettings> = flow
        override fun getSettingsSync(): AppSettings = flow.value
        override fun setRequireUninstallApproval(required: Boolean) {
            flow.value = flow.value.copy(requireUninstallApproval = required)
        }
        override fun setRequireLogcatApproval(required: Boolean) {
            flow.value = flow.value.copy(requireLogcatApproval = required)
        }
    }

    private class FakeManagedAppsRepository : ManagedAppsRepository {
        override val managedAppsStream: Flow<List<ManagedApp>> = emptyFlow()
        override fun observeHistory(packageName: String): Flow<List<DeployHistoryEntry>> = emptyFlow()
        override fun isPackageInstalledSync(packageName: String): Boolean = false
        override suspend fun recordDeployment(request: IncomingInstallRequest, completion: CompleteInstallPayload) {}
        override suspend fun removeRecord(packageName: String) {}
    }

    private class FakeNotificationDataSource : InstallNotificationDataSource {
        override fun ensureChannel() {}
        override fun showIncomingInstallNotification(request: IncomingInstallRequest) {}
        override fun dismissIncomingNotification() {}
    }
}
