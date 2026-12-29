package com.quartztech.fastdeploy.data.repository

import com.quartztech.fastdeploy.BuildConfig
import com.quartztech.fastdeploy.data.model.ActiveDeployState
import com.quartztech.fastdeploy.data.model.ApprovalStatus
import com.quartztech.fastdeploy.data.model.CompleteInstallPayload
import com.quartztech.fastdeploy.data.model.IncomingInstallRequest
import com.quartztech.fastdeploy.data.source.bridge.LocalBridgeServer
import com.quartztech.fastdeploy.data.source.notifications.InstallNotificationDataSource
import com.quartztech.fastdeploy.di.ApplicationScope
import com.quartztech.fastdeploy.di.IoDispatcher
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.util.concurrent.ConcurrentHashMap
import javax.inject.Inject

interface DeployBridgeRepository {
    val activeState: StateFlow<ActiveDeployState>
    val isListening: StateFlow<Boolean>
    fun activateSession(token: String)
    fun approve(requestId: String)
    fun deny(requestId: String)
    fun dismissCompleted()
}

internal class DefaultDeployBridgeRepository @Inject constructor(
    private val managedAppsRepository: ManagedAppsRepository,
    private val notifications: InstallNotificationDataSource,
    @ApplicationScope private val externalScope: CoroutineScope,
    @IoDispatcher private val ioDispatcher: CoroutineDispatcher
) : DeployBridgeRepository, LocalBridgeServer.BridgeRequestHandler {

    private val server = LocalBridgeServer(appVersion = BuildConfig.VERSION_NAME, handler = this)

    @Volatile
    private var activeToken: String? = null
    private var shutdownTimerJob: Job? = null

    private val statuses = ConcurrentHashMap<String, ApprovalStatus>()
    private val requests = ConcurrentHashMap<String, IncomingInstallRequest>()

    private val _activeState = MutableStateFlow<ActiveDeployState>(ActiveDeployState.Idle)
    override val activeState: StateFlow<ActiveDeployState> = _activeState.asStateFlow()

    private val _isListening = MutableStateFlow(false)
    override val isListening: StateFlow<Boolean> = _isListening.asStateFlow()

    override fun activateSession(token: String) {
        activeToken = token
        externalScope.launch(ioDispatcher) {
            if (!server.isRunning) {
                server.start()
                _isListening.value = true
            }
        }
        scheduleIdleShutdown(delayMs = 5 * 60 * 1000L)
    }

    override fun expectedToken(): String? = activeToken

    override fun onIncomingRequest(request: IncomingInstallRequest) {
        requests[request.requestId] = request
        statuses[request.requestId] = ApprovalStatus.PENDING
        val isUpgrade = managedAppsRepository.isPackageInstalledSync(request.packageName)
        _activeState.value = ActiveDeployState.AwaitingConfirmation(
            request = request,
            isUpgrade = isUpgrade,
            receivedAtEpochMs = System.currentTimeMillis()
        )
        notifications.showIncomingInstallNotification(request)
        scheduleIdleShutdown(delayMs = (request.timeoutSeconds + 180) * 1000L)
    }

    override fun getRequestStatus(requestId: String): ApprovalStatus? = statuses[requestId]

    override fun onCancelRequest(requestId: String) {
        statuses[requestId] = ApprovalStatus.CANCELLED
        notifications.dismissIncomingNotification()
        val current = _activeState.value
        if (current is ActiveDeployState.AwaitingConfirmation && current.request.requestId == requestId) {
            _activeState.value = ActiveDeployState.Idle
        }
        scheduleIdleShutdown(delayMs = 5_000L)
    }

    override fun onCompleteRequest(requestId: String, payload: CompleteInstallPayload) {
        val req = requests[requestId] ?: return
        externalScope.launch(ioDispatcher) {
            managedAppsRepository.recordDeployment(req, payload)
        }
        notifications.dismissIncomingNotification()
        _activeState.value = ActiveDeployState.Completed(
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

    override fun approve(requestId: String) {
        val req = requests[requestId] ?: return
        statuses[requestId] = ApprovalStatus.APPROVED
        notifications.dismissIncomingNotification()
        _activeState.value = ActiveDeployState.Installing(req)
    }

    override fun deny(requestId: String) {
        statuses[requestId] = ApprovalStatus.DENIED
        notifications.dismissIncomingNotification()
        _activeState.value = ActiveDeployState.Idle
        scheduleIdleShutdown(delayMs = 5_000L)
    }

    override fun dismissCompleted() {
        if (_activeState.value is ActiveDeployState.Completed) {
            _activeState.value = ActiveDeployState.Idle
        }
    }

    private fun scheduleIdleShutdown(delayMs: Long) {
        shutdownTimerJob?.cancel()
        shutdownTimerJob = externalScope.launch(ioDispatcher) {
            delay(delayMs)
            server.stop()
            activeToken = null
            _isListening.value = false
        }
    }
}
