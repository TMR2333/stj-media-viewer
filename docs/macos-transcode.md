# macOS 视频转码 / 压缩：可行性评估

> 对照 Windows v1.85.0 的转码实现（`src/StjMediaViewer.Core/Transcode/TranscodeService.cs`、
> `Models/TranscodeModels.cs`、`App/Views/TranscodeDialog.xaml`）。
> 本文只做评估，不含实现。

## 一、Windows 侧现状（基线）

- **引擎**：ffmpeg CLI（不依赖 ffprobe）。探测信息从 `ffmpeg -i` 的 stderr 解析；
  编码器能力从 `ffmpeg -encoders` 探测并缓存；硬件编码器（NVENC / QSV / AMF）优先，
  不可用自动回落到软件编码。
- **预设**（6 个内置档，另可自定义任意参数）：
  | Id | 说明 | 编码 | 容器 | CRF | 分辨率 |
  |----|------|------|------|-----|--------|
  | `hevc-1080p` | 最常见的分享档 | H.265 | mp4 | 28 | ≤1080p |
  | `h264-1080p` | 兼容性最好 | H.264 | mp4 | 26 | ≤1080p |
  | `hevc-720p-mobile` | 体积最小档 | H.265 | mp4 | 30 | ≤720p |
  | `h264-high` | 交付/剪辑代理素材 | H.264 | mp4 | 20 | 原分辨率 |
  | `remux` | 只换容器，不重编码 | `-c copy` | mp4 | — | 原样 |
  | `av1-720p` | 最省体积 | AV1 | webm | 34 | ≤720p |
- **参数模型**：`TranscodeProfile`（编码族 H264/H265/AV1/VP9/Copy、容器 mp4/mov/mkv/webm、
  CRF 或目标码率、MaxHeight、音频 aac + 码率、去音轨、x264/x265 preset、硬件优先、faststart）。
- **进度**：`-progress pipe:1`（out_time_us / speed），按源时长换算百分比；可取消。
- **输出**：写同目录或指定目录的新文件，不动源文件；文件名加预设后缀。

## 二、macOS 可选技术路线

### 路线 A：AVFoundation + VideoToolbox（推荐主路径）

`AVAssetReader` + `AVAssetWriter` + `VTCompressionSession`，或更简单的
`AVAssetExportSession`（H.264 / HEVC，`AVAssetExportPreset*` 若干档）。

| 能力 | 结论 |
|------|------|
| H.264 / HEVC 编码 | ✅ VideoToolbox 原生，默认走硬件（Apple Silicon 上很快） |
| 质量控制 | ⚠️ 无 CRF；`VTCompressionSession` 提供 `AverageBitRate`/`Quality`（0–1），`AVAssetExportSession` 只能选预设（最高/高/中/低） |
| 分辨率缩放 | ✅ 通过 `AVVideoComposition` 或 Writer 的 `scaledWidth/Height` |
| 音频转码/去音轨 | ✅ AAC、可去掉音轨 |
| 进度 / 取消 | ✅ `AVAssetExportSession.progress`、`reader.status`；精细进度需自算 |
| mp4 / mov 容器 | ✅ |
| mkv / webm 容器 | ❌ AVFoundation 不支持写入 mkv/webm |
| AV1 / VP9 编码 | ❌ VideoToolbox 只有 AV1/VP9 **解码**（M3/A17 起 AV1 硬解），无编码器 |
| remux（不重编码换容器） | ⚠️ mp4↔mov 可用 passthrough writer；mkv 需 ffmpeg |
| 元数据保留 | ⚠️ 默认只保留基础轨道信息，拍摄时间/GPS 需手动写 metadata |

估算：预设模型 + 探测 + 导出（H.264/HEVC、缩放、进度、取消）+ UI 对话框 + 测试约 **5–7 人天**。

### 路线 B：打包 / 复用 ffmpeg

与 Windows 完全同构：`ffmpeg` CLI（`Process` 调用），预设、CRF、AV1/VP9、mkv/webm、remux 全支持。
代价：

- App 体积 +~40–80 MB（universal ffmpeg 静态二进制），或要求用户自备（`/opt/homebrew/bin/ffmpeg` 探测）；
- 需处理 Hardened Runtime / 签名下的子进程与沙盒路径权限；
- GPL/LGPL 许可与分发合规要单独说明。

估算：检测 + 进程封装 + 进度解析 + UI 约 **3–4 人天**（复用 Windows 的预设/参数语义）。

### 路线 C：混合（建议）

1. 默认用 **AVFoundation 原生**：H.264 / HEVC、mp4/mov、缩放、CRF 近似（Quality/BitRate 档位）。
2. 若检测到系统 `ffmpeg`（Homebrew / PATH / 用户指定路径）：额外启用 AV1/VP9、mkv/webm、remux，UI 标注「需要 ffmpeg」。
3. 不打包 ffmpeg，避免体积与许可问题；缺 ffmpeg 时禁用相关档位并给出安装提示。

估算：**6–8 人天**（原生 5–7 + ffmpeg 桥接 1）。

## 三、与 Windows 的差异清单

| Windows 能力 | macOS 原生 | 备注 |
|--------------|-----------|------|
| H.264 / HEVC CRF 精确档 | ⚠️ 近似（Quality/BitRate） | 需在 UI 上把 CRF 映射成「更小/均衡/高画质」三档 |
| AV1 编码 | ❌ | 需 ffmpeg |
| VP9 编码 | ❌ | 需 ffmpeg |
| mkv / webm 输出 | ❌ | 需 ffmpeg |
| remux 任意容器 | ⚠️ 仅 mp4/mov | mkv 需 ffmpeg |
| 硬件编码器选择（NVENC/QSV/AMF） | — | macOS 由 VideoToolbox 自动选择 |
| 进度/取消 | ✅ | |
| 预设 6 档 | ⚠️ 可复刻 4 档（HEVC 1080/720、H.264 1080/high） | AV1/VP9 档需 ffmpeg |

## 四、结论

- macOS 可以做到与 Windows **80% 等价**：H.264/HEVC 压缩、缩放、音频处理、进度/取消，全部原生可用。
- AV1/VP9/mkv/webm/任意 remux 是 ffmpeg 依赖项，建议「检测到 ffmpeg 才启用」，而不是打包。
- 若将来要实现，建议顺序：① 预设模型与探测（AVAsset 读时长/分辨率/码率）；② AVAssetExportSession 导出 + 进度；
  ③ 自绘参数面板（编码、分辨率、质量档、音频）；④ 可选 ffmpeg 桥接。
- 本轮（1.44.0）**不实现**转码，仅记录评估。