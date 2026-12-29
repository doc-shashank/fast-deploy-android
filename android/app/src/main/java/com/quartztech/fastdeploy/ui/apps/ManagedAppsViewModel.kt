package com.quartztech.fastdeploy.ui.apps

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.quartztech.fastdeploy.data.repository.DeployBridgeRepository
import com.quartztech.fastdeploy.data.repository.ManagedAppsRepository
import com.quartztech.fastdeploy.data.repository.SettingsRepository
import dagger.hilt.android.lifecycle.HiltViewModel
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.flatMapLatest
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.util.UUID
import javax.inject.Inject

@HiltViewModel
class ManagedAppsViewModel @Inject constructor(
    private val managedAppsRepository: ManagedAppsRepository,
    private val deployBridgeRepository: DeployBridgeRepository,
    private val settingsRepository: SettingsRepository
) : ViewModel() {

    private val _selectedHistoryPackage = MutableStateFlow<String?>(null)
    private val _userMessages = MutableStateFlow<List<UserMessage>>(emptyList())

    @OptIn(ExperimentalCoroutinesApi::class)
    private val selectedAppHistoryFlow = _selectedHistoryPackage.flatMapLatest { pkg ->
        if (pkg == null) flowOf(emptyList()) else managedAppsRepository.observeHistory(pkg)
    }

    private val historyPairFlow = combine(
        _selectedHistoryPackage,
        selectedAppHistoryFlow
    ) { pkg, history -> pkg to history }

    private val bridgeStateFlow = combine(
        deployBridgeRepository.activeState,
        deployBridgeRepository.isListening,
        settingsRepository.settingsStream
    ) { activeDeploy, isListening, settings ->
        Triple(activeDeploy, isListening, settings)
    }

    val uiState: StateFlow<ManagedAppsUiState> = combine(
        managedAppsRepository.managedAppsStream,
        bridgeStateFlow,
        historyPairFlow,
        _userMessages
    ) { apps, bridgeTriple, historyPair, messages ->
        ManagedAppsUiState(
            isLoading = false,
            apps = apps,
            activeDeployState = bridgeTriple.first,
            isBridgeListening = bridgeTriple.second,
            settings = bridgeTriple.third,
            selectedHistoryPackage = historyPair.first,
            selectedAppHistory = historyPair.second,
            userMessages = messages
        )
    }.stateIn(
        scope = viewModelScope,
        started = SharingStarted.WhileSubscribed(5_000),
        initialValue = ManagedAppsUiState(isLoading = true)
    )

    fun activateBridgeSession(token: String) {
        deployBridgeRepository.activateSession(token)
    }

    fun approveIncoming(requestId: String) {
        deployBridgeRepository.approve(requestId)
    }

    fun denyIncoming(requestId: String) {
        deployBridgeRepository.deny(requestId)
        enqueueMessage("Installation request denied.")
    }

    fun dismissCompleted() {
        deployBridgeRepository.dismissCompleted()
    }

    fun dismissStalledInstall() {
        deployBridgeRepository.dismissStalledInstall()
    }

    fun setRequireUninstallApproval(required: Boolean) {
        settingsRepository.setRequireUninstallApproval(required)
    }

    fun setRequireLogcatApproval(required: Boolean) {
        settingsRepository.setRequireLogcatApproval(required)
    }

    fun refreshInstalledApps() {
        managedAppsRepository.refreshInstalledStatus()
    }

    fun openHistory(packageName: String) {
        _selectedHistoryPackage.value = packageName
    }

    fun closeHistory() {
        _selectedHistoryPackage.value = null
    }

    fun forgetApp(packageName: String) {
        viewModelScope.launch {
            runCatching { managedAppsRepository.removeRecord(packageName) }
                .onSuccess { enqueueMessage("Removed $packageName from FastDeploy list.") }
                .onFailure { err -> enqueueMessage(err.message ?: "Failed to remove record.") }
        }
    }

    fun onMessageShown(messageId: Long) {
        _userMessages.update { current -> current.filterNot { it.id == messageId } }
    }

    private fun enqueueMessage(text: String) {
        _userMessages.update { current ->
            current + UserMessage(
                id = UUID.randomUUID().mostSignificantBits,
                text = text
            )
        }
    }
}
