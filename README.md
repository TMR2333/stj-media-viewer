# stj-media-viewer

> **Stjarna PERSPECTIVE 出品 · co-worked with DeepSeek Harness**
>
> [更新日志](CHANGELOG.md) ·
> [macOS / iPadOS 分支](https://gitcode.com/TMR2333/stj-media-viewer/tree/macos)

面向专业创作者的 **Windows/Mac/Android/iPadOS/iOS原生素材整理软件**
<p align="center">
  <img src="shots/final-fluent.png" width="70%" alt="素材库主界面" />
</p>
<p align="center">
  <img src="shots/final-timeline.png" width="32%" alt="时间线" />
  <img src="shots/final-aiqueue.png" width="32%" alt="AI 分类队列" />
</p>
<p align="center">
  <img src="shots/final-settings.png" width="49%" alt="设置页：接入你自己的视觉模型" />
  <img src="shots/final-duplicates.png" width="49%" alt="重复项" />
</p>

---

## 1. 简介
我们希望把素材预览、整理、编辑和文件管理整合在一个软件内，所以我们搓出来了这个项目

## 2. 功能

### 2.1 扫描与导入

- 选择一个或多个文件夹，递归扫描
- 自动排除非素材文件
- 坏文件入库并标记 `LastError`
- 扫描进度实时（枚举 / 读取元数据 / 写索引），可取消
- 增量重扫：按完整路径 UPSERT，不会产生重复记录；同时清理已从磁盘消失的条目
-  接入LocalSend，可远程导入

### 2.2.1 分类

| # | 维度 | 可以自动识别的来源 | 手动添加 | AI |
|---|---|---|---|---|
| 0 | 大类（图片/视频/音频） | 扩展名  | — | — |
| 1 | 文件格式 | 扩展名 + 容器/编解码器 | — | — |
| 2 | 拍摄设备 | EXIF Make/Model、QuickTime、文件名 | ✓ | — |
| 3 | 拍摄时间 | EXIF DateTimeOriginal + 时区、QuickTime creation_time、文件时间 | ✓ | — |
| 4 | 拍摄地点（城市） | 由GPS读取离线城市库；XMP `photoshop:City` 优先 | ✓ | — |
| 5 | 是否已后期调色 | XMP `crs:HasSettings`、边车存在、RAW+同名 JPG、文件名 | ✓ 三态 | — |
| 6 | JPG / RAW（RAW 特殊标记） | 扩展名 + RAW 格式库 | — | — |
| 7 | 视频是否 Log | CICP transfer、相机型号、容器内字符串、XMP | ✓ | ✓ |
| 8 | 拍摄主题 | — | ✓ | ✓ 视觉模型 |
| 9 | 拍摄影调 | 直方图/饱和度/色温规则建议 | ✓ | ✓ 视觉模型 |

*以上分类人工结果优先，AI 默认不覆盖人>工值

### 2.2.2 AI 分类

- 要求 **OpenAI 兼容协议**
- 设置页填 BaseUrl、模型名、API Key
- 含批量队列

### 2.3 筛选与拖拽

- **拖拽到修图软件**：卡片可以直接拖到 Photoshop / Lightroom / Capture One / 达芬奇 / 资源管理器等任意接受文件拖放的目标，对应**磁盘上的真实文件**
![自定义类别筛选](shots/final-custom-categories.png)
- **地点自动识别**：从经纬度定位中识别地点
**自定义类别（用户自建维度）**
- 维度名和值可自由填写；
- **批量填写**可写入；
- 存储：`asset_custom(asset_id, dimension, value)`独立表

### 2.4 新用户引导（首次启动自动进入）

![新用户引导（引导期间整窗浅色）](shots/final-onboarding.png)

左侧是纯 HTML/CSS 动画演示（WebView2 承载）；右侧是原生步骤面板

| 步骤 | 内容 | 相关选项 |
| --- | --- | --- |
|  欢迎 |介绍 | — |
|  素材库 | 扫描建立索引 | **素材文件夹管理** |
|  AI 识别 | 模型接入 | **BaseUrl / API Key / 视觉模型** + 测试连接 |
|  偏好 | 个性化设置 | **Log 自动还原官方 LUT**、**后台预热缩略图**、**缩略图缓存上限** |
|  完成 | — | 进入素材库 |

- **主题切换**：引导期间主题固定浅色，完成后**切成深色**
- **重播**：设置 → 关于 → 「重新播放新用户引导」
- **跳过**：任何一步都能「跳过引导」，保留默认设置，直接进素材库。
- **兼容性**：没装 WebView2 运行时，左侧显示静态说明，右侧设置照常可用

![第 2 步](shots/onboarding-step1.png)

### 2.5 动画

- **缩略图淡入**：图片加载完成后 190ms 淡入
- **网格过渡**：筛选、增量加载、排序变化时卡片是位移入场
- **检视面板滑入**：选中素材时面板内容滑入
- **页面导航**：所有主页面切换统一入场过渡

### 2.6 外部存储设备 导卡

![导入页](shots/final-import.png)

- **外部存储读取**：枚举 U 盘 / SD 卡 / 相机 / 移动硬盘，显示卷标、盘符、文件系统、容量条与剩余空间；有 `DCIM/100CANON` 这类结构时直接给出**相机卡线索**并作为扫描起点
- **JPG 当预览、RAW 同时导入**：扫描源目录时按"同目录 + 同基名"配对，JPEG 作为预览与组代表，RAW 原件一起进计划；边车（`.xmp/.dop/.cos`）自动跟随。
- **核验机制**：严格模式逐文件 **SHA-256** 比对、快速模式比对大小叠加数量，任何"损坏 / 漏导"都会在报告里列出

### 2.7 批量填写信息

![批量填写信息](shots/final-batch.png)

- **左侧选择文件**
- **右侧勾字段填值**
- **写入前确认**：表单底部实时显示"将要写入的摘要，确认无误后写入

### 2.8 偏好设置与图片数据迁移（跨平台）


- **导出**：设置页 → 「设置与图片数据迁移」→ 导出；包含：有用户编辑的素材信息+ 偏好设置
 ，**不包含 API Key、WebDAV 口令等任何密钥**
- **导入**：按文件名+ 文件大小匹配当前库素材，
  只更新匹配到的素材
- 两种合并策略：**只填空字段**（默认）或 **覆盖已有值**
- 界面设置在导入时即时生效

### 2.9 云同步

![云同步页](shots/final-cloud.png)

- **两种接入方式**：`WebDAV`（坚果云、Nextcloud/ownCloud、群晖 DSM、威联通 QTS，自定义地址/账号/应用密码/云端子目录）与`本地挂载目录`（OneDrive、坚果云客户端目录、SMB 映射盘、已挂载 NAS）；同步路径、方向、冲突策略都可更改
- **双向 / 单向**：双向（两边互补）、仅上传（本地→云端）、仅下载（云端→本地）；默认**不删除**任何一端的文件，只补齐缺失与传输变更
- **冲突策略**：较新者胜（默认）/ 本地优先 / 云端优先 / 两边都保留、云端另存 
- **先预览再执行**：计划上传下载 和冲突 展示
- **自动同步**：后台按轮询间隔（默认 5 分钟）检查，传输后可逐文件哈希核验
- **凭据安全**：WebDAV 密码用 Windows DPAPI（当前用户域）加密后存 settings.json，不保存明文
- **共用云空间显示作者名**：展示由上传端自定义的作者id
- **云空间下载素材显示来源**

### 2.10 视频编码识别与转码 / 压缩

- **编码显示**：视频卡片与检视面板显示统一编码显示（`avc1/h264/x264` → **H.264 / AVC**，`hev1/hvc1/hevc` → **H.265 / HEVC**，另有 AV1 / VP9 / ProRes / DNxHR / Dolby Vision / MPEG-4/2 等）
- **读取信息**：不依赖 ffprobe —— 直接解析 `ffmpeg -i` 的流信息，拿到编码、分辨率、码率、时长、帧率、位深、像素格式、HDR（HLG/PQ）、音轨、旋转信息
- **内置预设**：H.265 1080p 压缩、H.264 1080p 压缩、H.265 720p 、 H.264 原分辨率、AV1 720p（最省体积）。
- **可调参数**：编码器（H.265 / H.264 / AV1 / 不重编码）、CRF 质量、目标分辨率、速度预设、硬件加速开关；输出体积按源码率/时长/CRF 估算并给出预计减少比例
- **硬件加速**：启动时用 `ffmpeg -encoders` 探测本机能力，优先 `h264_nvenc` / `hevc_nvenc` / `av1_nvenc`（QSV/AMF 同理），不可用自动使用 `libx264` / `libx265` / `libsvtav1`
- **批处理**

### 2.11 视频 LUT 与自动调色

![视频 LUT](shots/final-lut.png)

- **内置 LUT **：按 Sony 公开的 S-Log3 / S-Log2与 ITU-R BT.709 / BT.2100 公式**现场生成** 33³ 的 `.cube`（首次打开自动保存到 `%LOCALAPPDATA%\StjMediaViewer\luts\builtin`）
- **自动导入与匹配**：扫描到 `CameraMake/DeviceKey` 含 Sony 且 `IsLog`（S-Log2 / S-Log3 / HLG）的素材，自动套用对应内置基准 LUT 
- **用户自己的风格化 LUT**：把 `.cube` 丢进用户目录，或点「导入 LUT…」多选导入（同名自动加序号），文件名/目录名会被分类：`SLog3SGamut3.CineToLC-709TypeA` 这类认作**官方风格**（Sony / S-Log3），其余算**创意风格**；列表里按「内置 → 官方 → 创意」排序
- **预览**：选中任一 LUT，右侧用当前图库选中素材实时调色预览；

### 2.12 画廊视图

![画廊视图](shots/final-gallery.png)

### 2.13 文件整理

![整理页](shots/final-organize.png)

- **防止误操作**：先列出整理计划再执行；移动完自动更新索引库路径，
  不用重新扫描；`.xmp` 同步迁移
- **重名策略**：默认自动加序号，也可「跳过已存在」「覆盖」
- **云端也能整理**：选云同步目标 → 用本地索引库元数据算出目标目录 → 云端 MOVE（WebDAV `MOVE` / 本地挂载目录直接移动）；
  索引里没有元数据的云端文件会跳过并提示。
- **撤销上次整理**：每次整理都会记录移动映射，支持撤回操作（本地/云端都支持）

### 2.16 快速预览

- 使用快速预览（空格）播放视频时：已有缓存代理直接播放；系统解码器不支持时自动用 ffmpeg 生成 720p H.264 代理并切换
- 设置页视频预览代理设置：先扫描高规格视频（HEVC / ProRes / DNxHR / RAW、10-bit、Log / HDR、分辨率阈值可调），再一键批量生成
- 素材双击默认改为用系统默认应用打开；可在「设置 → 外观 → 素材双击打开」切回内置预览

### 2.17 其余小功能
#### 2.17.1 照片 / 视频分成两个库（默认开启）

侧边栏把素材库拆成两个入口，各用不同图标：

![照片库](shots/final-split-photos.png)

![视频库](shots/final-split-videos.png)

「设置 → 媒体库」可开关（默认开启），关闭后回到合并素材库

![分库开关](shots/final-split-setting.png)


#### 2.17.2 合并为合集（多重曝光 / 星轨 / 演示视频）

选中 2 张以上素材 → 工具条「合并」

![合并为大文件夹](shots/final-merge-dialog.png)

- 素材库里只占一张卡片，角标「**合并 · N 张**」，**封面默认组内第一张**
- 右键组内成员 →「设为合并组封面」自定义封面，对话框里可「默认封面」还原
- 筛选面板新增「合并组」分组

![合并组卡片与筛选](shots/final-merge-groups.png)

#### 2.17.3 预览编辑：旋转 / 翻转 / 缩放

![预览编辑工具条](shots/final-preview-edit.png)

预览顶部有编辑工具条：

- **缩放**
- **旋转**
- **翻转**
- 快捷键：`R` / `Shift+R` / `F` / `V` / `0` / `1` / `+` / `-`。

编辑会写进索引库，**缩略图也会按编辑后的方向重新生成**

#### 2.17.4 框选 + 可点选项的边框

**框选**：在素材库网格的空白处/卡片缝隙按住左键拖出一个选择框，框到的卡片实时选中（同文件资源管理器手感）（但是大概不会无响应）
`Ctrl` + 框选可叠加；拖到边缘自动滚动

![框选](shots/final-marquee.png)

#### 2.17.5 自定义缓存路径与自动清理

![缓存设置](shots/final-cache-settings.png)

**缓存位置**

- 默认 `%LOCALAPPDATA%\StjMediaViewer\Cache
- 设置 → 工具链与缓存 → 「缓存位置」可以指到任意位置
- 改完**即时生效**：热切换缩略图服务、内存加载器与预热器，不用重启；旧缓存留在旧目录（我们后续大概会加上删除提示框）

**自动清理**

| 选项 | 说明 |
| --- | --- |
| 体积上限 | 缓存目录超过该体积就从最旧的文件开始删 |
| 保留天数 | 超过天数的缓存文件直接删（0 = 不限） |
| 检查间隔 | 自动清理的最小间隔（小时），默认 6 |
| 自动清理 | 总开关；关掉后只有手动「立即清理」才清 |


### 3.界面

#### 3.1 Windows端
- 微软 Fluent 设计语言：Mica 窗口背板、Segoe UI Variable 字阶、细描边、键盘友好的焦点视觉；标准控件（NavigationView / TextBox / ComboBox / Button…）由 ~140 个框架资源键统一覆盖
- 明暗模式：跟随系统 / 浅色 / 深色，切换只重解析 token，不重建界面。
- 全部界面只用语义 token（`{ThemeResource ...}`）

#### 3.2 Macos & iPadOS & iPhone端
- 使用原生SwiftUI，适配最新系统特性，如liquid glass等
#### 3.3 Android端
- 仍在开发中，目前遵循MD3E相关语言

### 4 崩溃诊断
1. `AppDomain.FirstChanceException`：记录每次"首次异常"的完整堆栈
2. `AppDomain.UnhandledException` / `TaskScheduler.UnobservedTaskException`：后台线程的致命异常先写日志再终止
3. 日志位置：`%LOCALAPPDATA%\StjMediaViewer\stj-media-viewer.log`


## 5. 快速开始

```powershell
# 环境：Windows 10 1809+ / Windows 11，.NET 10 SDK
git clone <repo> ; cd stj-m-v

# 1) 编译
dotnet build src/StjMediaViewer.App/StjMediaViewer.App.csproj

# 2) 运行（免安装运行时，self-contained）
.\src\StjMediaViewer.App\bin\Debug\net10.0-windows10.0.19041.0\win-x64\StjMediaViewer.exe
```

首次启动点顶部「扫描」→ 选一个素材文件夹。想先用测试数据体验：

```powershell
# 生成 85 个文件的真实测试素材库（含 EXIF/XMP/RAW/真实 H.264 视频/音频/反例/重复）
python tools/SampleLibrary/generate.py
# 把它扫进 App 的索引库
.\tools\Seed\bin\Debug\net10.0-windows10.0.19041.0\win-x64\StjMediaViewer.Seed.exe
```

ffmpeg 是可选的：把 `ffmpeg.exe` 放到 `tools/ffmpeg/bin/`（或 PATH）即可获得视频抽帧/代理转码；没有则降级到系统缩略图


## 6. 安装包与便携版

![安装界面](shots/final-setup-ui.png)

| 产物 | 大小 | 说明 |
| --- | --- | --- |
| `STJMediaViewer-Setup.exe` | ≈143 MB | **安装包**，带图形界面：可**自定义安装目录**、可选创建桌面快捷方式；装到用户目录，不需要管理员权限 |
| `STJMediaViewer-1.88.7-portable.exe` | ≈143 MB | **便携版**：单文件，双击后解压到 `%LOCALAPPDATA%\StjMediaViewerPortable` 并直接启动；不写注册表、不建快捷方式 |
![安装完成](shots/setup-done.png)

**权限策略（默认不需要管理员）**：
| 场景 | 行为 |
| --- | --- |
| 装到用户目录（默认） | **不需要 UAC**，双击即装 |
| 选到 `C:\Program Files` 等受保护目录 | 安装前**自动弹出 UAC** 请求提权；提权后写开始菜单快捷方式 + 卸载项 |
| 静默安装 `/S` 到受保护目录 | 同样自动请求提权 |

**命令行（可脚本化）**：

```
STJMediaViewer-Setup.exe                      交互式安装（选目录）
STJMediaViewer-Setup.exe /S                   静默安装到默认目录
STJMediaViewer-Setup.exe /S /D=D:\Apps\STJ  静默安装到指定目录
STJMediaViewer-Setup.exe /uninstall           卸载（/S 静默；/D= 指定安装目录）
STJMediaViewer-1.88.7-portable.exe            便携版：解压 + 启动
STJMediaViewer-1.88.7-portable.exe /D=D:\STJ 便携版解压到指定目录
```

**卸载**：Windows 设置 → 应用 → 已安装的应用（或 `Setup.exe /uninstall`）。
只删程序文件，**索引库 / 缩略图缓存 / 设置保留在** `%LOCALAPPDATA%\StjMediaViewer`（卸载提示里会说明）。

## 7. macOS / iPadOS 分支

macOS 版是原生 SwiftUI 应用（NavigationSplitView 三栏、Liquid Glass、SwiftPM 多 target），
iPadOS/iOS 版在其 `ios/` 子目录，共用同一套 `STJCore` 数据层。源码在本仓库 **`macos` 分支**：
<https://gitcode.com/TMR2333/stj-media-viewer/tree/macos>

- 安装包：`.dmg`（macOS，Universal）与 `.ipa`（iPadOS/iOS，未签名）
- 数据兼容：两端共用同一份 `catalog.db`

## 8. Android 伴生版

**Kotlin + Jetpack Compose 原生**，遵循 Material 3 Expressive 设计规范
（动态取色 / 大标题 / 弹性动效 / 超圆角卡片），与 Windows 共享同一套索引库字段语义和
`stj-media-viewer/exchange` v1 交换文件

- **保留**：扫描（系统相册 / SAF 目录 / root 任意目录）、九维筛选中移动端常用的部分、
  搜索排序、详情编辑（评分/色标/选用三态/城市/主题/影调/关键词）、写回 XMP、
  批量编辑、交换文件导入导出、离线城市反查、root 模式；
- **舍弃**：视频转码/LUT 代理、地图、时间线、合集筛选 UI、重复检测、文件整理落盘（root 可后续加）、
  AI 批量队列、水印工作

## 9. 下载（四端统一发行版）

四端安装包收录在**同一个发行版**里：[`v1.88.7` 全平台下载](https://gitcode.com/TMR2333/stj-media-viewer/releases/tag/v1.88.7)。GitHub 镜像：<https://github.com/TMR2333/stj-media-viewer/releases/tag/v1.88.7>。

| 平台 | 文件 | 版本 | 安装说明 |
| --- | --- | --- | --- |
| Windows 10/11 x64 | `STJMediaViewer-1.88.7-Setup.exe` / `-portable.exe` | 1.88.7 | 安装包，或免安装 portable（二者同一份二进制） |
| macOS 14+（Universal） | `STJMediaViewer-1.88.7-macos-arm64-x86_64.dmg` | 1.88.7 | 拖入「应用程序」；ad-hoc 签名，首次右键 → 打开 |
| iPadOS / iOS 17+ | `STJMobile-0.3.1-unsigned.ipa` | 0.3.1 | 未签名 IPA，用 Sideloadly / AltStore / Xcode 自签安装 |
| Android 8.0+ | `STJMediaViewer-Android-0.7.0.apk` | 0.7.0 | 允许安装未知来源后安装 |

## 10. 已知限制

- 暂未深度解析：AVI / MXF / BRAW / R3D / CRM / INSV / MPEG-TS（只给扩展名 + warning）；PSB 不做图层解析
- 真实相机 HEIC 的 EXIF/XMP 若在 `iloc` 引用的 item 里，走特征扫描兜底（限 64MB）
- 城市反查用离线 GeoNames cities15000（31,701 城市，含中文名）：极少数坐标会落到邻近区县；非中国城市的 `Province` 仍是 admin1 代码
- 视频色彩字段用可读名（`HLG` / `S-Log3` / `BT.709`），与 ffprobe 的 `arib-std-b67` 之类原始枚举名不同（仅命名口径差异）
- 批量 AI 分类的 token 用量未落库（只统计本次运行）
- 未做 HighContrast 主题
- 时间线一次构建全部日桶（1 万条约 1000 天，已折叠到月份里），超大库建议改成按月懒加载
- AI 队列的"暂停"是取消当前批次并保留进度，不是协程级暂停
- 没有 GPU 加速的图片渲染（WIC 解码 + XAML 虚拟化），10 万级库需要分库或增量加载策略## 8. Android 伴生版

## 11. 开源致谢

| 项目 | 用途 | 许可 |
|---|---|---|
| [MetadataExtractor](https://github.com/drewnoakes/metadata-extractor-dotnet) | EXIF/IPTC/ICC 解析 | Apache-2.0 |
| [FFmpeg](https://ffmpeg.org/) | 视频抽帧、代理转码（外部可执行，不静态链接） | LGPL/GPL |
| [GeoNames cities15000](https://download.geonames.org/export/dump/) | 离线反向地理编码 | CC BY 4.0 |
| [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/) | 索引库 | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM | MIT |
| [ExifTool 标签文档](https://exiftool.org/TagNames/) / [ISO/IEC 14496-12](https://www.iso.org/standard/83102.html) | 标签与容器语义参考 | — |
| [Fluent 2 设计规范](https://fluent2.microsoft.design/) · [WinUI 3 文档](https://learn.microsoft.com/windows/apps/winui/winui3/) | 界面设计语言与控件规范 | — |

> 界面字体使用系统内置的 Segoe UI Variable / Segoe Fluent Icons，不额外分发第三方字体

## 12. 相关协议与分发许可

- 本项目采用 **GPL-3.0-only** 许可证，完整条款见 [LICENSE](LICENSE)。
- 源代码仓库：[GitCode](https://gitcode.com/TMR2333/stj-media-viewer) · [GitHub](https://github.com/TMR2333/stj-media-viewer)。
- 第三方组件、字体与数据来源的版权和许可说明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
- 分发安装包或可执行文件时，请同时附带 `LICENSE` 与 `THIRD-PARTY-NOTICES.md`，并确保对应版本的源代码可从上述仓库获取。
- 本软件按“现状”提供，不附带任何明示或暗示的担保；`STJ Media Viewer` 名称与图标归项目作者所有，修改版分发时不得暗示官方背书。
