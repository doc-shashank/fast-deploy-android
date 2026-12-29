package com.quartztech.fastdeploy.bridge

enum class ApprovalStatus(val wireValue: String) {
    PENDING("pending"),
    APPROVED("approved"),
    DENIED("denied"),
    CANCELLED("cancelled")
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
    val requestedAtUtc: String
)

data class CompleteInstallPayload(
    val success: Boolean,
    val adbOutput: String,
    val installedAtUtc: String
)

sealed interface ActiveDeployUiState {
    data object Idle : ActiveDeployUiState

    data class AwaitingConfirmation(
        val request: IncomingInstallRequest,
        val isUpgrade: Boolean,
        val receivedAtEpochMs: Long
    ) : ActiveDeployUiState

    data class Installing(
        val request: IncomingInstallRequest
    ) : ActiveDeployUiState

    data class Completed(
        val request: IncomingInstallRequest,
        val success: Boolean,
        val message: String
    ) : ActiveDeployUiState
}
