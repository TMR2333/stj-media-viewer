@file:OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class)

package com.stjarna.mediaviewer

import android.Manifest
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.activity.compose.PredictiveBackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.widthIn
import androidx.compose.ui.unit.dp
import androidx.compose.material3.Surface
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.PhotoLibrary
import androidx.compose.material.icons.filled.Cloud
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.Text
import android.content.Intent
import androidx.compose.runtime.Composable
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.togetherWith
import androidx.compose.animation.core.tween
import kotlinx.coroutines.CancellationException
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.documentfile.provider.DocumentFile
import com.stjarna.mediaviewer.ui.LibraryScreen
import com.stjarna.mediaviewer.ui.SettingsScreen
import com.stjarna.mediaviewer.ui.StjTheme
import com.stjarna.mediaviewer.vm.LibraryViewModel
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter

class MainActivity : ComponentActivity() {
    private val vm: LibraryViewModel by viewModels()
    private val cloudVm: com.stjarna.mediaviewer.cloud.CloudAlbumViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            StjTheme(themeMode = vm.state.themeMode, dynamicColor = vm.state.dynamicColor) {
                Surface(Modifier.fillMaxSize()) {
                    AppRoot(vm, cloudVm)
                }
            }
        }
    }
}

@Composable
private fun AppRoot(vm: LibraryViewModel, cloudVm: com.stjarna.mediaviewer.cloud.CloudAlbumViewModel) {
    var showSettings by rememberSaveable { mutableStateOf(false) }
    var showCloud by rememberSaveable { mutableStateOf(false) }
    val app = LocalContext.current.applicationContext

    var permissionDenied by remember { mutableStateOf(false) }
    val permissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions()
    ) { granted -> permissionDenied = granted.values.any { !it } }
    LaunchedEffect(Unit) {
        val permissions = if (Build.VERSION.SDK_INT >= 33) {
            arrayOf(
                Manifest.permission.READ_MEDIA_IMAGES,
                Manifest.permission.READ_MEDIA_VIDEO,
                Manifest.permission.POST_NOTIFICATIONS,
            )
        } else {
            arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE)
        }
        permissionLauncher.launch(permissions)
    }

    val folderLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenDocumentTree()
    ) { uri ->
        if (uri != null) {
            runCatching {
                val name = DocumentFile.fromTreeUri(app, uri)?.name
                vm.addSafRoot(uri, name)
            }
        }
    }

    val exportLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.CreateDocument("application/json")
    ) { uri ->
        if (uri != null) vm.exportExchange(uri)
    }

    val importLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenDocument()
    ) { uri ->
        if (uri != null) vm.prepareImport(uri)
    }

    if (permissionDenied) {
        androidx.compose.material3.AlertDialog(
            onDismissRequest = { permissionDenied = false },
            title = { Text("需要媒体权限才能扫描素材") },
            text = { Text("请在系统设置里允许「照片和视频」权限，然后回到应用点「扫描」。") },
            confirmButton = {
                androidx.compose.material3.TextButton(onClick = {
                    permissionDenied = false
                    runCatching {
                        val intent = Intent(
                            android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                            android.net.Uri.fromParts("package", app.packageName, null),
                        )
                        app.startActivity(intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                    }
                }) { Text("去设置授权") }
            },
            dismissButton = {
                androidx.compose.material3.TextButton(onClick = { permissionDenied = false }) { Text("稍后") }
            },
        )
    }

    // 安卓预测性返回：云相册/设置页支持系统级"滑动返回"预览与完成动画
    androidx.activity.compose.PredictiveBackHandler(enabled = showCloud || showSettings) { progress ->
        try {
            progress.collect { /* 手势进行中：系统负责预览 */ }
            if (showCloud) showCloud = false
            if (showSettings) showSettings = false
        } catch (_: CancellationException) {
            // 取消手势：保持页面
        }
    }

    val screen = when {
        showCloud -> "cloud"
        showSettings -> "settings"
        else -> "library"
    }
    // 平板/大屏：左侧 NavigationRail（Google 自家 App 的 Material 3 适配样式），内容区居中限宽
    val config = androidx.compose.ui.platform.LocalConfiguration.current
    val tablet = config.screenWidthDp >= 600
    val expanded = config.screenWidthDp >= 840

    androidx.compose.foundation.layout.Row(Modifier.fillMaxSize()) {
        if (tablet) {
            androidx.compose.material3.NavigationRail(
                header = if (expanded) {
                    { Text("STJ", style = androidx.compose.material3.MaterialTheme.typography.titleMedium) }
                } else null,
            ) {
                androidx.compose.material3.NavigationRailItem(
                    selected = screen == "library",
                    onClick = { showCloud = false; showSettings = false },
                    icon = { androidx.compose.material3.Icon(androidx.compose.material.icons.Icons.Filled.PhotoLibrary, "素材库") },
                    label = if (expanded) { { Text("素材库") } } else null,
                )
                androidx.compose.material3.NavigationRailItem(
                    selected = screen == "cloud",
                    onClick = { showSettings = false; showCloud = true },
                    icon = { androidx.compose.material3.Icon(androidx.compose.material.icons.Icons.Filled.Cloud, "云相册") },
                    label = if (expanded) { { Text("云相册") } } else null,
                )
                androidx.compose.material3.NavigationRailItem(
                    selected = screen == "settings",
                    onClick = { showCloud = false; showSettings = true },
                    icon = { androidx.compose.material3.Icon(androidx.compose.material.icons.Icons.Filled.Settings, "设置") },
                    label = if (expanded) { { Text("设置") } } else null,
                )
            }
        }
        androidx.compose.foundation.layout.Box(
            Modifier.weight(1f).fillMaxHeight(),
            contentAlignment = androidx.compose.ui.Alignment.TopCenter,
        ) {
            androidx.compose.foundation.layout.Box(
                Modifier.fillMaxSize().then(if (tablet) Modifier.widthIn(max = 1200.dp) else Modifier),
            ) {
    AnimatedContent(
        targetState = screen,
        transitionSpec = {
            if (targetState == "library") {
                (fadeIn(tween(180)) togetherWith slideOutHorizontally(tween(260)) { it / 6 })
            } else {
                (slideInHorizontally(tween(280)) { it / 6 } + fadeIn(tween(180))) togetherWith fadeOut(tween(140))
            }
        },
        label = "screen",
    ) { target ->
        when (target) {
            "cloud" -> com.stjarna.mediaviewer.cloud.CloudAlbumScreen(
                vm = cloudVm,
                libraryVm = vm,
                onBack = { showCloud = false },
            )
            "settings" -> SettingsScreen(
                vm = vm,
                onBack = { showSettings = false },
                onPickLibraryFolder = { folderLauncher.launch(null) },
                onPickRootPath = { showSettings = true },
                onExportExchange = {
                    val name = "STJ-设置与图片数据-" +
                        DateTimeFormatter.ofPattern("yyyyMMdd-HHmmss").format(LocalDateTime.now()) + ".json"
                    exportLauncher.launch(name)
                },
                onImportExchange = { importLauncher.launch(arrayOf("application/json", "text/plain", "*/*")) },
            )
            else -> LibraryScreen(vm = vm, onOpenSettings = { showSettings = true }, onOpenCloud = { showCloud = true })
        }
    }

            }
        }
    }
}