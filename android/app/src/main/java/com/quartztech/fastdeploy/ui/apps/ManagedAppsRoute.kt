package com.quartztech.fastdeploy.ui.apps

import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle

@Composable
fun ManagedAppsRoute(
    onLaunchApp: (String) -> Unit,
    onUninstallApp: (String) -> Unit,
    onOpenDeveloperOptions: () -> Unit,
    modifier: Modifier = Modifier,
    viewModel: ManagedAppsViewModel = hiltViewModel()
) {
    val uiState by viewModel.uiState.collectAsStateWithLifecycle()

    LifecycleResumeEffect(Unit) {
        viewModel.refreshInstalledApps()
        onPauseOrDispose {}
    }

    ManagedAppsScreen(
        uiState = uiState,
        onLaunchApp = onLaunchApp,
        onUninstallApp = onUninstallApp,
        onOpenDeveloperOptions = onOpenDeveloperOptions,
        onOpenHistory = viewModel::openHistory,
        onCloseHistory = viewModel::closeHistory,
        onForgetApp = viewModel::forgetApp,
        onApproveIncoming = viewModel::approveIncoming,
        onDenyIncoming = viewModel::denyIncoming,
        onDismissCompleted = viewModel::dismissCompleted,
        onDismissStalledInstall = viewModel::dismissStalledInstall,
        onRequireUninstallApprovalChange = viewModel::setRequireUninstallApproval,
        onRequireLogcatApprovalChange = viewModel::setRequireLogcatApproval,
        onMessageShown = viewModel::onMessageShown,
        modifier = modifier
    )
}
