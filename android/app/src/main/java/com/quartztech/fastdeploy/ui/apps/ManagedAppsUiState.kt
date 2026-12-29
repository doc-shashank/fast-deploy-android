package com.quartztech.fastdeploy.ui.apps

import com.quartztech.fastdeploy.data.model.ActiveDeployState
import com.quartztech.fastdeploy.data.model.AppSettings
import com.quartztech.fastdeploy.data.model.DeployHistoryEntry
import com.quartztech.fastdeploy.data.model.ManagedApp

data class UserMessage(
    val id: Long,
    val text: String
)

data class ManagedAppsUiState(
    val isLoading: Boolean = true,
    val apps: List<ManagedApp> = emptyList(),
    val activeDeployState: ActiveDeployState = ActiveDeployState.Idle,
    val isBridgeListening: Boolean = false,
    val settings: AppSettings = AppSettings(),
    val selectedHistoryPackage: String? = null,
    val selectedAppHistory: List<DeployHistoryEntry> = emptyList(),
    val userMessages: List<UserMessage> = emptyList()
)
