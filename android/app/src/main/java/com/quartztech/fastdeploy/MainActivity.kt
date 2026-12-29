package com.quartztech.fastdeploy

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.core.content.ContextCompat
import com.quartztech.fastdeploy.ui.apps.ManagedAppsRoute
import com.quartztech.fastdeploy.ui.apps.ManagedAppsViewModel
import com.quartztech.fastdeploy.ui.theme.FastDeployTheme
import dagger.hilt.android.AndroidEntryPoint

@AndroidEntryPoint
class MainActivity : ComponentActivity() {

    private val viewModel: ManagedAppsViewModel by viewModels()

    private val notificationPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { /* optional */ }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        requestNotificationPermissionIfNeeded()
        if (savedInstanceState == null) {
            handleIncomingIntent(intent)
        }

        setContent {
            FastDeployTheme {
                ManagedAppsRoute(
                    viewModel = viewModel,
                    onLaunchApp = ::launchManagedApp,
                    onUninstallApp = ::requestUninstallApp,
                    onOpenDeveloperOptions = ::openDeveloperOptions
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleIncomingIntent(intent)
    }

    private fun handleIncomingIntent(intent: Intent?) {
        if (intent == null) return
        val action = intent.getStringExtra(EXTRA_ACTION)
        val token = intent.getStringExtra(EXTRA_TOKEN)
        intent.removeExtra(EXTRA_ACTION)
        intent.removeExtra(EXTRA_TOKEN)
        if (action == ACTION_CONFIRM_INSTALL && !token.isNullOrBlank()) {
            viewModel.activateBridgeSession(token)
        }
    }

    private fun launchManagedApp(packageName: String) {
        val launchIntent = packageManager.getLaunchIntentForPackage(packageName) ?: return
        launchIntent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        startActivity(launchIntent)
    }

    private fun requestUninstallApp(packageName: String) {
        val uninstallIntent = Intent(Intent.ACTION_DELETE).apply {
            data = Uri.parse("package:$packageName")
        }
        startActivity(uninstallIntent)
    }

    private fun openDeveloperOptions() {
        val devSettingsIntent = Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS)
        try {
            startActivity(devSettingsIntent)
        } catch (_: Exception) {
            startActivity(Intent(Settings.ACTION_SETTINGS))
        }
    }

    private fun requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }

    companion object {
        const val EXTRA_ACTION = "fastdeploy_action"
        const val EXTRA_TOKEN = "fastdeploy_token"
        const val ACTION_CONFIRM_INSTALL = "CONFIRM_INSTALL"
    }
}
