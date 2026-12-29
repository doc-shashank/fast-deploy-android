package com.quartztech.fastdeploy.data.repository

import com.quartztech.fastdeploy.BuildConfig
import com.quartztech.fastdeploy.data.model.ActiveDeployState
import com.quartztech.fastdeploy.data.model.ApprovalStatus
import com.quartztech.fastdeploy.data.model.BridgeRequestAction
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
    fun dismissStalledInstall()
}

internal class DefaultDeployBridgeRepository @Inject constructor(
    private val managedAppsRepository: ManagedAppsRepository,
    private val settingsRepository: SettingsRepository,
    private val notifications: InstallNotificationDataSource,
    @ApplicationScope private val externalScope: CoroutineScope,
    @IoDispatcher private val ioDispatcher: CoroutineDispatcher
) : DeployBridgeRepository, LocalBridgeServer.BridgeRequestHandler {

    private val server = LocalBridgeServer(appVersion = BuildConfig.VERSION_NAME, handler = this)

    @Volatile
    private var activeToken: String? = null
    private val lifecycleLock = Any()
    private var shutdownTimerJob: Job? = null
    private var requestWatchdogJob: Job? = null
    private var shutdownGeneration: Long = 0L
    private val consumedTokens = LinkedHashSet<String>()

    private val statuses = ConcurrentHashMap<String, ApprovalStatus>()
    private val requests = ConcurrentHashMap<String, IncomingInstallRequest>()
    private val statusOrder = ArrayDeque<String>()

    private val _activeState = MutableStateFlow<ActiveDeployState>(ActiveDeployState.Idle)
    override val activeState: StateFlow<ActiveDeployState> = _activeState.asStateFlow()

    private val _isListening = MutableStateFlow(false)
    override val isListening: StateFlow<Boolean> = _isListening.asStateFlow()

    override fun activateSession(token: String) {
        synchronized(lifecycleLock) {
            if (consumedTokens.contains(token)) return
            consumedTokens.add(token)
            while (consumedTokens.size > MAX_CONSUMED_TOKENS) {
                val oldest = consumedTokens.iterator().next()
                consumedTokens.remove(oldest)
            }
            activeToken = token
        }
        scheduleIdleShutdown(delayMs = 5 * 60 * 1000L)
        externalScope.launch(ioDispatcher) {
            try {
                if (!server.isRunning) {
                    server.start()
                }
                _isListening.value = server.isRunning
            } catch (_: Throwable) {
                _isListening.value = server.isRunning
            }
        }
    }

    override fun expectedToken(): String? = activeToken

    override fun onIncomingRequest(request: IncomingInstallRequest): ApprovalStatus {
        val enriched = if (request.action == BridgeRequestAction.UNINSTALL) {
            val liveLabel = managedAppsRepository.getInstalledAppLabelSync(request.packageName)
            if (!liveLabel.isNullOrBlank()) request.copy(appLabel = liveLabel) else request
        } else {
            request
        }

        val settings = settingsRepository.getSettingsSync()
        val requiresApproval = when (enriched.action) {
            BridgeRequestAction.INSTALL -> true
            BridgeRequestAction.UNINSTALL -> settings.requireUninstallApproval
            BridgeRequestAction.LOGCAT -> settings.requireLogcatApproval
        }

        if (!requiresApproval) {
            if (enriched.action == BridgeRequestAction.UNINSTALL) {
                requests[enriched.requestId] = enriched
            }
            recordStatus(enriched.requestId, ApprovalStatus.APPROVED)
            scheduleIdleShutdown(delayMs = 15_000L)
            return ApprovalStatus.APPROVED
        }

        requests[enriched.requestId] = enriched
        recordStatus(enriched.requestId, ApprovalStatus.PENDING)
        val isUpgrade = enriched.action == BridgeRequestAction.INSTALL &&
            managedAppsRepository.isPackageInstalledSync(enriched.packageName)
        val isManagedApp = enriched.action != BridgeRequestAction.UNINSTALL ||
            managedAppsRepository.isManagedAppSync(enriched.packageName)
        _activeState.value = ActiveDeployState.AwaitingConfirmation(
            request = enriched,
            isUpgrade = isUpgrade,
            receivedAtEpochMs = System.currentTimeMillis(),
            isManagedApp = isManagedApp
        )
        notifications.showIncomingInstallNotification(enriched)
        scheduleIdleShutdown(delayMs = (enriched.timeoutSeconds + 180) * 1000L)
        scheduleApprovalWatchdog(enriched)
        return ApprovalStatus.PENDING
    }

    override fun getRequestStatus(requestId: String): ApprovalStatus? = statuses[requestId]

    override fun onCancelRequest(requestId: String): Boolean {
        if (!statuses.containsKey(requestId) && !requests.containsKey(requestId)) {
            return false
        }
        synchronized(lifecycleLock) {
            cancelWatchdogLocked()
        }
        recordStatus(requestId, ApprovalStatus.CANCELLED)
        requests.remove(requestId)
        notifications.dismissIncomingNotification()
        val current = _activeState.value
        if (current is ActiveDeployState.AwaitingConfirmation && current.request.requestId == requestId) {
            _activeState.value = ActiveDeployState.Idle
        }
        scheduleIdleShutdown(delayMs = 5_000L)
        return true
    }

    override fun onCompleteRequest(requestId: String, payload: CompleteInstallPayload) {
        synchronized(lifecycleLock) {
            cancelWatchdogLocked()
        }
        val req = requests.remove(requestId) ?: return
        externalScope.launch(ioDispatcher) {
            when (req.action) {
                BridgeRequestAction.INSTALL -> managedAppsRepository.recordDeployment(req, payload)
                BridgeRequestAction.UNINSTALL -> managedAppsRepository.recordUninstall(req, payload)
                BridgeRequestAction.LOGCAT -> Unit
            }
        }
        notifications.dismissIncomingNotification()
        val wasPrompting = _activeState.value !is ActiveDeployState.Idle
        if (wasPrompting) {
            val doneMessage = when (req.action) {
                BridgeRequestAction.UNINSTALL -> if (payload.success) {
                    "Uninstalled ${req.appLabel}"
                } else {
                    payload.adbOutput.ifBlank { "Uninstallation failed" }
                }
                BridgeRequestAction.LOGCAT -> "Logcat session completed"
                BridgeRequestAction.INSTALL -> if (payload.success) {
                    "Installed ${req.appLabel} (${req.versionName})"
                } else {
                    payload.adbOutput.ifBlank { "Installation failed" }
                }
            }
            _activeState.value = ActiveDeployState.Completed(
                request = req,
                success = payload.success,
                message = doneMessage
            )
        }
        scheduleIdleShutdown(delayMs = 8_000L)
    }

    override fun approve(requestId: String) {
        val req = requests[requestId] ?: return
        recordStatus(requestId, ApprovalStatus.APPROVED)
        notifications.dismissIncomingNotification()
        if (req.action == BridgeRequestAction.LOGCAT) {
            requests.remove(requestId)
            _activeState.value = ActiveDeployState.Idle
            scheduleIdleShutdown(delayMs = 5_000L)
            return
        }
        _activeState.value = ActiveDeployState.Installing(req)
        scheduleInstallWatchdog(req)
    }

    override fun deny(requestId: String) {
        synchronized(lifecycleLock) {
            cancelWatchdogLocked()
        }
        recordStatus(requestId, ApprovalStatus.DENIED)
        requests.remove(requestId)
        notifications.dismissIncomingNotification()
        _activeState.value = ActiveDeployState.Idle
        scheduleIdleShutdown(delayMs = 5_000L)
    }

    override fun dismissCompleted() {
        if (_activeState.value is ActiveDeployState.Completed) {
            _activeState.value = ActiveDeployState.Idle
        }
    }

    override fun dismissStalledInstall() {
        synchronized(lifecycleLock) {
            cancelWatchdogLocked()
        }
        notifications.dismissIncomingNotification()
        val current = _activeState.value
        if (current is ActiveDeployState.Installing) {
            requests.remove(current.request.requestId)
            _activeState.value = ActiveDeployState.Idle
        }
        scheduleIdleShutdown(delayMs = 5_000L)
    }

    private fun scheduleApprovalWatchdog(request: IncomingInstallRequest) {
        val timeoutMs = (request.timeoutSeconds.coerceAtLeast(5) + 3) * 1000L
        synchronized(lifecycleLock) {
            cancelWatchdogLocked()
            requestWatchdogJob = externalScope.launch(ioDispatcher) {
                delay(timeoutMs)
                var timedOut = false
                synchronized(lifecycleLock) {
                    if (statuses[request.requestId] == ApprovalStatus.PENDING) {
                        recordStatusLocked(request.requestId, ApprovalStatus.CANCELLED)
                        requests.remove(request.requestId)
                        notifications.dismissIncomingNotification()
                        val current = _activeState.value
                        if (current is ActiveDeployState.AwaitingConfirmation && current.request.requestId == request.requestId) {
                            _activeState.value = ActiveDeployState.Idle
                        }
                        timedOut = true
                    }
                }
                if (timedOut) {
                    scheduleIdleShutdown(delayMs = 5_000L)
                }
            }
        }
    }

    private fun scheduleInstallWatchdog(request: IncomingInstallRequest) {
        synchronized(lifecycleLock) {
            cancelWatchdogLocked()
            requestWatchdogJob = externalScope.launch(ioDispatcher) {
                delay(INSTALL_WATCHDOG_MS)
                var timedOut = false
                synchronized(lifecycleLock) {
                    val current = _activeState.value
                    if (current is ActiveDeployState.Installing && current.request.requestId == request.requestId) {
                        requests.remove(request.requestId)
                        _activeState.value = ActiveDeployState.Completed(
                            request = request,
                            success = false,
                            message = "Timed out waiting for FastDeploy CLI to report installation result."
                        )
                        timedOut = true
                    }
                }
                if (timedOut) {
                    scheduleIdleShutdown(delayMs = 8_000L)
                }
            }
        }
    }

    private fun recordStatus(requestId: String, status: ApprovalStatus) {
        synchronized(lifecycleLock) {
            recordStatusLocked(requestId, status)
        }
    }

    private fun recordStatusLocked(requestId: String, status: ApprovalStatus) {
        val isNew = !statuses.containsKey(requestId)
        statuses[requestId] = status
        if (isNew) {
            statusOrder.addLast(requestId)
            while (statusOrder.size > MAX_STATUS_HISTORY) {
                val oldest = statusOrder.removeFirst()
                statuses.remove(oldest)
            }
        }
    }

    private fun cancelWatchdogLocked() {
        requestWatchdogJob?.cancel()
        requestWatchdogJob = null
    }

    companion object {
        private const val MAX_CONSUMED_TOKENS = 32
        private const val MAX_STATUS_HISTORY = 32
        private const val INSTALL_WATCHDOG_MS = 195_000L
    }

    private fun scheduleIdleShutdown(delayMs: Long) {
        val gen: Long
        synchronized(lifecycleLock) {
            shutdownTimerJob?.cancel()
            shutdownGeneration += 1L
            gen = shutdownGeneration
            shutdownTimerJob = externalScope.launch(ioDispatcher) {
                delay(delayMs)
                synchronized(lifecycleLock) {
                    if (gen != shutdownGeneration) return@synchronized
                    server.stop()
                    activeToken = null
                    _isListening.value = false
                }
            }
        }
    }
}
