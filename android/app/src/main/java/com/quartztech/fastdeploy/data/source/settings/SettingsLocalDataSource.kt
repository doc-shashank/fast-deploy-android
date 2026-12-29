package com.quartztech.fastdeploy.data.source.settings

import android.content.Context
import com.quartztech.fastdeploy.data.model.AppSettings
import dagger.hilt.android.qualifiers.ApplicationContext
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import javax.inject.Inject

internal interface SettingsLocalDataSource {
    val settingsFlow: Flow<AppSettings>
    fun getSettingsSync(): AppSettings
    fun setRequireUninstallApproval(required: Boolean)
    fun setRequireLogcatApproval(required: Boolean)
}

internal class SharedPrefsSettingsLocalDataSource @Inject constructor(
    @ApplicationContext context: Context
) : SettingsLocalDataSource {

    private val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    private val _settings = MutableStateFlow(readCurrent())
    override val settingsFlow: Flow<AppSettings> = _settings.asStateFlow()

    override fun getSettingsSync(): AppSettings = _settings.value

    override fun setRequireUninstallApproval(required: Boolean) {
        prefs.edit().putBoolean(KEY_REQUIRE_UNINSTALL_APPROVAL, required).apply()
        _settings.value = _settings.value.copy(requireUninstallApproval = required)
    }

    override fun setRequireLogcatApproval(required: Boolean) {
        prefs.edit().putBoolean(KEY_REQUIRE_LOGCAT_APPROVAL, required).apply()
        _settings.value = _settings.value.copy(requireLogcatApproval = required)
    }

    private fun readCurrent(): AppSettings = AppSettings(
        requireUninstallApproval = prefs.getBoolean(KEY_REQUIRE_UNINSTALL_APPROVAL, true),
        requireLogcatApproval = prefs.getBoolean(KEY_REQUIRE_LOGCAT_APPROVAL, false)
    )

    companion object {
        private const val PREFS_NAME = "fastdeploy_settings"
        private const val KEY_REQUIRE_UNINSTALL_APPROVAL = "require_uninstall_approval"
        private const val KEY_REQUIRE_LOGCAT_APPROVAL = "require_logcat_approval"
    }
}
