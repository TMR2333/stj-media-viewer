package com.stjarna.mediaviewer.util

import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import androidx.core.app.NotificationCompat
import com.stjarna.mediaviewer.R

/**
 * 云同步/云下载的"实况通知"（Live Update）：
 * - Android 16+ 会以 Live Update 胶囊显示，锁屏/状态栏实时看进度；
 * - 低版本退化为常驻进度通知。
 */
object CloudProgress {
    private const val CHANNEL = "cloud_sync_progress"
    private const val ID = 0x5C10

    private fun manager(ctx: Context) =
        ctx.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager

    private fun channel(ctx: Context) {
        val nm = manager(ctx)
        if (nm.getNotificationChannel(CHANNEL) == null) {
            nm.createNotificationChannel(
                NotificationChannel(CHANNEL, "云同步进度", NotificationManager.IMPORTANCE_LOW).apply {
                    description = "云相册下载/上传的实时进度"
                    setShowBadge(false)
                }
            )
        }
    }

    fun start(ctx: Context, title: String) {
        channel(ctx)
        notify(ctx, title, "准备中…", 0, 0)
    }

    fun update(ctx: Context, done: Int, total: Int, text: String) {
        channel(ctx)
        notify(ctx, "云同步进行中", text, done, total)
    }

    fun finish(ctx: Context, text: String) {
        channel(ctx)
        val n = NotificationCompat.Builder(ctx, CHANNEL)
            .setSmallIcon(R.drawable.ic_stat_cloud)
            .setContentTitle("云同步完成")
            .setContentText(text)
            .setOnlyAlertOnce(true)
            .setAutoCancel(true)
            .setSilent(true)
            .setShortCriticalText("完成")
            .build()
        runCatching { manager(ctx).notify(ID, n) }
    }

    fun cancel(ctx: Context) {
        runCatching { manager(ctx).cancel(ID) }
    }

    private fun notify(ctx: Context, title: String, text: String, done: Int, total: Int) {
        val pct = if (total > 0) (done * 100 / total).coerceIn(0, 100) else 0
        val builder = NotificationCompat.Builder(ctx, CHANNEL)
            .setSmallIcon(R.drawable.ic_stat_cloud)
            .setContentTitle(title)
            .setContentText(text)
            .setProgress(100, pct, total <= 0)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setSilent(true)
            .setCategory(NotificationCompat.CATEGORY_PROGRESS)
        // Live Updates（Android 16+ / core 1.16+）：方法存在才调用，避免低版本崩溃
        runCatching { builder.setShortCriticalText(if (total > 0) "$pct%" else "同步中") }
        runCatching { builder.setRequestPromotedOngoing(true) }
        runCatching { manager(ctx).notify(ID, builder.build()) }
    }
}
