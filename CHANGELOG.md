## v1.44.1 — 2026-12-11（macOS）

修复用户反馈的目录浏览三个问题（1.43/1.44 引入）：

- **切换「图片素材 / 视频素材」会冒出一堆其它素材库的素材**：侧栏切换时新建了空 `AssetFilter`，把目录作用域（`libraryIDs`）一起清掉了，过滤条件退化成「整个工作区所有库」，于是 `/tmp` 下的历史测试库素材混进来；切回图片素材同样受影响。现在侧栏只改「分类维度」（kind/精选/废片/未归类/合集/合并组），目录作用域、搜索词与其它筛选保持不变；「清除筛选」`⌥⌘L` 也保留当前目录作用域。核心逻辑抽到 `STJCore.AssetFilter.switchingSidebar(to:)` 并加 5 项测试。
- **左上角「音效素材」时有时无**：同一根因——作用域被清空时计数里会短暂出现别的库的音频素材，正常后又归零，侧栏行随之闪现。修复后行显隐只取决于当前目录内是否真有音频。
- **当前目录会漏掉外部新增的素材**：打开已建过索引的目录时，后台自动做一次增量扫描（`Importer.importFolder` 只补新增/变更，不阻塞界面），发现变化时刷新网格并提示「已补齐 N 个新素材」；另加菜单「重新扫描当前目录」`⇧⌘R` 可手动触发。
- 验收：`swift test` 200 个用例（1 skipped，0 failures，含 5 项新测试）、`stjcheck` 20 项 0 失败；真实素材目录 `导卡` 验证：全部 18 / 图片 7 / 视频 11，切侧栏不再混入其它库素材，截图 `shots/sidebar-scope-images.png`、`shots/sidebar-scope-videos.png`。

## v1.44.0 — 2026-12-10（macOS）

一次补齐 `docs/MACOS-PARITY-PLAN.md` 里对照 Windows v1.85.0 的 12 项缺口（9 个排期任务），
并把「AI 打标」升级为可排队的工作流。合并后全量验证：`swift test` 195 个用例（1 skipped，0 failures）、
`stjcheck` 20 项检查 0 失败。

### 新增 · 画面搜索（以图搜图，原计划 CLIP）
- 新的主窗口页面（工具栏「放大镜」/ 菜单 `⇧⌘F`/ 视图菜单），进入后自动为本素材库建立本地向量索引；支持「用所选图片搜索」「从文件选择…」与拖图入页，结果按余弦相似度排序，卡片显示相似度百分比与排序序号，可按阈值（0.15–0.75）过滤，双击在画廊查看、右键定位网格/Finder。
- 用系统 Vision `VNGenerateImageFeaturePrintRequest`（768 维，`revision 2`）本地提取图像特征，余弦检索后按缩略图尺寸重排 Top-20；索引写入 `catalog.db` 新增的 `clip_embeddings` 表（`asset_id/model/dim/vector/updated_at`），Windows 共用库不受影响，缺表自动创建。增量索引只处理缺失/尺寸不符的素材，切库、删除素材后自动清理陈旧行。
- 状态胶囊显示「已索引 N/M」，索引中提供进度与取消；菜单提供「重建索引（当前素材库）」；失败汇总为橙色提示。
- **文字描述搜索（CLIP）**：交付环境无可用的 CLIP 模型文件、也不能联网下载，页面显式提示「本地未内置」并禁用输入，不假装可用；`clip_embeddings` 与 `model` 字段已为后续接入预留。
- 新增 `STJCore/VisualSearch/`（`Vectors`、`VisionFeaturePrint`、`VisualSearchIndexer`、`VisualSearchQuery`、`VisualSearchStore`）与 13 项测试；截图 `shots/visual-search-light.png`、`shots/visual-search-dark.png`。

### 新增 · XMP 写入、跟随与找回
- `STJCore/XMPWriter.swift`：与 Windows 同格式写出 `rdf:Description`，合并已有文件、保留未知字段、重复写入幂等；GPS 同时写 DMS（`31,14.07402N`）与 Ref。「写入 XMP 侧车」`⌥⌘E` 使用新实现。
- `STJCore/XMPFiles.swift` + `XMPRepairService`：整理/移动素材时侧车跟随重命名；「找回未转移的 XMP…」按内容/时间/尺寸启发式把没跟上的侧车配回素材；`stjcheck --repair-xmp <目录>` 可离线修复。
- 扫描导入合并 `.xmp` 里的 GPS（此前只读评分/色标/地点等文本字段）。

### 新增 · 手动配对 RAW+JPG
- `STJCore/RawPairing.swift` + `⇧⌘P`「手动配对 RAW+JPG…」：选中的 JPG 与 RAW 按顺序配对，JPG 改名为 RAW 基名，回写 `full_path` 后重扫该目录，入库后自动折叠显示（与 Windows 合并组同语义）。

### 重做 · 地图页
- `MapView` 从单一地图改为「左地图 + 右带位置素材列表」：列表可搜索、按时间倒序、显示缩略图/地点/时间；密集点用网格聚合为编号气泡（可点击展开），自动缩放到当前筛选结果，地图点选联动网格选中，双击进画廊。
- 右键/长按地图可直接为所选素材写入坐标，900ms 防抖后重聚合。
- 新增 `STJCore/MapSupport.swift`（`MapCoordinate.rounded` 6 位、`MapViewport`、`Debouncer`/`ThrottleGate`）与 17 项测试。

### 新增 · 逆地理与批量元数据
- `STJCore/Geocoder.swift`：`CLGeocoder` 反查国家/省份/城市写入 `placeText`，100m 网格缓存 512 条、1.1s 节流、负结果缓存；设置 → 媒体库「位置反查补全」开关。
- 批量编辑面板新增 6 组折叠字段：拍摄时间、相机、设备标识、标题、关键词追加、自定义字段；`AssetPatch` 同步扩展；整理模板新增 `{place}`；检视面板增加坐标输入与「地图选点」sheet。

### 新增 · 多筛选标签页（M10）
- 顶部标签条（`LibraryTabBar`）：`⌘T` 新建、`⇧⌘W` 关闭、`⌃Tab` 切换、`⌘1`–`⌘9` 跳转、双击重命名、拖动排序；每个标签保存独立的 `searchText`/侧栏筛选/排序/选中位置，切换标签即恢复。
- 标签状态用 `TabState`/`LibraryTabs` 编解码，关闭应用后恢复上次标签集；`⌥⌘1`–`⌥⌘4` 接管原密度快捷键（`⌘1`–`⌘9` 归标签）。
- 新增 `STJCore/Tabs.swift` + 23 项测试。

### 新增 · 废片清理与质量分排序
- 素材菜单「删除废片…」`⌥⌘⌫`（侧栏「废片」入口同步）：先弹确认框（数量 + 体积），再 `NSWorkspace.recycle` 进废纸篓并从库中删除。
- 排序菜单新增「质量分」，`quality_score` 为 NULL 的素材恒排最后；新增 4 项测试。

### 新增 · AI 打标队列
- AI 打标从「一次调用」升级为队列：`⌥⌘J` 或侧栏「工具 → AI 队列…」打开面板，逐批显示等待/进行/完成/失败、进度条、错误原因与完成时间；可暂停/继续、重试失败、清空已结束、取消全部。
- 每批处理完立即写回并刷新网格；失败批不影响后续排队项；关闭面板后台继续跑。

### 变更
- **空态引导**：素材区在没有结果时给出可执行下一步（区分「库是空的」与「筛选后没有结果」），提供「清除全部筛选 / 画面搜索… / 扫描导入…」按钮；同时修正 `LibraryContentView` 的分支顺序——此前空库时音效库/地图页会被空态挡住。
- 检视面板空态改为左上对齐的标题 + 说明（限制换行宽度），不再因 `.inspector` 列宽变窄而错位。
- 文档：新增 `docs/macos-transcode.md`（视频转码/压缩可行性评估）与 `docs/MACOS-PARITY-PLAN.md`（缺口清单与排期映射）。

### 修复
- 空库/空筛选下无法进入音效库、地图、画面搜索的问题（分支顺序）。
- `seedAIQueuePreviewIfAvailable` 等 DEBUG 截图钩子；`-aiQueueOnLaunch` 填充示例队列。

## v1.43.4 — 2026-12-07（macOS）

- 去掉侧栏「工具」区重复的「音效库」入口：音效素材本来就已在「素材库」分组里按类型列出（图片/视频/音效），同一个名字出现两处容易误认成两个功能。
- 音效库页面改由工具栏「波形」按钮、菜单 `⌥⌘S` 与视图菜单「音效库视图」进入；「音效素材」筛选行为不变。

## v1.43.3 — 2026-12-07（macOS）

- **音效库改回素材块**：内容区从「行列表」改回自适应网格卡片（与主素材库卡片同一套观感），按目录分组、每组一排；卡片显示波形、名称、时长/格式/体积。
- **波形对齐**：卡片波形区固定 76pt 高、统一内边距，多张卡片的波形起点、高度、`0:00`/总时长刻度落在同一基线；播放按钮固定在波形右上角（material 圆底），不再遮挡波形中心。
- **空格播放/暂停**：音效库页内按空格切换播放/暂停（优先当前素材 → 选中块 → 第一个），搜索框编辑时不拦截；右下角显示快捷键提示。
- 播放完毕时隐藏播放头，避免与卡片蓝色描边混在一起。

## v1.43.2 — 2026-12-07（macOS）

### 变更
- **音效库改为「主窗口内页面 + 原列表结构」**：上一版把它做成了独立弹窗 + 横向时间线带，方向不对。现在音效库是主窗口内容区里的一个页面（工具栏 `⌥⌘S` / 侧栏「工具 → 音效库」/ 视图菜单切换，与时间线、地图同级），保留原来的按目录分组列表；`⌘R` 刷新、面包屑、检视面板都照常可用，页面顶部有搜索框与「返回网格」。
- 列表每行的波形块改成**迷你时间轴**：波形 + 两端 `0:00`/总时长刻度 + 蓝色播放头；在波形上拖动即从落点起播并实时移动播放头，短按仍当单击播放/暂停。
- 返回网格时自动停止试听；侧栏「音效库」行在当前页面时高亮。

## v1.43.1 — 2026-12-07（macOS）

### 变更
- **音效库改为时间线布局**：不再是竖向列表，而是「每个目录一条横向时间线带」——卡片本身就是一段迷你时间轴（波形 + `0:00`/总时长刻度 + 蓝色播放头），时长越长卡片越宽；分组标题显示「N 个 · 共 m:ss」，标题栏显示全部音频总时长。
- 交互对齐 Windows `SoundCard`：单击波形播放/暂停，在波形上拖动即从落点起播并实时移动播放头，底部唯一媒体控制条（进度滑块 + 停止）保留；右键菜单与双击名称定位素材库不变。
- 停止按钮从实心方块改为 `stop.circle`，避免在浅色模式下显示为一团黑色。
- DEBUG 验收钩子：`-soundPlayFirstOnLaunch <0…1>` 让第一条音频起播并定位，便于截图播放头。

### 修复
- 无（1.43.0 的功能与修复不变）。

## v1.43.0 — 2026-12-07（macOS）

### 新增
- **音效库（音频素材）**：扫描器识别 `wav/mp3/m4a/aac/flac/ogg/opus/aiff/aif/wma/caf` 为 `kind = 3` 音频素材（与 Windows `SoundService.AudioExtensions` 对齐），写入时长；新增 `STJCore/Audio.swift`（时长探测、PCM 分桶波形、`CGContext` 波形图 + 缓存）与 App 层 `AudioPreviewPlayer` / `AudioWaveformView` / `SoundLibraryView`（按目录分组的列表、搜索、单击试听、进度条 seek、双击定位）。
- 侧栏新增「音效素材」分区（计数与筛选联动）；网格卡片与检视面板显示波形与播放按钮，音频卡片副标题改为「时长 · 格式」并隐藏星级。
- 入口：侧栏「工具 → 音效库…」与菜单 `⌥⌘S`；工具区与快捷键表同步更新。
- 新增 8 项 `AudioSupportTests`（扩展名、时长、波形桶、波形图、扫描分类、`Asset.isAudio/kindText`）。

### 变更
- **网格实时缩放**：触摸板捏合或 `⌃`+滚轮实时调整网格单元宽度（96–320 pt），宽度持久化到 `gridCellWidth`；`⌘1`–`⌘4` 密度档位仍可用，切换档位时同步基准宽度。
- **框选实时选择**：橡皮筋拖动过程中即更新选中（以按下瞬间的选中集为基准，`⇧` 叠加、`⌘` 反向），松手收尾不再跳变。
- 移除多目录标签页：删除 `FolderTabBar` 与 `FolderTab` 状态，`⌘T` / `⇧⌘W` 一并移除，回到单目录浏览（"效果太差"）。
- 检视面板空态重做：未选择素材时改为左上对齐的标题 + 说明，限制换行宽度，不再因 `.inspector` 列宽变窄而溢出面板块。
- 修复浅色外观下波形图不可见：波形改为模板图 + `foregroundStyle` 上色，不再把 SwiftUI 层级样式转成 `CGColor`。
- 去重 `RootView` 里重复挂载的 `.task` / `.alert`（启动参数打开设置、错误弹窗各只保留一份）。

## v1.42.1 — 2026-11-23（macOS / iOS 0.3.1）

### 修复
- **带路径前缀的 WebDAV 云相册为空**：修复 `WebDAVClient.listEntries` 只按「远端根目录」计算 `href` 基准、忽略 endpoint 自带路径（如 123 云盘 `https://webdav.123pan.cn/webdav`）的问题——此前根目录会被误算成 `webdav`，后续请求全部 404，云相册显示「空的」。新增 `hrefBasePath`（endpoint 路径 + 远端根目录）统一换算相对路径。
- **云相册子目录路径未拼接父级**：修复 `CloudAlbum.listMedia` 递归时把子目录相对名直接当下一层路径的问题，第二级目录起请求地址缺少父路径导致 404；现在逐级拼接父路径。
- **云相册容错**：单个目录 403/404 不再让整个相册加载失败，仅记录日志（`云相册：跳过目录 …`）并继续。
- **云相册缩略图缓存膨胀**：网格缩略图改为下载到临时目录、解码后立即删除（不再把数十 MB 的原图长期缓存进 `CloudCache`，实测 3254 张可膨胀到 872 MB）；新增 `CloudAlbum.pruneCache(maxBytes: 512MB)` 在打开云相册时按时间清理。
- **调试构建不再触发钥匙串授权弹窗**：`SettingsStore` 在 DEBUG 下不再于 `init` 读取钥匙串，改用启动参数 `-webdavPassword` / `-aiAPIKey` 覆盖，便于无交互环境验收（release 行为不变）。

### 变更
- 新增 2 项回归测试：`testListEntriesStripsEndpointPathPrefix`、`testListMediaJoinsNestedPaths`（CloudAlbumTests 共 8 项，全量 84 项）。
- iOS 0.3.1：同步上述核心修复，iPad 云相册可正常列出 123 云盘内容。

## v1.42.0 — 全平台统一发行版

- 新增 tag `v1.42.0` 的**全平台统一发行版**：一个页面包含 Windows 1.28.1（Setup / portable）、macOS 1.42.0 dmg、iPadOS/iOS 0.3.0 IPA、Android 0.3.0 APK 共 5 个附件（约 317 MB），各平台单独发行版保留。
- README 下载区改为「全平台统一发行版」优先，并注明 Windows Setup 与 portable 在本版本为同一份二进制。

## v1.42.0 — 2026-11-23

### 新增
- **WebDAV 云相册（macOS + iPadOS / iOS）**：新增 `STJCore/CloudAlbum` 统一核心，把远端 WebDAV 目录当相册浏览——递归列媒体、缩略图按需下载并缓存到应用工作区 `CloudCache/`、双击预览大图（视频抽帧）；「导入所选」下载到 `~/Pictures/STJ Media Viewer/云相册导入-时间戳` 并自动建立目录标签页索引；「上传本地所选」复用 `CloudSync` 布局（平铺/年月/地点/年月+设备）与 XMP 边车、上传后核验远端大小。
- macOS 新增 `CloudAlbumModel` / `CloudAlbumView`（网格 + 选中 + 预览浮层 + 导入/上传进度）；iPad 新增 `MobileCloudAlbumModel` / `MobileCloudAlbumView`，侧栏「工具 → 云相册（WebDAV）」，设置页增加云相册服务器配置（地址/账号/口令/远端根目录/上传布局）。
- 新增 6 项 `CloudAlbumTests`（媒体过滤/缓存键/递归与深度限制/导入落盘/失败记录）。

### 变更
- **原有云同步合并进云相册**：侧栏与素材菜单的「上传所选到云端」「浏览云端…」合并为单个「云相册…」入口（`⌥⌘L`），上传改为在云相册内点「上传本地所选」；删除旧 `RemoteBrowserView`。
- 云相册导入目录放在 `~/Pictures/STJ Media Viewer/`（可写时），否则退回应用工作区；素材目录仍然只读。
- iOS 0.3.0：云相册、设置页云相册配置、模拟器构建脚本带 `-DDEBUG` 以便验收启动参数。

## v0.2.1-ios — 2026-11-23

### 新增
- **相册导入素材库**：相册「多选」后点「导入 N」把原图导出到 `Documents/相册导入-时间戳/` 并自动索引成一个目录标签页，导入后即可评分/色标/主题/AI（之前只能浏览与收藏）。
- **素材库多选**：工具栏新增「多选」按钮（照片网格同样叫「多选」），多选后可批量标精选/废片、全选；网格上显示勾选圈。

### 修复
- **图片边框对齐**：相册网格与素材卡片统一为方形裁切容器（`clipped()` + 圆角），修复缩略图溢出/高低不齐、边框错位。
- **iPad 搜索栏不再压住右侧检视面板**：搜索框从导航栏抽屉移到内容区顶部（自绘搜索框），检视面板独立在右侧，层级不再重叠。
- **软件 Logo 黑边**：iOS 图标改用全幅不透明版本（`ios/App/AppIcon.png`，无透明圆角），避免 iOS 把透明角渲染成黑边。
- **选择卡顿优化**：相册单元格改为不订阅全局模型（`Equatable` + 只读缓存同步取图），减少多选时全网格重绘与异步闪烁。
- 空态文案改为「还没有打开目录 / 打开图片文件夹…」，与不写素材目录的新逻辑一致。

---
## v0.2.0-ios — 2026-11-23

### 新增
- **系统相册（PhotoKit）**：iPad/iPhone 侧栏新增「相册」，可直接浏览 iOS 照片库里的照片（按拍摄时间倒序，最多 5000 张），网格缩略图 + 全屏翻页大图（`i / N`、日期、像素尺寸），支持在应用内切换「收藏」，并自动与系统「照片」App 同步。
- 相册与素材库解耦：相册内容不写入 `workspace.sqlite`，只做只读浏览 + 收藏；素材库/标签页功能不变。

### 变更
- 侧栏新增「系统相册」分区与相册入口；相册模式下工具栏提供刷新与张数统计。
- `Info.plist` 增加 `NSPhotoLibraryUsageDescription` / `NSPhotoLibraryAddUsageDescription` 中文说明；IPA 版本 0.2.0。

### 说明
- 首次进入相册会请求「照片」权限（只读/读写可选）；被拒绝时给出引导文案与重试按钮。
- 相册照片暂不支持评分/色标/主题等素材库级别的编辑，仅浏览与收藏（后续版本可扩展"导入到素材库"）。

---

## v1.41.0 — 2026-11-23

### 新增
- **目录标签页（macOS + iOS）**：顶部标签条在多个图片目录之间切换，`⌘O` 打开图片文件夹、`⌘T` 新建标签页、`⇧⌘W` 关闭，标签与当前激活项跨启动恢复。
- **不再绑定「素材库文件」**：左下角选择直接识别目录中的图片/视频，素材目录保持只读——不创建 `catalog.db`、不生成 `Cache/`；索引与编辑结果存进应用私有工作区库 `~/Library/Application Support/STJMediaViewer/workspace.sqlite`，缩略图缓存也移到应用目录。
- 仍保留旧入口 `⌥⌘O` 打开带 `catalog.db` 的素材库（与 Windows 版共用，编辑直接写回）。

### 变更
- `STJCore`：新增 `WorkspacePaths`（应用目录/工作区库/缓存根）、`AssetFilter.libraryIDs`（按库过滤）、`Catalog(databaseURL:)` 与 `Catalog.libraryID(forDirectory:)`；`Importer.importFolder` 支持 `databaseURL` / `cacheDirectory` 覆盖，导入不再写素材目录。
- 缩略图 QuickLook 失败时视频统一用 `AVAssetImageGenerator` 抽帧兜底（macOS + iOS）。
- iOS 端同步切换为工作区模式：`MobileLibraryModel` 不再要求目录里有 `catalog.db`，首次选择目录自动索引；IPA 版本号 0.1.2。

### 修复
- 目录标签过滤值改为 `libraries.id`（UUID）反查，修复切换标签后列表为空。
- 恢复标签页时补设 `dataDirectory`，修复重启后主区域显示"未打开"空态。
- 缩略图缓存改写工作区目录，修复索引时把 `Cache/thumbs` 写进用户素材目录的问题。

### 测试
- 新增 `Tests/STJCoreTests/WorkspaceTests.swift` 3 项：导入不在素材目录落文件、多目录按库隔离、`/tmp` 与 `/private/tmp` 解析为同一库；`swift test` 共 **75 项全过**，`stjcheck` 20 项全过。


## v1.40.1 — 2026-11-23

### 移动端修复（iPadOS / iOS 预览）
- 竖屏 iPad 三栏宽度收敛（侧栏 240–300、检视 260–360），检视面板不再被裁切；元数据行改为单行截断 + 值列自适应。
- 视频缩略图在 QuickLook 不可用时自动用 `AVAssetImageGenerator` 抽帧兜底，视频卡显示真实画面。
- 新增 `-preselectAssetID` 启动参数（模拟器无辅助功能权限时用于验收截图）。

### 说明
- macOS 端功能与 1.40.0 一致；本版主要同步移动端修复与截图文档。


## v1.40.0 — 2026-11-23

### 新增

- **iPadOS / iOS 预览（P0）**：`STJCore` 去掉 AppKit 依赖，可在 iOS 17+ 编译；
  新增 `ios/` 模块（侧栏、网格、检视面板、全屏画廊、筛选、设置）与 `ios/build-sim-app.sh`
  （无需 Xcode 工程即可打包模拟器 `.app`）。范围与路线见 `docs/mobile-scope.md`。

### 变更

- 核心层图像处理统一为 CoreGraphics/ImageIO（`ImageCodecs`）：缩略图、LUT 预览、水印、AI 打标
  不再依赖 `NSImage`；`QuickLookController`（QLPreviewPanel）移到 macOS App 层。
- XMP 侧车写入改为 `Data.write(options: .atomic)`（跨平台）；日志目录在 iOS 下落到 App 容器 `Library/Logs`。

### 验证

- `swift test`：72 项通过；`stjcheck --data-dir .testdata`：20 项通过；macOS 界面与 1.39.0 一致。
- iOS：`xcrun swiftc -sdk iphoneos -target arm64-apple-ios17.0 -typecheck` 核心层与 `STJMobile` 均 0 error。

## v1.39.0 — 2026-11-22

RAW+JPG 合并显示（默认开启）与图片 / 视频分库显示。

### 新增
- **RAW+JPG 合并显示**：同目录、同基名的 `RAW` 与 `JPG` 在网格/列表里只占一格，优先显示 RAW，并在角标上写明「RAW+JPG」；设置 → 媒体库或「查看」菜单可关闭（关闭后两种格式各自成条）。
  - 配对判定在 SQL 里用「同目录 + 同基名 + 存在 JPG 伴生」完成，`Asset.hasJpegSibling` 暴露给卡片角标；对没有 RAW 的库无额外影响。
- **图片 / 视频分库显示**：设置 → 媒体库新增开关「图片与视频分库显示」（默认开启）。开启后侧栏「素材库」拆成「全部素材 / 图片素材 / 视频素材」三个入口并各带计数，原来的精选 / 废片 / 未归类归入「智能分类」小节；合并组、合集、工具区保持不变。
- 侧栏计数来自分面（facets），不必额外查询。

### 修复
- 折叠 RAW+JPG 时导出交换文件只包含封面，组内隐藏成员缺数据的遗留问题（1.38.0 已修，此版本不再回归）。

### 验证
- `swift test`：73 项 0 失败（新增 2 项：配对标记检测、合并显示后仅剩 RAW）；`stjcheck --data-dir .testdata`：20 项 0 失败。

## v1.38.0 — 2026-11-22

跨平台「设置与图片数据」导入导出。

### 新增
- **设置与图片数据迁移**（文件菜单 `⇧⌘X` / `⇧⌘I`，或 设置 → 通用）：把界面设置与素材编辑成果打包成 `stj-media-viewer/exchange` v1 JSON，可在 Windows / macOS 之间互通。
  - 导出：外观、密度、排序、面板开关、RAW+JPG 折叠；每条素材的评分、色标、选用三态、国家/省份/城市、主题、影调、关键词、标题、调色状态；合集与成员。
  - 导入：先预览（来源设备、匹配数、未匹配数、是否含设置、不含密钥），再选择「只填空字段」或「覆盖已有值」。
  - 匹配键 = 文件名（小写）+ 字节数，`relativePath` 仅消歧；不创建、不移动、不删除任何素材文件。
  - 导出文件**不含**任何密钥、口令、缓存路径与水印样式（两端水印模型不同）。
- 命令行等价入口：`stjcheck --export-exchange out.json`、`stjcheck --import-exchange in.json --merge fill|overwrite`（便于 CI 与跨平台联调）。
- 文档：`docs/windows-exchange-prompt.md`（给 Windows 端的实现提示词与验收用例）。

### 内部
- `SettingsExchange`（STJCore）统一编解码、匹配与合并逻辑；`Catalog.collectionMembers()` 读取合集成员。
- 导出改为包含合并组隐藏成员（此前只导出封面），合集成员不再丢失。
- 新增 7 项 XCTest（格式校验、默认值省略、无密钥、匹配规则、两种合并策略、合集还原、Windows 旧密度命名映射）。

### 验证
- `swift test`：71 项 0 失败；`stjcheck --data-dir .testdata`：20 项 0 失败。
- 端到端：`.testdata` 导出 28 条素材 + 3 个合集 → 清空评分/地点/关键词后导入（fill）→ 28 条匹配、19 条合集成员恢复；`overwrite` 模式可覆盖已有值。

## v1.37.1 — 2026-11-22

### 界面
- 侧栏新增「工具」分区（对齐 Windows 的功能分区）：扫描导入、快速批量填写、AI 打标所选、导出带水印、查找重复项、上传所选到云端、浏览云端、备份素材库、从备份恢复，按选中状态/数据目录自动置灰。

### 修复
- 侧栏工具行快捷键提示在窄栏下被裁切，改为悬停提示（`help`）。

# 更新日志

## v1.37.0 — 2026-11-22

对齐 Windows 交互 + 补全能力 + 界面打磨。

### 新增
- **多文件拖拽**：选中多张后拖到 Finder / 其它 App，会带上全部选中文件（此前只拖首选一张）；`DragPayload` 统一解析拖拽集合，`MultiFileDrag` 用 `NSDraggingSession` 实现。
- **检查更新**：帮助菜单 / 设置 → 关于可检查 GitCode 最新发行版（24 小时节流），发现新版本时状态栏出现「新版本 x.y.z」提醒；不自动替换自身（ad-hoc 签名自替换会打断 TCC 授权），引导到发行版页面手动下载。
- **卡片悬停快捷操作**：预览（进画廊）、AI 打标此条。
- **卡片角标与色标条**：合并组「合并·N」、AI 角标、底部 3px 色标条。
- **复制路径 / 复制文件名**：右键菜单，与 Windows 一致。
- **检视面板**：缩略图点击放大进画廊；新增相对路径、修改时间。
- **一键验证脚本** `scripts/verify.sh`；`.cnb.yml` 云端一致性校验流水线。

### 对齐 Windows
- 双击 / `↩` = 内置画廊预览（外部打开改为 `⌘↩`）。
- 快捷键：`0–5` 评分、`6–9` 色标、`P`/`X` 选用与废片、`Home`/`End` 首末（网格与画廊都生效）。
- 右键菜单顺序与 Windows 一致，右键未选中卡片会先把它设为操作对象。
- 状态栏：状态文本 9 秒回落「就绪」，新增「素材 N / 筛选 N / 已选 N」计数。
- 删除确认框显示数量与总体积。

### 修复
- 设置 → 关于页链接指向错误的仓库地址（`…-macos-macos`）。
- 搜索框与 macOS 26 工具栏玻璃底叠加造成的双层描边（改用顶部条原生 `NSSearchField`，1.35.0 起）。

### 测试
- 64 项 XCTest（新增拖拽载荷 3 项）、stjcheck 20 项全部通过。

## v1.36.0 — 2026-11-21

**首个独立版本（本仓库自 `stj-media-viewer` 的 macOS 分支迁出）**

### 新增

- **Liquid Glass 界面**（macOS 26 Tahoe）：原生 `glassEffect` / `GlassEffectContainer`
  - 顶部快捷筛选 chip 改为玻璃胶囊，并整体置于可形变的玻璃群组中
  - 底部状态条改为悬浮玻璃胶囊
  - 画廊（`⇧⌘G`）上下工具栏改为深色玻璃浮层，叠在照片/视频上
  - 地图视图的「N 个素材」「无坐标」提示胶囊与远端浏览器工具栏改为玻璃材质
  - 首次引导改为浮动的玻璃卡片（sheet 背景透明）
  - macOS 14–15 自动回退到 `.regularMaterial`，布局与信息层级不变
- 仓库独立：Windows（WinUI 3）与 macOS（SwiftUI）拆成两个仓库；本仓库只含 macOS 端与测试工具（MockWebDav / MockAiServer）

### 承接历史（原仓库 `macos/native-ui` 分支，1.25.0 → 1.35.0）

P0/P1/P2/P3/P4 的完整实现：三栏骨架与原生工具栏、全维度筛选、搜索排序、密度与框选、RAW+JPG 折叠、
检视与批量编辑、合集与合并组、画廊、扫描导入（Windows 兼容建库 + 增量 + 缩略图）、重复项与整理、
XMP 侧车回填、时间线与视频播放、地图与 LUT、AI 打标、WebDAV 上传/诊断与双向同步（云端浏览下载）、
水印导出、首次引导、素材库备份恢复、关于页。

## 构建与验收

```bash
python3 scripts/make-sample-library.py --data-dir .testdata   # 生成样例库
swift test                                                     # 61 项 XCTest
swift run -q stjcheck --data-dir .testdata                     # 20 项业务自检
bash scripts/build-dmg.sh                                      # → dist/*.dmg
```
