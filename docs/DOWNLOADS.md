# 全平台下载（四端统一发行版）

所有平台的源码和安装包都在 **同一个仓库** `TMR2333/stj-media-viewer`：

- 主分支 `master`：Windows + Android 源码；
- 分支 `macos`：macOS + iPadOS 源码（原独立 macOS 仓库内容迁入）；
- **发行版：四端安装包收录在同一个版本发行版里**，便于一次下载全部平台。

## 最新统一发行版

👉 GitCode：<https://gitcode.com/TMR2333/stj-media-viewer/releases/tag/v1.43.0>
👉 GitHub：macOS 独立发行版 <https://github.com/TMR2333/stj-media-viewer/releases/tag/v1.43.0-macos>（Windows / Android 统一发行版随后同步）

| 平台 | 文件 | 版本 | 安装 |
| --- | --- | --- | --- |
| Windows 10/11 x64 | `STJMediaViewer-1.43.0-Setup.exe` / `-portable.exe` | 1.43.0 | 安装包或绿色版（同一二进制） |
| macOS 14+（arm64/x86_64） | `STJMediaViewer-1.43.0-macos-arm64-x86_64.dmg` | 1.43.0 | dmg 拖入应用程序；首次右键 → 打开 |
| iPadOS / iOS 17+ | `STJMobile-0.3.1-unsigned.ipa` | 0.3.1 | 未签名 IPA，需自签安装 |
| Android 8.0+ | `STJMediaViewer-Android-0.7.0.apk` | 0.7.0 | 直接安装 APK |

## 版本对照

| 平台 | 版本 | 源码位置 |
| --- | --- | --- |
| Windows | 1.43.0 | `master` 分支 `src/` |
| Android | 0.7.0 | `master` 分支 `android/` |
| macOS | 1.43.0 | `macos` 分支 |
| iPadOS | 0.3.1 | `macos` 分支 `ios/` |

## 历史发行版

- 原独立仓库 `stj-media-viewer-macos` 的 18 个发行版已**全部迁入本仓库**：macOS `v1.36.0-macos` … `v1.43.0-macos`、iPadOS/iOS `v0.1.1-ios` … `v0.3.1-ios`（含 `v1.42.0` / `v1.42.1` 两个历史聚合页），页面与附件均可在本仓库 releases 直接下载；源码历史也已并入 `macos` 分支。
- macOS 1.43.0 为「音效库 / 网格实时缩放 / 框选实时选择 / 移除多目录标签页」版本，随统一发行版 v1.43.0 一起提供，另有独立页 [`v1.43.0-macos`](https://gitcode.com/TMR2333/stj-media-viewer/releases/tag/v1.43.0-macos)。
- 最新版以四端统一发行版为准；`v1.28.3` 及更早的「全平台下载」页为旧结构，仅作存档。

## 发版规则

1. 每次对外更新：升版本 → 构建对应平台产物 → 打 `vX.Y.Z` 标签；
2. 创建/更新该版本的发行版时，把**四端最新安装包**一并附上（Windows Setup/portable、macOS dmg、iPadOS/IPA、Android APK），并在说明中写清各平台版本与安装方式；
3. macOS/iPadOS 仍可单独打 `vX.Y.Z-macos` / `vX.Y.Z-ios` 标签用于追踪，但主入口是统一发行版。
