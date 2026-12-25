# STJ Media Viewer · macOS / iPadOS 原生版（主项目 `macos` 分支）

原生 SwiftUI 客户端（macOS + iPadOS/iOS，共用同一套 `STJCore` 数据层），与 Windows / Android 版共用同一份
`catalog.db` 素材库（同 schema / 同语义），目标是把 Mac / iPad 上「浏览 + 检索 + 轻编辑 + 同步」这条链路做顺手。

- **源码位置**：本目录是主项目 [stj-media-viewer](https://gitcode.com/TMR2333/stj-media-viewer) 的 **`macos` 分支**（含 `ios/` 移动端）；原独立仓库 `stj-media-viewer-macos` 的源码历史、标签与全部发行版已并入本仓库（仅作只读存档）
- 语言/UI：Swift 6 + SwiftUI，少量 AppKit（打开面板、Finder、QuickLook 面板、键盘事件）
- 最低系统：macOS 14 Sonoma / iPadOS·iOS 17；macOS 26 起自动启用 Liquid Glass 材质
- 版本：macOS **1.48.1**、iPadOS / iOS **0.3.1**
- 发行版：[**四端统一发行版 `v1.48.1-macos`**](https://gitcode.com/TMR2333/stj-media-viewer/releases/tag/v1.48.1-macos)（Windows / macOS / iPadOS / Android 安装包在同一页，附各端说明与校验值）
- 文档：[实施说明](docs/macos-port.md) · [开发计划](PLAN.md) · [更新日志](CHANGELOG.md) · [移动端范围](docs/mobile-scope.md)

## 局域网互传（兼容 LocalSend）

「文件 → 局域网互传…」（⌃⌘L）可以把选中素材直接发给同一 Wi-Fi 下的手机/平板（对方用 [LocalSend](https://localsend.org) 即可接收），
对方发来的照片/视频也能一键收进当前素材库或临时素材库；发送时自动附带同名 `.xmp`，RAW+JPG 配对会连同 JPG 一起发。
支持设备名、端口、HTTPS、自动接收、接收去向、PIN 等基础设置。协议实现与合规说明见 [docs/localsend.md](docs/localsend.md)。

## 下载

**🆕 最新：[`v1.48.1-macos`](https://gitcode.com/TMR2333/stj-media-viewer/releases/tag/v1.48.1-macos)**（macOS 1.48.1 修掉预览关不干净/控件点不动、关闭动画提速、加载更快走内存缓存与相邻预取；同页附 Windows 1.88.7、Android 0.7.0、iPadOS 0.3.1 安装包）
**⭐ 四端统一发行版：[`v1.48.1-macos` — STJ Media Viewer 全平台下载](https://gitcode.com/TMR2333/stj-media-viewer/releases/tag/v1.48.1-macos)**
（GitHub 镜像：<https://github.com/TMR2333/stj-media-viewer/releases/tag/v1.48.1-macos>）
一个页面拿全部安装包：Windows 安装版/免安装版、macOS dmg、iPadOS/iOS IPA、Android APK，附安装说明与 SHA-256。

| 平台 | 版本 | 文件 |
| --- | --- | --- |
| Windows 10/11（WinUI 3） | `1.88.7` | `STJMediaViewer-1.88.7-Setup.exe`（安装版）/ `STJMediaViewer-1.88.7-portable.exe`（免安装） |
| macOS 14+（Universal，Apple Silicon + Intel） | `1.48.1` | `STJMediaViewer-1.48.1-macos-arm64-x86_64.dmg`（最新版见 `v1.48.1-macos`） |
| iPadOS / iOS 17+ | `0.3.1` | `STJMobile-0.3.1-unsigned.ipa`（未签名，需自行重签安装） |
| Android 8+ | `0.7.0` | `STJMediaViewer-Android-0.7.0.apk` |

历史单独发行版（已全部迁入本仓库，可直接下载）：
- macOS：`v1.36.0-macos` … [`v1.48.1-macos`](https://gitcode.com/TMR2333/stj-media-viewer/releases/tag/v1.48.1-macos)（本仓库 releases 里可查全部版本）
- iPadOS / iOS：`v0.1.1-ios` … [`v0.3.1-ios`](https://gitcode.com/TMR2333/stj-media-viewer/releases/tag/v0.3.1-ios)
- Windows / Android：[主项目 releases](https://gitcode.com/TMR2333/stj-media-viewer/releases)；更早的 `v1.25.0-macos`…`v1.35.0-macos` 在原独立仓库存档

首次打开（ad-hoc 签名，无 Apple Developer ID / 公证）：右键 App →「打开」→ 再点「打开」。

> 两个平台的数据文件互通：macOS 版打开 Windows 版扫描出来的 `catalog.db` 即可直接浏览、编辑，编辑结果 Windows 版也认得（schema 与 `is_pick` / `__unset__` / 多主题等语义一致）。

## 打开目录即浏览：直接读目录，不在素材目录里留任何文件

左下角「打开图片文件夹…」**不再要求、也不会创建 `catalog.db`**：选中任意图片目录即可直接浏览。
1.43.0 起只保留单目录浏览——多目录标签页已移除；1.44.0 起顶部标签条改为**筛选快照**（同一个目录里保存多组搜索/筛选/排序，标签之间切换，`⌘T` 新建）。

- 一次浏览一个目录；`⌘O` 换目录时先索引再显示，左上角标题与面包屑会跟着更新。
- 索引与编辑结果统一存在应用自己的**工作区库**：`~/Library/Application Support/STJMediaViewer/workspace.sqlite`。
- 缩略图缓存也在应用目录：`~/Library/Application Support/STJMediaViewer/Cache/thumbs`。
- 素材目录**保持只读**：不新建 `catalog.db`、不生成 `Cache/`、不改动任何文件（删除素材仍按用户操作进废纸篓）。
- 仍然兼容旧模式：`⌥⌘O` 可以打开带 `catalog.db` 的素材库（与 Windows 版共用），此时编辑直接写回该库。

## 截图

| 素材库（浅色） | 素材库（深色） |
| --- | --- |
| ![素材库浅色](shots/main-light.png) | ![素材库深色](shots/main-dark.png) |

| 检视面板 | 画廊（视频 + LUT） |
| --- | --- |
| ![检视面板](shots/inspector-light.png) | ![画廊](shots/gallery-dark.png) |

| 地图视图 | 时间线 |
| --- | --- |
| ![地图](shots/map-light.png) | ![时间线](shots/timeline-light.png) |

| 重复项检测 | 云相册（WebDAV 远端相册） |
| --- | --- |
| ![重复项](shots/duplicates-light.png) | ![云相册](shots/cloud-album-light.png) |

| 地图页（列表 + 聚合 + 逆地理） | 画面搜索（以图搜图） |
| --- | --- |
| ![地图](shots/map-light.png) | ![画面搜索](shots/visual-search-light.png) |

| AI 打标队列（浅色） | AI 打标队列（深色） |
| --- | --- |
| ![AI 队列](shots/ai-queue-light.png) | ![AI 队列深色](shots/ai-queue-dark.png) |

| 空结果引导（浅色） | 空结果引导（深色） |
| --- | --- |
| ![空态](shots/empty-filter-light.png) | ![空态深色](shots/empty-filter-dark.png) |

| 导卡面板（存储卡导入） | 临时素材库（橙色标签） |
| --- | --- |
| ![导卡面板](shots/workspace-card-import.png) | ![临时素材库](shots/workspace-temporary-library.png) |
| ![局域网互传](shots/localsend-light.png) | ![接收确认](shots/localsend-incoming-dark.png) |

| 预览浮层（空格打开，触控板捏合缩放） |
| --- |
| ![预览浮层](shots/preview-overlay.png) |

| 云相册预览 | 地图（深色） |
| --- | --- |
| ![云相册预览](shots/cloud-album-preview.png) | ![地图深色](shots/map-dark.png) |

| 首次引导 | 云同步设置 |
| --- | --- |
| ![引导](shots/onboarding-light.png) | ![云同步设置](shots/cloud-settings-light.png) |

| RAW+JPG 合并显示 | 媒体库设置（配对与分库开关） |
| --- | --- |
| ![RAW+JPG 合并](shots/raw-jpg-merge.png) | ![媒体库设置](shots/settings-media.png) |

| 设置与图片数据迁移（跨平台） | 音效库（波形 + 试听） |
| --- | --- |
| ![设置与图片数据迁移](shots/settings-exchange.png) | ![音效库](shots/sound-library-light.png) |

| 音效库（素材块网格，波形统一对齐，空格播放暂停） | 音频素材卡片（波形 + 播放） |
| --- | --- |
| ![音效库](shots/sound-library-blocks-dark.png) | ![音频卡片](shots/sound-library-selected.png) |

**iPadOS / iOS 预览（iOS 0.3.1 起，模拟器截图）**

| iPad 网格（侧栏计数 + 图片/视频分库） | iPad 检视面板（评分/色标/元数据） |
| --- | --- |
| ![iPad 网格](shots/ipad-main.png) | ![iPad 检视](shots/ipad-inspector.png) |

| iPad 系统相册（PhotoKit） | 相册大图浏览（收藏/翻页） |
| --- | --- |
| ![iPad 相册](shots/ipad-photos.png) | ![相册大图](shots/ipad-photo-viewer.png) |

| 素材库多选（批量精选/废片） | iPad 云相册（WebDAV 远端网格） |
| --- | --- |
| ![iPad 多选](shots/ipad-multiselect.png) | ![iPad 云相册](shots/ipad-cloud-album.png) |

| 云相册导入后自动建目录索引 |
| --- |
| ![iPad 云相册导入](shots/ipad-cloud-import.png) |

> macOS 截图来自 1.40.1 发布包实机运行（主窗口 1800×1053，设置窗口 1120×1576，Retina 2x 缩小）。iPad 截图来自 iOS 26.5 模拟器（iPad Pro 13" M4，2064×2752 缩至 1600 宽）。Liquid Glass 只在 macOS 26 上呈现，旧系统自动回退半透明材质。

## 快捷键

| 场景 | 快捷键 | 说明 |
| --- | --- | --- |
| 通用 | `⌘O` | 打开图片文件夹（单目录浏览，直接识别，不需要 catalog.db） |
| | `⌥⌘O` | 打开旧版素材库文件（目录里的 `catalog.db`） |
| | `⌘I` | 扫描导入目录（写入当前工作区库） |
| | `⌘F` | 聚焦搜索框 |
| | `⌥⌘L` | 打开云相册（WebDAV 远端浏览 / 导入 / 上传） |
| | `⌥⌘S` | 打开音效库（音频素材试听 / 搜索 / 分组） |
| | `⇧⌘F` | 画面搜索（以图搜图，与网格互斥） |
| | `⌘A` / `⇧⌘A` | 全选当前筛选结果 / 取消选择 |
| | `⌘1`–`⌘9` | 跳到第 N 个筛选标签 |
| | `⌥⌘1`–`⌥⌘4` | 小 / 中 / 大网格 / 列表 |
| | `⌘⌥S` / `⌘⌥I` | 侧栏 / 检视面板开关 |
| | `⌘,` | 设置 |
| | `⇧⌘X` / `⇧⌘I` | 导出 / 导入设置与图片数据（跨平台 JSON） |
| 网格 | `空格` | QuickLook 快速预览（系统面板） |
| | 触摸板捏合 / `⌃`+滚轮 | 实时调整网格单元大小（96–320 pt，会记住上次宽度） |
| | `↩` 或双击 | 内置画廊预览（与 Windows 一致） |
| 文件 | `⌃⌘C` | 导卡：查看并导入存储卡素材 |
| | `⌘↩` / `⌥⌘R` | 用默认应用打开 / 在 Finder 中显示 |
| | `←` `→` `↑` `↓` | 移动选中 |
| | `0`–`5` | 设置评分 |
| | `6` `7` `8` `9` | 色标 红 / 黄 / 绿 / 蓝 |
| | `P` / `X` | 标记选用 / 废片 |
| | `Home` / `End` | 选中首张 / 末张 |
| | `⌘⌫` / `⇧⌘⌫` | 移到废纸篓 / 批量删除 |
| 画廊 | `←` `→` / `Home` `End` | 上一张 / 下一张、首末 |
| | `0`–`5` / `6`–`9` / `P` `X` | 评分 / 色标 / 选用与废片 |
| | `Esc` | 关闭画廊 |
| 素材 | `⌥⌘A` | AI 打标所选 |
| | `⌥⌘D` | 查找重复项 |
| | `⌥⌘P` | 导出 JPG+RAW 配对 |
| | `⌥⌘W` | 导出带水印 JPEG |
| | `⌥⌘U` / `⌥⌘L` | 上传所选到 WebDAV / 浏览云端 |
| | `⌥⌘T` / `⌥⌘M` | 时间线视图 / 地图视图 |
| | `⇧⌘P` / `⌥⌘⌫` | 手动配对 RAW+JPG / 删除废片 |
| | `⌥⌘J` | AI 打标队列 |
| | `⌘T` / `⇧⌘W` / `⌃Tab` | 新建标签 / 关闭标签 / 下一个标签 |
| | `⇧⌘G` | 画廊 |
| | `⇧⌘B` / `⌥⌘B` | 备份 / 恢复素材库 |
| | `⌥⌘E` | 写入 XMP 侧车 |

## 与 Windows 版对齐情况

同一份 `catalog.db`、同一套语义（`is_pick` 三态、`__unset__` 空值并集、多主题命中、缩略图键），交互尽量照搬 Windows 的节奏：

| 维度 | 对齐情况 |
| --- | --- |
| 数据与写入 | ✅ 完全一致：扫描导入、批量编辑、评分/色标/选用、合集、合并组、整理路径回写、XMP 读写、AI 字段 |
| 网格与选择 | ✅ 四档密度（含列表）、框选、⌘/⇧ 多选、方向键、悬停快捷按钮、色标条、合并组/AI 角标 |
| 右键菜单 | ✅ 顺序与 Windows 一致：评分 → 色标 → 选用/废片 → 打开类（含复制路径/文件名）→ 合并组 → AI/XMP/导出 → 合集 → 移入废纸篓（确认框带数量与体积） |
| 快捷键 | ✅ 画廊/网格的 `0–5` `6–9` `P` `X` `←→` `Home/End` 与 Windows 一致 |
| 状态栏 | ✅ 状态文本 9 秒回落「就绪」、素材/筛选/已选计数、错误常驻；进度条覆盖导入/云同步/AI |
| 检视面板 | ✅ 元数据 + 可编辑字段；⌘ 多选时批量立即写入（与 Windows 同策略） |
| 平台差异 | ⚠️ 保留 macOS 原生习惯：搜索框在素材库顶部条、系统 QuickLook（空格）、菜单栏与快捷键表、Liquid Glass 材质；双击=内置画廊、`⌘↩`=外部打开（Windows 用资源管理器双击） |
| 暂未提供 | ⚠️ Windows 的「导入计划/设备枚举/RAW+JPEG 自动配对导入」与「整理撤销」、自动更新器；macOS 侧以扫描导入 + 备份/恢复兜底 |

## 已实现（P0/P1）

| 能力 | 说明 |
| --- | --- |
| 三栏骨架 | `NavigationSplitView`：侧栏（全部素材 / 图片素材 / 视频素材 / 智能分类 / 合并组 / 合集 / 工具）+ 网格/列表 + `.inspector` 检视面板 |
| 单目录浏览 | `⌘O` 打开图片文件夹并自动索引，换目录即切换素材库；打开过的目录记在工作区库里，重启后恢复上次目录 |
| 打开旧素材库 | `⌥⌘O` 选择含 `catalog.db` 的目录（与 Windows 版共用同一份库） |
| 扫描导入 | `⌘I` 选目录：没有 `catalog.db` 时按 Windows 兼容 schema 建库；已有库则增量扫描（按路径/大小/修改时间跳过未变文件）；自动生成 `Cache/thumbs` 缩略图并写 `thumb_key`；重复导入保留用户评分/主题等编辑 |
| 网格 / 列表 | 密度小 / 中 / 大 / 列表；`⌘1`–`⌘4` 切换；触摸板捏合或 `⌃`+滚轮实时缩放单元宽度（96–320 pt），缩放值持久化 |
| 选择 | 单击、⌘ 点、⇧ 点范围选择、`⌘A` 全选、方向键移动、Esc 取消 |
| 预览 | `空格` QuickLook（QLPreviewPanel），`↩` 用默认应用打开，右键「在 Finder 中显示」 |
| 画廊 | `⇧⌘G` 全屏画廊：大图 + `←/→` 翻页（在当前筛选结果内循环到头即停）、Esc 关闭 |
| RAW+JPG 合并显示 | 默认开启：同目录同基名的 RAW+JPG 只占一格（优先 RAW，角标写「RAW+JPG」），隐藏 JPG 伴生行；设置 → 媒体库或「查看」菜单可关闭 |
| 筛选 | 类型 / 格式 / 年份 / 城市 / 相机 / 主题 / 影调 / 评分 / 色标 / 选用 / 调色 / Log / 未填写 |
| 快捷筛选 | 精选、废片、评分 ≥4、已调色、Log、城市未填写、主题未填写 |
| 搜索排序 | 文件名/关键词/城市多关键词搜索；拍摄时间/文件名/修改时间/大小/评分/入库时间排序 |
| 检视 + 编辑 | 只读元数据 + 评分、色标、选用（三态）、城市、省份、国家、主题、影调、Log、调色状态 |
| 批量填写 | `⇧⌘E`：只写勾选字段，应用到全部选中项（含合并组成员） |
| 合集 | 新建/重命名/删除、加入/移出所选；侧栏计数 |
| 合并组 | 封面 + 展开组内成员（展开后网格显示全组） |
| 框选多选 | 网格空白处拖动框选（橡皮筋），拖动过程中实时更新选中，`⇧` 叠加、`⌘` 反向；空白单击清除选择 |
| 重复项检测 | `⌥⌘D`：按大小/像素/时长聚类后用文件头哈希确认，面板列出分组、可回收空间与建议保留项 |
| 整理动作 | 素材菜单「整理所选 → 复制到… / 移动到…」：按 `{date}/{year}/{city}/{original}` 等模板分目录重命名，重名自动加序号；移动后回写数据库路径，**XMP 侧车跟随移动**（1.44.0） |
| 导出/系统集成 | 拖到 Finder 或其它 App、`⌥⌘P` 导出 JPG+RAW 配对、写入 XMP 侧车、移到废纸篓（回收站） |
| 导入/整理 | 扫描导入（`⌘I`，自动建 Windows 兼容库 + 缩略图 + 增量更新）、重复项检测（`⌥⌘D`）、模板复制/移动；导入时读取 `.xmp` 侧车回填评分/色标/城市/国家/省份/标题/说明/作者/关键词/GPS（库内已有编辑优先）；「写入 XMP 侧车」`⌥⌘E` 与 Windows 同格式写出（`rdf:Description` 合并、保留未知字段、幂等），WGS84 同时写 DMS+Ref |
| 时间线 | `⌥⌘T` 或工具栏按钮：按拍摄日分组的横向缩略图带，日期倒序，未标注日期排最后 |
| 库备份/恢复 | 「文件 → 备份素材库…」`⇧⌘B` 把 catalog.db（含 WAL 边车）+ Cache/thumbs 复制到带时间戳的备份目录并写 `backup-info.json`；「从备份恢复…」`⌥⌘B` 替换库并把旧库改名 `catalog.db.restore-时间戳` 保留 |
| 水印导出 | `⌥⌘W` 导出所选为 JPEG，水印文字/位置/透明度/相机型号在 设置 → 媒体库 配置；从原图（非缩略图）叠加后另存为 `原文件名_水印.jpg` |
| 首次引导 | 首次启动显示欢迎页：选择现有素材库 / 导入目录 / 快捷键速查；可从设置重新触发 |
| AI 打标 | ⌥⌘A 或素材菜单：OpenAI 兼容 `chat/completions`（设置 → AI 填 BaseUrl/模型/Key），图片 data URI 发送；写回多主题首位、影调、关键词并集、AI 主体/情绪/质量分 |
| 地图视图 | `⌥⌘M` 或工具栏「地图」：左侧地图 + 右侧「带位置的素材」列表（搜索/缩略图/地点/时间），密集点自动聚合为编号气泡，点聚合可展开；地图点选联动网格选中、双击进画廊；右键/长按可直接为素材写入坐标（900ms 防抖刷新），自动缩放到当前筛选结果 |
| LUT 预览 | 数据目录 `LUTs/` 下放 `.cube` 文件，画廊标题栏「LUT」菜单即时预览（`CIColorCube`，r 最快序解析） |
| 视频播放 | 画廊中视频直接用 `AVPlayerView` 播放（播放/进度/音量/全屏），不再只显示静态封面 |
| 云相册 | `⌥⌘L` 或侧栏「工具 → 云相册」：把 WebDAV 远端目录当作相册浏览（递归列媒体、本地缩略图缓存、双击/长按看大图），选中后一键「导入」到本地目录并自动索引为新素材库目录；「上传本地所选」按 平铺/年月/地点/年月+设备 分类上传（XMP 边车同目录、上传后核验远端大小）。原来分散的「上传所选」「浏览云端」已合并到此入口 |
| 音效库 | `⌥⌘S`、工具栏「波形」按钮或视图菜单：在主窗口内容区切换到音效库页面（与时间线/地图同级，不是独立弹窗），按目录分组、每组一排**素材块**；块内波形区固定高度、多块之间波形与两端时间刻度完全对齐，**空格键播放/暂停**（输入框编辑时不拦截），单击波形试听/暂停、在波形上拖动从落点起播、双击回到素材库定位。网格与检视面板也会显示波形与播放按钮，侧栏新增「音效素材」分区（计数与筛选联动） |
| 多筛选标签页 | 顶部标签条（`⌘T` 新建 / `⇧⌘W` 关闭 / `⌃Tab` 切换 / `⌘1`–`⌘9` 跳转 / 双击重命名），每个标签保存独立的搜索词、侧栏筛选、排序与选中位置；关闭应用后恢复上次标签集 |
| 画面搜索 | `⇧⌘F`：Vision `VNGenerateImageFeaturePrintRequest`（768 维）本地提取特征，写 `catalog.db` 的 `clip_embeddings` 表；以图搜图、阈值滑杆、相似度角标；文搜图因无本地 CLIP 模型而显式禁用 |
| 位置与批量元数据 | 设置 → 媒体库「位置反查补全」：选中带坐标的素材后可反查国家/省份/城市写入 `placeText`（`CLGeocoder`，100m 网格缓存，1.1s 节流）；批量编辑面板新增拍摄时间、相机、设备标识、标题、关键词追加与自定义字段；整理模板新增 `{place}` |
| 手动配对 RAW+JPG | `⇧⌘P`：选中的 JPG 与 RAW 按顺序配对，JPG 改名为 RAW 基名，随后回写路径并重扫（Windows「合并组」同一语义） |
| 废片清理 | 素材菜单「删除废片…」`⌥⌘⌫`：先确认数量与体积，再进废纸篓（`NSWorkspace.recycle`）并从库中删除；侧栏「废片」入口同步 |
| 质量分排序 | 排序菜单新增「质量分」，`quality_score IS NULL` 的素材恒排最后（Windows 同语义） |
| AI 打标队列 | `⌥⌘J` 或侧栏「工具 → AI 队列…」：批量打标任务排队执行，逐批显示等待/进行/完成/失败、进度条与错误原因，可暂停/继续、重试失败、清空已结束、取消全部 |
| 转码评估 | `docs/macos-transcode.md`：对照 Windows ffmpeg 转码实现，评估 AVFoundation/VideoToolbox 方案可等价约 80%，AV1/VP9/mkv/remux 需检测到系统 ffmpeg 才启用（本轮不实现） |
| 侧栏工具区 | 侧栏底部「工具」分区：扫描导入、快速批量填写、AI 打标、AI 队列、导出带水印、查找重复项、清理废片、云相册、备份/恢复，按选中状态自动启用 |
| 设置与图片数据迁移 | `⇧⌘X` 导出 / `⇧⌘I` 导入：把界面设置 + 评分/色标/选用/地点/主题/影调/关键词/标题/调色状态打包成跨平台 JSON（`stj-media-viewer/exchange` v1），与 Windows 版互通；可选「只填空字段」或「覆盖已有值」 |
| 外观 | 跟随系统 / 浅色 / 深色；中文界面；语义字号 |
| 日志 | `~/Library/Logs/STJMediaViewer/app.log`（导航面包屑 `[nav]`、网络一行摘要 `[net]`、5MB 轮转） |
| API Key | 存 macOS 钥匙串（`com.stjarnaperspective.stjmediaviewer`），不写数据库 |

## 云相册（WebDAV）

「云相册」把 WebDAV 服务端的目录当成一个相册来用，替代了原来分散的「上传所选」与「浏览云端」两个入口：

- 入口：侧栏「工具 → 云相册…」或菜单 `⌥⌘L`；先在 设置 → 云同步 填服务器地址 / 账号 / 口令 / 远端根目录，并可用「测试连接」跑一遍六步诊断。

> **兼容性（1.42.1 起）**：支持 endpoint 自带路径前缀的 WebDAV 服务（例如 123 云盘 `https://webdav.123pan.cn/webdav`）——协议里的 `href` 会带 `/webdav/` 前缀，客户端会自动对齐；子目录递归会逐级拼接父路径，个别目录 403/404 不会让整个相册失败。
>
> **缓存策略（1.42.1 起）**：网格缩略图下载到临时目录、解码后立即删除，不再把原图（RAW/视频动辄几十 MB）长期写进 `CloudCache`；`CloudCache` 仅存你主动预览/导入时的文件，并在打开云相册时按 512 MB 上限自动清理。
- 浏览与预览：递归列出远端媒体（图片 + 视频，最多 4 层、5000 个），缩略图下载到应用工作区缓存 `CloudCache/`（不写素材目录），双击或长按看大图。
- 导入：勾选远端素材 →「导入所选」，下载到 `~/Pictures/STJ Media Viewer/云相册导入-时间戳/`，随后自动作为新素材库目录建立索引，评分/色标/主题/AI/整理等全部可用。
- 导出：在素材库里选好素材 → 云相册里点「上传本地所选」，按设置的布局（平铺 / 年月 / 地点 / 年月+设备）上传，含 XMP 边车，并在上传后核验远端大小。
- iPad / iPhone 端同一套逻辑：侧栏「工具 → 云相册（WebDAV）」，网格选择后「导入 N」，也可以把本地所选上传到云端。

## 音效库（音频素材）

1.43.0 起素材库支持音频：扫描时把 `wav / mp3 / m4a / aac / flac / ogg / opus / aiff / aif / wma / caf`
识别为 `kind = 3` 的音频素材（与 Windows 版 `SoundService.AudioExtensions` 一致），时长写入 `duration_ms`。

- **入口**：工具栏「波形」按钮、菜单 `⌥⌘S` 或视图菜单「音效库视图」；侧栏「素材库」分组下的「音效素材」是按类型筛选（和图片/视频一样），不再在「工具」区重复放一个入口。
- **界面位置**：音效库是主窗口内容区里的一个页面（工具栏 `⌥⌘S` 或侧栏「工具 → 音效库」切换，与时间线/地图同级），不再以独立弹窗打开；页面顶部有搜索框和「返回网格」。
- **素材块**：按目录分组（`音效/环境`、`音效/界面`…），每组一排自适应网格卡片，卡片 = 波形块 + 名称 + 时长/格式/体积；波形区固定 76pt 高、统一内边距，所以同一排卡片的波形起点、波形高度、`0:00`/总时长刻度都在同一基线上，不会因为文件名长短而错位。
- **播放头**：波形块带蓝色播放头，在波形上拖动会从落点起播并实时移动播放头；播完停在末尾时播放头自动隐藏，不会和卡片描边混在一起。
- **空格键**：音效库页内按空格播放/暂停——正在播/暂停的素材优先，否则播当前选中块，再否则播第一个；搜索框正在输入时不拦截。页面右下角常驻「空格：播放 / 暂停」提示。
- **试听**：单击波形即播放/暂停（`AVAudioPlayer`），页面底部唯一媒体控制条可拖动 seek / 停止；双击卡片把该素材带回素材库网格定位。
- **网格与检视**：音频卡片用波形占位（不再显示「—」尺寸），右上角带「音频」角标，中间是播放/暂停按钮；检视面板显示波形块、时长与精简元数据。
- **波形生成**：`STJCore/Audio.swift` 用 `AVAssetReader` 读 PCM → 分桶取峰值归一化 → `CGContext` 画竖条，结果按「路径 + 桶数 + 尺寸」缓存；
  波形以模板图渲染，浅色/深色外观自动上色（不会出现浅色下白底白波形的坑）。
- 本机没有 ffmpeg 也能用：时长探测优先 `AVAudioPlayer`，退回 `AVURLAsset`；不生成音频缩略图文件，只缓存解码后的波形。

## 画面搜索（以图搜图）

1.44.0 起支持「用一张图找相似画面」：不依赖网络与外部模型，用系统 Vision 在本地提取图像特征。

- **入口**：工具栏放大镜按钮、视图菜单「画面搜索」或 `⇧⌘F`；页面在主窗口内容区，与时间线 / 地图 / 音效库同级、互斥。
- **索引**：首次进入自动为当前素材库建立索引（图片与视频封面，`VNGenerateImageFeaturePrintRequest`，768 维），向量写入 `catalog.db` 的 `clip_embeddings` 表；增量为缺失素材补索引，切库/删除素材后自动清理陈旧行，不复制图片、不上传任何数据。
- **搜索**：在网格里选一张图 →「用所选图片搜索」，或「从文件选择…」/ 直接把图片拖进页面；结果按余弦相似度排序，卡片角标显示 1.00 起的排名分、底部显示相似度百分比。
- **交互**：相似度阈值滑杆（0.15–0.75）即时重排；双击结果在画廊查看，右键可回到网格定位 / 用默认应用打开 / 在 Finder 中显示；`Esc` 返回网格。
- **状态**：右上角胶囊显示「已索引 N/M」，索引中显示进度并可取消；索引失败的素材会以橙色提示汇总，可用菜单里的「重建索引（当前素材库）」重试。
- **文字搜索（CLIP）**：本交付环境没有 CLIP 文本模型文件、也无法联网下载，页面会明确提示不可用而不是假装能搜；索引表与 `model` 字段已为后续接入预留。
- 截图：[浅色](shots/visual-search-light.png) / [深色](shots/visual-search-dark.png)。

## 跨平台迁移：设置与图片数据导入导出

macOS 与 Windows 共用同一套 `catalog.db` schema，因此编辑数据理论上互通；这个功能解决的是「把编辑成果与界面偏好快速带到另一台机器/另一个平台」。

- **入口**：文件菜单 `⇧⌘X` 导出、`⇧⌘I` 导入；或 设置 → 通用 → 「设置与图片数据迁移」。命令行：`stjcheck --export-exchange 文件.json` / `--import-exchange 文件.json --merge fill|overwrite`。
- **导出内容**：界面设置（外观、密度、排序、面板开关、RAW+JPG 折叠）+ 每条素材的用户编辑（评分、色标、选用三态、国家/省份/城市、主题、影调、关键词、标题、调色状态）+ 合集与成员。
- **不导出**：任何密钥（AI Key、WebDAV 口令）、缓存路径、水印样式（两端水印模型不同）、窗口/日志等本机状态。**不移动/不删除任何媒体文件**。
- **匹配规则**：素材以 `fileName`（小写）+ `sizeBytes` 为主键，`relativePath` 仅用于消歧；匹配不到的条目只在导入预览里统计，不会凭空创建素材行。
- **合并策略**：`fillEmpty`（默认，只填空字段，保留本机已有编辑）/ `overwrite`（用文件里的值覆盖已有值）。
- 格式契约与 Windows 侧实现指引见 [docs/windows-exchange-prompt.md](docs/windows-exchange-prompt.md)。

## 移动端（iPadOS / iOS，实验性）

1.40.0 起 `Sources/STJCore` 已平台无关（去掉 AppKit 依赖），同一份数据模型、SQLite、筛选、
缩略图、导入、AI、LUT、WebDAV、设置迁移都能在 iOS 上编译；`ios/` 下是 iPad P0 的 SwiftUI 界面。

- 代码：`ios/Package.swift`（`STJMobile` 库）+ `ios/Sources/STJMobile/`（侧栏 / 网格 / 检视 / 画廊 / 筛选 / 设置 / 系统相册）
- **系统相册**：侧栏「相册」直接读取 iOS 照片库（PhotoKit，浏览 + 收藏切换）；「多选 → 导入 N」可把原图导出到 `Documents/相册导入-*` 并自动索引成新素材库目录，导入后即可评分/色标/AI
- **多选**：素材库与相册都有「多选」按钮，支持批量精选/废片/全选（相册多选后直接导入素材库）
- 模拟器：`bash ios/build-sim-app.sh --install` 产出 `dist/STJMobile.app` 并装进已启动的模拟器
- 真机 IPA：`bash ios/build-ipa.sh` 产出 `dist/STJMobile-<版本>-unsigned.ipa`（未签名，需自签后安装）
- 已发布 IPA：[v0.2.1-ios](https://gitcode.com/TMR2333/stj-media-viewer-macos/releases/tag/v0.2.1-ios)（`STJMobile-0.2.1-unsigned.ipa`，arm64，最低 iOS 17.0；含系统相册与相册导入）
- 范围与路线：[docs/mobile-scope.md](docs/mobile-scope.md)

### 安装到 iPhone / iPad（未签名 IPA）

仓库里的 IPA 是**未签名**的（本机没有 Apple 开发证书，无法产出可直接安装的签名包），
需要用自己的 Apple ID 重签一次，三种常见方式：

1. **Sideloadly**（Windows/macOS 图形工具）：连设备 → 拖入 IPA → 填 Apple ID → Start。
2. **AltStore / SideStore**：把 IPA 放进源或用「My Apps → +」导入。
3. **Xcode**：`Window → Devices and Simulators` → 拖入 IPA（Xcode 会用已登录账号重签）。

注意事项：
- 免费 Apple ID 签名 **7 天过期**，到期需重签；付费开发者账号可 1 年，才适合 TestFlight/App Store。
- 首次安装需在设备上「设置 → 通用 → VPN与设备管理」里信任开发者证书。
- 应用未上架 App Store，也无推送/CloudKit 等 entitlement；素材库放在 App 沙箱或「文件」App 目录。

## 构建

```bash
# 一键验证（清单解析 + 构建 + 单元测试 + stjcheck 自检，可按需打包）
bash scripts/verify.sh            # 加 --dmg 顺带产出 universal dmg

swift build -c release            # 只构建本机架构
bash scripts/build-dmg.sh         # universal (arm64 + x86_64) .app + .dmg
# 产物：dist/STJMediaViewer-1.42.0-macos-arm64-x86_64.dmg
```

> 云端 CI：`.cnb.yml` 在 GitCode 的 Linux Runner 上做清单/结构一致性校验；
> 真正的 `.app`/`.dmg` 需要 macOS 工具链（AppKit/SwiftUI/codesign），请在本机或
> 自建 macOS Runner 上执行 `bash scripts/verify.sh --dmg`。检查更新走 GitCode
> Releases API（设置 → 关于，或帮助菜单），不做自动替换（ad-hoc 签名自替换会打断 TCC 授权）。

可选的正式签名与公证：

```bash
export CODESIGN_IDENTITY="Developer ID Application: NAME (TEAMID)"
export NOTARY_PROFILE="stj-notary"
bash scripts/build-dmg.sh
```

没有 Developer ID 时脚本做 ad-hoc 签名，**用户首次打开需要右键 → 打开**（或
系统设置 → 隐私与安全性 → 仍要打开）。

## 直接运行

```bash
open "dist/STJMediaViewer.app"
# 或用启动参数指定素材库（便于自动化/截图验收）
"dist/STJMediaViewer.app/Contents/MacOS/STJMediaViewer" \
  -dataDirectory "$PWD/.testdata"
# 预置选中某条素材（无辅助功能权限时截图用）
... -dataDirectory "$PWD/.testdata" -preselectAssetID <asset-id>
```

## 自检与测试

```bash
cd macos
python3 scripts/make-sample-library.py --data-dir .testdata   # 重建样例库（Windows 全 schema）
swift build --target stjcheck && .build/debug/stjcheck --data-dir .testdata
swift test
```

`stjcheck` 覆盖：schema 兼容、各维度筛选、`__unset__` 并集、多主题命中、`is_pick` 三态、
排序、facet 计数、批量写库、合集 CRUD、合并组展开、XMP packet、缩略图键与缓存命中。
写操作一律在 catalog.db 的临时副本上做，不会污染样例库。

## 快捷键

| 快捷键 | 动作 |
| --- | --- |
| `⌘O` | 打开素材库 |
| `⌘R` | 刷新 |
| `⌘F` | 聚焦搜索框 |
| `⌘A` / `⇧⌘A` | 全选素材 / 取消选择 |
| `空格` | QuickLook 预览（再按关闭） |
| `↩` | 用默认应用打开 |
| `⌘⌫` | 移到废纸篓 |
| `⇧⌘E` | 批量填写 |
| `⌘⌥I` | 显示/隐藏检视面板 |
| `⌘1`–`⌘4` | 小/中/大网格、列表 |
| `⌘,` | 设置 |
| `⇧⌘G` | 画廊查看 |
| 方向键 | 移动选中（网格按行 4 个）；画廊内 `←/→` 翻页 |

## 数据契约（与 Windows 端一致）

- `is_pick` 三态：`1` 精选、`0` 废片、`NULL` 未标记（**不能**用「不等于 1」当废片）
- 未填写伪值 `__unset__` 在 Mac 端按 `IS NULL OR ''` 处理；与具体值筛选是**并集**
- 多主题：`themes_json` 数组，第一个是主主题 `theme`；按任意主题筛选都应命中
- 缩略图键：`路径 + 大小 + 修改时间 + 编辑状态 + LUT` 的 SHA-1（40 hex），缓存目录 `Cache/thumbs`
- 移动/重命名素材时同步更新 `full_path` 与 `file_name`（P2 整理功能实现时）
- 写库使用 SQLite 读写连接 + `busy_timeout`，写操作在事务内完成；WAL 库请连 `-wal/-shm` 一起拷贝

## 扫描导入（命令行等价入口）

```bash
# 扫描一个目录并写库（目录内无 catalog.db 会自动新建），打印新增/更新/跳过/缩略图数量
swift run -q stjcheck --import /path/to/media-folder
# 导入后可以接着用 app 打开该目录，或用自检确认库结构
swift run -q stjcheck --data-dir /path/to/media-folder
```

## 截图

`shots/` 下为浅色与深色调的验收截图（真实 app 以 `screencapture -l <windowid>` 截取，非设计稿）。
1.36.0 起截图体现 **Liquid Glass**：顶部筛选 chip 为玻璃胶囊、底部状态条为悬浮玻璃条、
画廊上下工具栏为深色玻璃浮层（见 `gallery-dark.png` / `main-dark.png`）。
主界面 `main-light.png` / `main-dark.png`，检视面板 `inspector-light.png` / `inspector-dark.png`，
画廊 `gallery-light.png` / `gallery-dark.png`，重复项面板 `duplicates-light.png`，
XMP 回填后的检视面板 `inspector-xmp-light.png`（导入 `/tmp/xmpdemo` 后截图），
云相册 `cloud-album-light.png` / `cloud-album-preview.png`、云同步设置页与上传进度 `cloud-settings-light.png` / `cloud-settings.png` / `cloud-sync-light.png` / `cloud-sync-dark.png`，
时间线 `timeline-light.png` / `timeline-dark.png`，画廊内视频播放 `video-gallery-dark.png`，
地图视图 `map-light.png`、画廊 LUT 预览 `gallery-lut-dark.png`、AI 打标结果 `inspector-ai-light.png`、
水印导出样例 `watermark-export.jpg`、首次引导 `onboarding-light.png`。

## 已知限制

- 从卡片拖到 Finder 只拖当前文件（SwiftUI `onDrag` 单 provider 限制）；JPG+RAW 配对导出用 `⌥⌘P` 菜单/快捷键，真正多文件拖拽待改用 `NSDraggingSession`
- 无 Developer ID 证书：发行版为 ad-hoc 签名，首次打开需右键 → 打开；如需分发给他人，建议用 Developer ID 签名 + 公证
- 本机若未授予「辅助功能」，外部脚本无法点击 UI；验收截图可用 `-preselectAssetID` / `-galleryAssetID` / `-openSettingsOnLaunch` 等启动参数
- Liquid Glass 需要 macOS 26（Tahoe）；macOS 14–15 自动回退为系统材质（`.regularMaterial`），布局一致
- AI 打标依赖 OpenAI 兼容接口（可填本机 mock），LUT 需自备 `.cube` 文件（放进 `数据目录/LUTs/`）

## 实现进度（M0–M5）

- **M0 数据层**：模型 / SQLite / Catalog 读写 / 缩略图 / 日志 / Keychain / XMP ✅
- **M1 P0**：三栏骨架 / 打开素材库 / 网格 / QuickLook / 双击 / 深浅色 / 设置 / 菜单 / 窗口恢复 / dmg ✅
- **M2 P1**：筛选全维度、快捷筛选、搜索、排序、密度、RAW+JPG 折叠、框选多选、配对导出、检视与批量编辑、合并组、合集、画廊 ✅（多文件拖拽待做）
- **M3 P2**：扫描导入（1.26.0）、重复项与整理（1.27.0）、XMP 读取回填（1.28.0）✅
- **M4 P3**：时间线与视频播放（1.30.0）、地图与 LUT（1.31.0）、AI 打标（1.32.0）✅
- **M5 P4**：WebDAV 上传与诊断（1.29.0）、双向同步/云端浏览（1.35.0）、水印与引导（1.33.0）、备份恢复与关于（1.34.0）✅
- **1.36.0**：Liquid Glass 界面适配（macOS 26+）
- **1.37.x–1.39.0**：Windows 交互对齐、检查更新、侧栏工具区、跨平台设置迁移、RAW+JPG 合并与图片/视频分库
- **1.40.0**：`STJCore` 去 AppKit 化（iOS 可编译）+ iPad P0 预览（侧栏/网格/检视/画廊/筛选/设置）

## 目录

```text
.
├── Sources/STJCore/          # 模型、SQLite、Catalog、缩略图、日志、Keychain、XMP、QuickLook、WebDAV、LUT、AI
├── Sources/STJMediaViewer/   # SwiftUI App：三栏、工具栏、检视、设置、菜单、快捷键、Liquid Glass
├── Sources/stjcheck/         # 命令行自检（含 --import / --dav-*）
├── Tests/STJCoreTests/       # XCTest（72 项）
├── Resources/                # Info.plist、AppIcon.png
├── scripts/build-dmg.sh      # universal 构建 + 签名 + dmg
├── scripts/make-sample-library.py
├── tools/MockWebDav/         # 测试用 WebDAV mock
├── tools/MockAiServer/       # 测试用 OpenAI 兼容 mock
├── ios/                      # iPadOS/iOS 端（STJMobile 库 + App 入口 + 模拟器打包脚本）
├── docs/                     # 实施说明、移动端范围与原始提示词存档
├── shots/                    # 验收截图
├── PLAN.md / CHANGELOG.md
└── Package.swift
```