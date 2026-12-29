package com.quartztech.fastdeploy.ui.apps

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.CheckCircle
import androidx.compose.material.icons.outlined.DeleteOutline
import androidx.compose.material.icons.outlined.ErrorOutline
import androidx.compose.material.icons.outlined.Terminal
import androidx.compose.material.icons.outlined.VerifiedUser
import androidx.compose.material.icons.outlined.WarningAmber
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.quartztech.fastdeploy.data.model.ActiveDeployState
import com.quartztech.fastdeploy.data.model.BridgeRequestAction
import kotlinx.coroutines.delay
import java.util.Locale

@Composable
fun ConfirmInstallDialog(
    state: ActiveDeployState,
    onApprove: (String) -> Unit,
    onDeny: (String) -> Unit,
    onDismissCompleted: () -> Unit,
    onDismissStalledInstall: () -> Unit
) {
    Dialog(
        onDismissRequest = {
            if (state is ActiveDeployState.Completed) onDismissCompleted()
        },
        properties = DialogProperties(
            dismissOnBackPress = state is ActiveDeployState.Completed,
            dismissOnClickOutside = state is ActiveDeployState.Completed,
            usePlatformDefaultWidth = false
        )
    ) {
        Surface(
            shape = RoundedCornerShape(24.dp),
            color = MaterialTheme.colorScheme.surface,
            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline.copy(alpha = 0.5f)),
            tonalElevation = 6.dp,
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 20.dp)
        ) {
            when (state) {
                is ActiveDeployState.AwaitingConfirmation -> AwaitingConfirmationContent(
                    state = state,
                    onApprove = { onApprove(state.request.requestId) },
                    onDeny = { onDeny(state.request.requestId) }
                )

                is ActiveDeployState.Installing -> InstallingContent(state, onDismissStalledInstall)
                is ActiveDeployState.Completed -> CompletedContent(state, onDismissCompleted)
                ActiveDeployState.Idle -> Unit
            }
        }
    }
}

@Composable
private fun AwaitingConfirmationContent(
    state: ActiveDeployState.AwaitingConfirmation,
    onApprove: () -> Unit,
    onDeny: () -> Unit
) {
    val req = state.request
    var nowMs by remember(req.requestId) { mutableLongStateOf(System.currentTimeMillis()) }
    val totalMs = (req.timeoutSeconds.coerceAtLeast(1)) * 1000L

    LaunchedEffect(req.requestId) {
        while (true) {
            nowMs = System.currentTimeMillis()
            if (nowMs - state.receivedAtEpochMs >= totalMs) break
            delay(250)
        }
    }

    val elapsedMs = (nowMs - state.receivedAtEpochMs).coerceIn(0L, totalMs)
    val remainingFraction = 1f - (elapsedMs.toFloat() / totalMs.toFloat())
    val remainingSec = ((totalMs - elapsedMs) / 1000L).coerceAtLeast(0L)

    val isUninstall = req.action == BridgeRequestAction.UNINSTALL
    val isLogcat = req.action == BridgeRequestAction.LOGCAT

    val headerIcon = when (req.action) {
        BridgeRequestAction.UNINSTALL -> Icons.Outlined.DeleteOutline
        BridgeRequestAction.LOGCAT -> Icons.Outlined.Terminal
        BridgeRequestAction.INSTALL -> Icons.Outlined.VerifiedUser
    }
    val headerContainerColor = if (isUninstall) {
        MaterialTheme.colorScheme.errorContainer
    } else {
        MaterialTheme.colorScheme.primaryContainer
    }
    val headerTintColor = if (isUninstall) {
        MaterialTheme.colorScheme.error
    } else {
        MaterialTheme.colorScheme.primary
    }
    val headerTitle = when (req.action) {
        BridgeRequestAction.UNINSTALL -> "Approve App Uninstall"
        BridgeRequestAction.LOGCAT -> "Approve Logcat Access"
        BridgeRequestAction.INSTALL -> if (state.isUpgrade) "Approve App Update" else "Approve New Install"
    }
    val approveLabel = when (req.action) {
        BridgeRequestAction.UNINSTALL -> "Approve & Uninstall"
        BridgeRequestAction.LOGCAT -> "Approve Logcat"
        BridgeRequestAction.INSTALL -> "Approve & Install"
    }

    Column(modifier = Modifier.padding(22.dp)) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            Box(
                modifier = Modifier
                    .size(40.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(headerContainerColor),
                contentAlignment = Alignment.Center
            ) {
                Icon(
                    imageVector = headerIcon,
                    contentDescription = null,
                    tint = headerTintColor
                )
            }
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = headerTitle,
                    style = MaterialTheme.typography.titleMedium
                )
                Text(
                    text = "Requested by ${req.hostName}",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            }
        }

        if (isUninstall && !state.isManagedApp) {
            Spacer(Modifier.height(12.dp))
            Surface(
                shape = RoundedCornerShape(10.dp),
                color = MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.5f),
                border = BorderStroke(1.dp, MaterialTheme.colorScheme.error.copy(alpha = 0.4f)),
                modifier = Modifier.fillMaxWidth()
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Icon(
                        imageVector = Icons.Outlined.WarningAmber,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.error,
                        modifier = Modifier.size(18.dp)
                    )
                    Text(
                        text = "Not installed via FastDeploy",
                        style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.onErrorContainer
                    )
                }
            }
        }

        Spacer(Modifier.height(16.dp))

        Surface(
            shape = RoundedCornerShape(14.dp),
            color = MaterialTheme.colorScheme.surfaceVariant,
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(
                modifier = Modifier.padding(14.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                when (req.action) {
                    BridgeRequestAction.UNINSTALL -> {
                        MetadataRow("App", req.appLabel)
                        MetadataRow("Package", req.packageName, mono = true)
                        MetadataRow("Keep Data", if (req.keepData) "Yes (-k)" else "No (full removal)")
                    }
                    BridgeRequestAction.LOGCAT -> {
                        if (req.packageName.isNotBlank()) {
                            MetadataRow("Package", req.packageName, mono = true)
                        }
                        MetadataRow("Mode", if (req.follow) "Live stream" else "Snapshot")
                        if (req.filterSummary.isNotBlank()) {
                            MetadataRow("Filter", req.filterSummary, mono = true)
                        }
                    }
                    BridgeRequestAction.INSTALL -> {
                        MetadataRow("App", req.appLabel)
                        MetadataRow("Package", req.packageName, mono = true)
                        MetadataRow("Version", "${req.versionName} (${req.versionCode})")
                        MetadataRow("Size", formatBytes(req.fileSizeBytes))
                        MetadataRow("SHA-256", req.sha256.take(16) + "…", mono = true)
                    }
                }
            }
        }

        Spacer(Modifier.height(14.dp))

        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            Text(
                text = "Awaiting decision",
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
            Text(
                text = "${remainingSec}s left",
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.primary
            )
        }
        Spacer(Modifier.height(6.dp))
        LinearProgressIndicator(
            progress = { remainingFraction },
            modifier = Modifier
                .fillMaxWidth()
                .height(4.dp)
                .clip(RoundedCornerShape(999.dp))
        )

        Spacer(Modifier.height(20.dp))

        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            OutlinedButton(
                onClick = onDeny,
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.weight(1f)
            ) {
                Text("Deny")
            }
            Button(
                onClick = onApprove,
                shape = RoundedCornerShape(12.dp),
                colors = if (isUninstall) {
                    ButtonDefaults.buttonColors(
                        containerColor = MaterialTheme.colorScheme.error,
                        contentColor = MaterialTheme.colorScheme.onError
                    )
                } else {
                    ButtonDefaults.buttonColors()
                },
                modifier = Modifier.weight(1.3f)
            ) {
                Text(approveLabel)
            }
        }
    }
}

@Composable
private fun InstallingContent(
    state: ActiveDeployState.Installing,
    onDismissStalled: () -> Unit
) {
    var showDismiss by remember(state.request.requestId) { mutableStateOf(false) }

    LaunchedEffect(state.request.requestId) {
        delay(15_000L)
        showDismiss = true
    }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(28.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        CircularProgressIndicator(modifier = Modifier.size(40.dp), strokeWidth = 3.dp)
        Spacer(Modifier.height(16.dp))
        val isUninstall = state.request.action == BridgeRequestAction.UNINSTALL
        Text(
            text = if (isUninstall) "Uninstalling ${state.request.appLabel}…" else "Installing ${state.request.appLabel}…",
            style = MaterialTheme.typography.titleMedium
        )
        Spacer(Modifier.height(4.dp))
        Text(
            text = if (isUninstall) "Removing package via Wireless ADB" else "Streaming APK over Wireless ADB",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        if (showDismiss) {
            Spacer(Modifier.height(12.dp))
            TextButton(onClick = onDismissStalled) {
                Text("Dismiss")
            }
        }
    }
}

@Composable
private fun CompletedContent(
    state: ActiveDeployState.Completed,
    onDismiss: () -> Unit
) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(24.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        Icon(
            imageVector = if (state.success) Icons.Outlined.CheckCircle else Icons.Outlined.ErrorOutline,
            contentDescription = null,
            tint = if (state.success) MaterialTheme.colorScheme.secondary else MaterialTheme.colorScheme.error,
            modifier = Modifier.size(44.dp)
        )
        Spacer(Modifier.height(12.dp))
        val isUninstall = state.request.action == BridgeRequestAction.UNINSTALL
        Text(
            text = when {
                isUninstall && state.success -> "Uninstall Complete"
                isUninstall -> "Uninstall Failed"
                state.success -> "Deployment Complete"
                else -> "Installation Failed"
            },
            style = MaterialTheme.typography.titleMedium
        )
        Spacer(Modifier.height(6.dp))
        Text(
            text = state.message,
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Spacer(Modifier.height(18.dp))
        Button(
            onClick = onDismiss,
            shape = RoundedCornerShape(12.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Text("Done")
        }
    }
}

@Composable
private fun MetadataRow(label: String, value: String, mono: Boolean = false) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Spacer(Modifier.width(12.dp))
        Text(
            text = value,
            style = if (mono) MaterialTheme.typography.labelMedium else MaterialTheme.typography.bodySmall,
            fontFamily = if (mono) FontFamily.Monospace else null,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
    }
}

private fun formatBytes(bytes: Long): String {
    if (bytes < 1024) return "$bytes B"
    val kb = bytes / 1024.0
    if (kb < 1024) return String.format(Locale.US, "%.1f KB", kb)
    val mb = kb / 1024.0
    return String.format(Locale.US, "%.2f MB", mb)
}
