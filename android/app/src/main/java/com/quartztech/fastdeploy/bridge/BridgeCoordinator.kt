package com.quartztech.fastdeploy.bridge

import com.quartztech.fastdeploy.data.AppRepository
import com.quartztech.fastdeploy.notifications.InstallNotificationHelper
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.util.concurrent.ConcurrentHashMap

class BridgeCoordinator(
    private val repository: AppRepository,
    private val notifications: InstallNotificationHelper,
    private val appVersion: String = "0.0.1"
) : LocalBridgeServer.BridgeRequestHandler {

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val server = LocalBridgeServer(appVersion = appVersion, handler = this)

    @Volatile
    private var activeToken: String? = null
    private var shutdownTimerJob: Job? = null

    private val statuses = ConcurrentHashMap<String, ApprovalStatus>()
    private val requests = ConcurrentHashMap<String, IncomingInstallRequest>()

    private val _activeState = MutableStateFlow<ActiveDeployUiState>(ActiveDeployUiState.Idle)
    val activeState: StateFlow<ActiveDeployUiState> = _activeState.asStateFlow()

    private val _isListening = MutableStateFlow(false)
    val isListening: StateFlow<Boolean> = _isListening.asStateFlow()

    fun activateSession(token: String) {
        activeToken = token
        if (!server.isRunning) {
            server.start()
            _isListening.value = true
        }
        scheduleIdleShutdown(delayMs = 5 * 60 * 1000L)
    }

    override fun expectedToken(): String? = activeToken

    override fun onIncomingRequest(request: IncomingInstallRequest) {
        requests[request.requestId] = request
        statuses[request.requestId] = ApprovalStatus.PENDING
        val isUpgrade = repository.isPackageCurrentlyInstalled(request.packageName)
        _activeState.value = ActiveDeployUiState.AwaitingConfirmation(
            request = request,
            isUpgrade = isUpgrade,
            receivedAtEpochMs = System.currentTimeMillis()
        )
        notifications.showIncomingInstallNotification(request)
        scheduleIdleShutdown(delayMs = (request.timeoutSeconds + 180) * 1000L)
    }

    override fun getRequestStatus(requestId: String): ApprovalStatus? {
        return statuses[requestId]
    }

    override fun onCancelRequest(requestId: String) {
        statuses[requestId] = ApprovalStatus.CANCELLED
        notifications.dismissIncomingNotification()
        val current = _activeState.value
        if (current is ActiveDeployUiState.AwaitingConfirmation && current.request.requestId == requestId) {
            _activeState.value = ActiveDeployUiState.Idle
        }
        scheduleIdleShutdown(delayMs = 5_000L)
    }

    override fun onCompleteRequest(requestId: String, payload: CompleteInstallPayload) {
        val req = requests[requestId] ?: return
        scope.launch {
            repository.recordDeployment(req, payload)
        }
        notifications.dismissIncomingNotification()
        _activeState.value = ActiveDeployUiState.Completed(
            request = req,
            success = payload.success,
            message = if (payload.success) {
                "Installed ${req.appLabel} (${req.versionName})"
            } else {
                payload.adbOutput.ifBlank { "Installation failed" }
            }
        )
        scheduleIdleShutdown(delayMs = 8_000L)
    }

    fun approve(requestId: String) {
        val req = requests[requestId] ?: return
        statuses[requestId] = ApprovalStatus.APPROVED
        notifications.dismissIncomingNotification()
        _activeState.value = ActiveDeployUiState.Installing(req)
    }

    fun deny(requestId: String) {
        statuses[requestId] = ApprovalStatus.DENIED
        notifications.dismissIncomingNotification()
        _activeState.value = ActiveDeployUiState.Idle
        scheduleIdleShutdown(delayMs = 5_000L)
    }

    fun dismissCompleted() {
        if (_activeState.value is ActiveDeployUiState.Completed) {
            _activeState.value = ActiveDeployUiState.Idle
        }
    }

    private fun scheduleIdleShutdown(delayMs: Long) {
        shutdownTimerJob?.cancel()
        shutdownTimerJob = scope.launch {
            delay(delayMs)
            server.stop()
            activeToken = null
            _isListening.value = false
        }
    }
}
