package com.quartztech.fastdeploy.ui

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import com.quartztech.fastdeploy.bridge.ActiveDeployUiState
import com.quartztech.fastdeploy.bridge.BridgeCoordinator
import com.quartztech.fastdeploy.data.AppRepository
import com.quartztech.fastdeploy.data.DeployHistoryEntity
import com.quartztech.fastdeploy.data.ManagedAppUiModel
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.flatMapLatest
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch

class MainViewModel(
    private val repository: AppRepository,
    private val bridgeCoordinator: BridgeCoordinator
) : ViewModel() {

    val managedApps: StateFlow<List<ManagedAppUiModel>> = repository.observeManagedApps()
        .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList())

    val activeDeployState: StateFlow<ActiveDeployUiState> = bridgeCoordinator.activeState
    val isBridgeListening: StateFlow<Boolean> = bridgeCoordinator.isListening

    private val _selectedHistoryPackage = MutableStateFlow<String?>(null)
    val selectedHistoryPackage: StateFlow<String?> = _selectedHistoryPackage.asStateFlow()

    @OptIn(ExperimentalCoroutinesApi::class)
    val selectedAppHistory: StateFlow<List<DeployHistoryEntity>> = _selectedHistoryPackage
        .flatMapLatest { pkg ->
            if (pkg == null) flowOf(emptyList()) else repository.observeHistory(pkg)
        }
        .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList())

    fun approveIncoming(requestId: String) = bridgeCoordinator.approve(requestId)
    fun denyIncoming(requestId: String) = bridgeCoordinator.deny(requestId)
    fun dismissCompleted() = bridgeCoordinator.dismissCompleted()

    fun openHistory(packageName: String) {
        _selectedHistoryPackage.value = packageName
    }

    fun closeHistory() {
        _selectedHistoryPackage.value = null
    }

    fun forgetApp(packageName: String) {
        viewModelScope.launch {
            repository.removeRecord(packageName)
        }
    }

    class Factory(
        private val repository: AppRepository,
        private val bridgeCoordinator: BridgeCoordinator
    ) : ViewModelProvider.Factory {
        @Suppress("UNCHECKED_CAST")
        override fun <T : ViewModel> create(modelClass: Class<T>): T {
            return MainViewModel(repository, bridgeCoordinator) as T
        }
    }
}
