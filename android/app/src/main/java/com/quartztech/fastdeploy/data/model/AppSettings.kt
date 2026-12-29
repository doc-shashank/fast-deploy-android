package com.quartztech.fastdeploy.data.model

data class AppSettings(
    val requireUninstallApproval: Boolean = true,
    val requireLogcatApproval: Boolean = false
)
