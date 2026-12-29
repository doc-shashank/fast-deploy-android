package com.quartztech.fastdeploy.data.model

enum class ApprovalStatus(val wireValue: String) {
    PENDING("pending"),
    APPROVED("approved"),
    DENIED("denied"),
    CANCELLED("cancelled")
}

enum class BridgeRequestAction(val wireValue: String) {
    INSTALL("install"),
    UNINSTALL("uninstall"),
    LOGCAT("logcat");

    companion object {
        fun fromWire(value: String?): BridgeRequestAction = when (value?.lowercase()) {
            "uninstall" -> UNINSTALL
            "logcat" -> LOGCAT
            else -> INSTALL
        }
    }
}

data class IncomingInstallRequest(
    val requestId: String,
    val packageName: String,
    val appLabel: String,
    val versionName: String,
    val versionCode: Long,
    val fileSizeBytes: Long,
    val sha256: String,
    val hostName: String,
    val timeoutSeconds: Int,
    val requestedAtUtc: String,
    val action: BridgeRequestAction = BridgeRequestAction.INSTALL,
    val keepData: Boolean = false,
    val filterSummary: String = "",
    val follow: Boolean = false
)

data class CompleteInstallPayload(
    val success: Boolean,
    val adbOutput: String,
    val installedAtUtc: String
)

sealed interface ActiveDeployState {
    data object Idle : ActiveDeployState

    data class AwaitingConfirmation(
        val request: IncomingInstallRequest,
        val isUpgrade: Boolean,
        val receivedAtEpochMs: Long,
        val isManagedApp: Boolean = true
    ) : ActiveDeployState

    data class Installing(
        val request: IncomingInstallRequest
    ) : ActiveDeployState

    data class Completed(
        val request: IncomingInstallRequest,
        val success: Boolean,
        val message: String
    ) : ActiveDeployState
}
