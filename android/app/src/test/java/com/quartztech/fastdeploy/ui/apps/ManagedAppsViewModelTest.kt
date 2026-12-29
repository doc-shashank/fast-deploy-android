package com.quartztech.fastdeploy.ui.apps

import com.quartztech.fastdeploy.data.model.ActiveDeployState
import com.quartztech.fastdeploy.data.model.AppSettings
import com.quartztech.fastdeploy.data.model.CompleteInstallPayload
import com.quartztech.fastdeploy.data.model.DeployHistoryEntry
import com.quartztech.fastdeploy.data.model.IncomingInstallRequest
import com.quartztech.fastdeploy.data.model.ManagedApp
import com.quartztech.fastdeploy.data.repository.DeployBridgeRepository
import com.quartztech.fastdeploy.data.repository.ManagedAppsRepository
import com.quartztech.fastdeploy.data.repository.SettingsRepository
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.collect
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class ManagedAppsViewModelTest {

    private val testDispatcher = StandardTestDispatcher()

    @Before
    fun setUp() {
        Dispatchers.setMain(testDispatcher)
    }

    @After
    fun tearDown() {
        Dispatchers.resetMain()
    }

    @Test
    fun uiState_combinesManagedAppsHistoryBridgeAndUserMessages() = runTest(testDispatcher) {
        val sampleApp = ManagedApp(
            packageName = "com.example.demo",
            appLabel = "Demo",
            versionName = "1.0.0",
            versionCode = 1,
            sha256 = "a".repeat(64),
            fileSizeBytes = 2048,
            lastHostName = "DEV-PC",
            lastDeployedAtEpochMs = 1000L,
            deployCount = 1,
            isCurrentlyInstalled = true
        )
        val appsRepo = FakeManagedAppsRepository(listOf(sampleApp))
        val bridgeRepo = FakeDeployBridgeRepository()
        val settingsRepo = FakeSettingsRepository()
        val vm = ManagedAppsViewModel(appsRepo, bridgeRepo, settingsRepo)

        val collectJob = backgroundScope.launch { vm.uiState.collect() }
        advanceUntilIdle()

        assertFalse(vm.uiState.value.isLoading)
        assertEquals(1, vm.uiState.value.apps.size)
        assertFalse(vm.uiState.value.isBridgeListening)

        // Activate bridge session
        vm.activateBridgeSession("nonce-1")
        advanceUntilIdle()
        assertTrue(vm.uiState.value.isBridgeListening)

        // Deny produces a state-driven user message that clears via onMessageShown
        vm.denyIncoming("req-1")
        advanceUntilIdle()
        assertEquals("req-1", bridgeRepo.lastDeniedId)
        val msg = vm.uiState.value.userMessages.single()
        vm.onMessageShown(msg.id)
        advanceUntilIdle()
        assertTrue(vm.uiState.value.userMessages.isEmpty())

        // History open/close
        vm.openHistory("com.example.demo")
        advanceUntilIdle()
        assertEquals("com.example.demo", vm.uiState.value.selectedHistoryPackage)
        vm.closeHistory()
        advanceUntilIdle()
        assertNull(vm.uiState.value.selectedHistoryPackage)

        // Settings defaults and toggles
        assertTrue(vm.uiState.value.settings.requireUninstallApproval)
        assertFalse(vm.uiState.value.settings.requireLogcatApproval)
        vm.setRequireUninstallApproval(false)
        vm.setRequireLogcatApproval(true)
        advanceUntilIdle()
        assertFalse(vm.uiState.value.settings.requireUninstallApproval)
        assertTrue(vm.uiState.value.settings.requireLogcatApproval)

        collectJob.cancel()
    }

    private class FakeSettingsRepository : SettingsRepository {
        private val flow = MutableStateFlow(AppSettings())
        override val settingsStream: Flow<AppSettings> = flow
        override fun getSettingsSync(): AppSettings = flow.value
        override fun setRequireUninstallApproval(required: Boolean) {
            flow.value = flow.value.copy(requireUninstallApproval = required)
        }
        override fun setRequireLogcatApproval(required: Boolean) {
            flow.value = flow.value.copy(requireLogcatApproval = required)
        }
    }

    private class FakeManagedAppsRepository(initial: List<ManagedApp>) : ManagedAppsRepository {
        private val apps = MutableStateFlow(initial)
        private val history = MutableStateFlow<List<DeployHistoryEntry>>(emptyList())

        override val managedAppsStream: Flow<List<ManagedApp>> = apps
        override fun observeHistory(packageName: String): Flow<List<DeployHistoryEntry>> =
            history.map { list -> list.filter { it.packageName == packageName } }

        override fun isPackageInstalledSync(packageName: String): Boolean =
            apps.value.any { it.packageName == packageName && it.isCurrentlyInstalled }

        override suspend fun recordDeployment(request: IncomingInstallRequest, completion: CompleteInstallPayload) = Unit
        override suspend fun removeRecord(packageName: String) {
            apps.value = apps.value.filterNot { it.packageName == packageName }
        }
    }

    private class FakeDeployBridgeRepository : DeployBridgeRepository {
        private val _active = MutableStateFlow<ActiveDeployState>(ActiveDeployState.Idle)
        private val _listening = MutableStateFlow(false)
        var lastDeniedId: String? = null

        override val activeState: StateFlow<ActiveDeployState> = _active.asStateFlow()
        override val isListening: StateFlow<Boolean> = _listening.asStateFlow()

        override fun activateSession(token: String) {
            _listening.value = true
        }
        override fun approve(requestId: String) = Unit
        override fun deny(requestId: String) {
            lastDeniedId = requestId
        }
        override fun dismissCompleted() {
            _active.value = ActiveDeployState.Idle
        }
        override fun dismissStalledInstall() {
            _active.value = ActiveDeployState.Idle
        }
    }
}
