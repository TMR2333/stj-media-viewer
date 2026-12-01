package com.stjarna.mediaviewer.ui

import android.graphics.Bitmap
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.mutableFloatStateOf
import kotlinx.coroutines.CancellationException
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.stjarna.mediaviewer.core.MediaAsset
import com.stjarna.mediaviewer.scan.ThumbnailLoader

/**
 * 全屏查看：点详情页封面打开。
 * 支持双指缩放 / 拖动 / 双击放大，黑色背景，点右上角关闭。
 */
@Composable
fun FullscreenViewer(
    asset: MediaAsset,
    loader: ThumbnailLoader,
    onClose: () -> Unit,
) {
    val bitmap by produceState<Bitmap?>(initialValue = null, asset.id) {
        value = loader.load(asset, targetPx = 2600)
    }

    Dialog(
        onDismissRequest = onClose,
        properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false),
    ) {
        var scale by remember { mutableStateOf(1f) }
        var offset by remember { mutableStateOf(Offset.Zero) }
        var backProgress by remember { mutableFloatStateOf(0f) }

        // 预测性返回：手势进行中按进度缩小/淡出，松开返回上一页，取消则复位
        androidx.activity.compose.PredictiveBackHandler { progress ->
            try {
                progress.collect { p -> backProgress = p.progress }
                onClose()
            } catch (_: CancellationException) {
                backProgress = 0f
            }
        }

        Box(
            Modifier
                .fillMaxSize()
                .graphicsLayer {
                    val p = backProgress.coerceIn(0f, 1f)
                    scaleX = 1f - 0.08f * p
                    scaleY = 1f - 0.08f * p
                    alpha = 1f - 0.5f * p
                }
                .background(Color.Black)
                .clipToBounds()
                .pointerInput(Unit) {
                    detectTransformGestures { _, pan, zoom, _ ->
                        scale = (scale * zoom).coerceIn(1f, 6f)
                        offset = if (scale <= 1f) Offset.Zero else offset + pan
                    }
                }
                .pointerInput(Unit) {
                    detectTapGestures(
                        onDoubleTap = {
                            if (scale > 1f) {
                                scale = 1f
                                offset = Offset.Zero
                            } else {
                                scale = 2.5f
                            }
                        }
                    )
                },
        ) {
            val bmp = bitmap
            if (bmp != null) {
                Image(
                    bitmap = bmp.asImageBitmap(),
                    contentDescription = asset.fileName,
                    contentScale = ContentScale.Fit,
                    modifier = Modifier
                        .fillMaxSize()
                        .graphicsLayer(
                            scaleX = scale,
                            scaleY = scale,
                            translationX = offset.x,
                            translationY = offset.y,
                        ),
                )
            } else {
                Text(
                    "正在加载原图…",
                    color = Color.White,
                    modifier = Modifier.align(Alignment.Center),
                )
            }

            Text(
                buildString {
                    append(asset.fileName)
                    if (asset.isRaw) append(" · RAW 内嵌预览")
                    append(" · 双指缩放 / 双击放大")
                },
                color = Color(0xCCFFFFFF),
                style = MaterialTheme.typography.labelSmall,
                modifier = Modifier
                    .align(Alignment.BottomStart)
                    .padding(16.dp),
            )
            IconButton(
                onClick = onClose,
                modifier = Modifier.align(Alignment.TopEnd).padding(8.dp),
            ) {
                Icon(Icons.Filled.Close, "关闭全屏查看", tint = Color.White)
            }
        }
    }
}