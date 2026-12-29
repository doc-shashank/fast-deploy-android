package com.quartztech.fastdeploy.data.source.packages

import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import com.quartztech.fastdeploy.data.model.InstalledPackageSnapshot
import com.quartztech.fastdeploy.di.IoDispatcher
import dagger.hilt.android.qualifiers.ApplicationContext
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.withContext
import javax.inject.Inject

internal interface InstalledPackageDataSource {
    suspend fun getInstalledPackage(packageName: String): InstalledPackageSnapshot?
    fun isPackageInstalledSync(packageName: String): Boolean
}

internal class AndroidInstalledPackageDataSource @Inject constructor(
    @ApplicationContext private val context: Context,
    @IoDispatcher private val ioDispatcher: CoroutineDispatcher
) : InstalledPackageDataSource {

    override suspend fun getInstalledPackage(packageName: String): InstalledPackageSnapshot? =
        withContext(ioDispatcher) {
            val pm = context.packageManager
            try {
                val pkgInfo = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    pm.getPackageInfo(packageName, PackageManager.PackageInfoFlags.of(0))
                } else {
                    @Suppress("DEPRECATION")
                    pm.getPackageInfo(packageName, 0)
                }
                val appInfo = pkgInfo.applicationInfo
                val label = appInfo?.let { pm.getApplicationLabel(it).toString() } ?: packageName
                val versionName = pkgInfo.versionName ?: "unknown"
                val versionCode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                    pkgInfo.longVersionCode
                } else {
                    @Suppress("DEPRECATION")
                    pkgInfo.versionCode.toLong()
                }
                InstalledPackageSnapshot(
                    packageName = packageName,
                    appLabel = label,
                    versionName = versionName,
                    versionCode = versionCode
                )
            } catch (_: PackageManager.NameNotFoundException) {
                null
            }
        }

    override fun isPackageInstalledSync(packageName: String): Boolean {
        return try {
            @Suppress("DEPRECATION")
            context.packageManager.getPackageInfo(packageName, 0)
            true
        } catch (_: PackageManager.NameNotFoundException) {
            false
        }
    }
}
