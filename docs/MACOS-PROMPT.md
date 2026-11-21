# 给 macOS 端 DSH 的提示词（原生 SwiftUI 版）

> **说明**：本文件是原始开发提示词存档，其中的 `macos/` 指原仓库子目录；本独立仓库已把该目录提升为仓库根目录（`Sources/`、`Resources/`、`scripts/` 直接在根）。

> 用法：把下面「提示词全文」整段复制给运行在 macOS 上的 DSH（DeepSeek Harness），
> 它会先读仓库文档与现有 `macos/` 骨架，再按阶段实现 macOS 原生版本。
> 提示词里已经包含：目标、技术约束、Apple HIG 要求、数据契约、功能清单、验收标准、已知坑与交付流程。

---

## 提示词全文（复制以下内容）

````text
你是 macOS 前端 + 桌面应用工程师，任务是把 Windows 上的 STJ Media Viewer 移植成**原生 macOS 版本**，
UI 必须是**苹果原生风格（SwiftUI + AppKit 混合，遵循 Apple Human Interface Guidelines）**，
不是把 Windows Fluent 界面照搬，也不是 Electron / Flutter / Catalyst 跨平台壳。

## 0. 先做这几件事（不要跳过）

1. 克隆仓库（如果本地已有就更新到最新 master）：
   git clone https://gitcode.com/TMR2333/stj-media-viewer.git
   cd stj-media-viewer
2. 通读以下文件，理解"要做什么、为什么、哪里会踩坑"：
   - docs/PROJECT-HANDBOOK.md   ← 功能全景 + 所有踩过的坑 + 工程经验（最重要，先读）
   - README.md                  ← 功能清单与截图
   - docs/macos-port.md         ← 之前的可行性评估与路线
   - docs/ARCHITECTURE.md       ← Windows 版分层
   - docs/THEME-TOKENS.md       ← 设计令牌（用于对照，不要照搬成 macOS 视觉）
   - macos/                     ← 已有一个 P1 只读浏览器（SwiftUI + SQLite 读 catalog.db）
   - src/StjMediaViewer.Core/   ← 业务逻辑参考实现（算法以它为准）
   - CHANGELOG.md               ← 每个版本修了什么、根因是什么
3. 看完写一份 `macos/PLAN.md`：分层、模块、阶段、验收项、风险。
   然后按阶段实现，**每个阶段都要能编译、能跑、能截图**，不要一次性写 10 万行再调。

## 1. 产品是什么

面向专业创作者的**素材整理软件**（不是修图软件、不是文件管理器）。
把几万条素材（相机 RAW、JPG、手机 HEIC、无人机视频、Log 素材、录音、成片）变成结构化数据，
再让用户按 9 个维度检索、批量填写、整理落盘、云同步、AI 分类、加水印。

三条不可违背的产品原则：
- 不破坏用户文件：删除进废纸篓；整理先出计划再移动、可撤销；合集/合并/评分只改索引与 XMP。
- 人工永远优先：自动分类（EXIF/启发式/AI）都可被人工覆盖，AI 默认不覆盖人工值；每个值带来源与置信度。
- 不锁定工作流：素材可拖到 Finder / Photoshop / Lightroom / Capture One / DaVinci，不要求先导出。

## 2. 技术约束（硬性）

- 语言/框架：**Swift 6 + SwiftUI**（少量 AppKit 桥接：NSOpenPanel、NSSavePanel、NSWorkspace、NSFileCoordinator、
  NSPasteboard 拖拽、NSVisualEffectView 毛玻璃、自定义 NSViewRepresentable）。最低 macOS 14 Sonoma。
- 工程：Swift Package Manager（保留并扩展现有 `macos/Package.swift`），产出 `.app` + `.dmg`；
  不允许 Electron / Tauri / Flutter / Mac Catalyst / 任何跨平台 UI 框架。
- UI 必须是**苹果原生**：
  - 主窗口：`NavigationSplitView`（侧边栏 + 内容 + 可选 Inspector）；
  - 侧边栏用系统 `List` + `Label` + SF Symbols，支持折叠/⌘⌥S 切换；
  - 工具条用原生 `.toolbar`（图标按钮、Menu、SearchField），不要自绘一排 Fluent 胶囊按钮；
  - 检视面板用 `.inspector`（macOS 14+）或右侧固定栏，`Form`/`LabeledContent` 排版；
  - 设置用系统 Settings 场景（`Settings { TabView }`，⌘,），不要做成页面；
  - 菜单栏完整：文件/编辑/视图/素材/窗口/帮助，常用操作给快捷键（见 §6）；
  - 外观自动跟随系统深浅色（`preferredColorScheme(nil)`），支持 Vibrancy / 半透明侧边栏；
  - 中文界面，字号用系统 Dynamic Type 语义（`.body`/`.callout`/`.caption`），不要硬编码 px。
- 数据：
  - SQLite 通过系统 `libsqlite3`（现有 `macos/Sources/STJMediaViewer/Catalog.swift`）或 GRDB；
    **schema 必须与 Windows 版 `catalog.db` 兼容**（能只读打开 Windows 库；macOS 自己建库时也写同一套表）。
  - 素材库可多个；路径用 `FileManager` 标准 API；沙盒下用 security-scoped bookmark 持久化目录访问权。
  - API Key / WebDAV 密码存 **Keychain**（不要明文写 UserDefaults）。
- 解码/元数据：ImageIO（EXIF/TIFF）、AVFoundation（视频时长/尺寸/编码）、QuickLookThumbnailing（缩略图兜底）、
  Core Image（LUT 预览）、CoreGraphics；RAW 缩略图优先用 ImageIO 内嵌预览。
- 网络：`URLSession` 实现 WebDAV（PROPFIND/MKCOL/PUT/MOVE/DELETE），注意 macOS 同样要处理
  `Expect: 100-continue`、限流退避重试、超时与大文件上传。
- ffmpeg：可选依赖，打进 app bundle 的 `Contents/Helpers/ffmpeg`，用于视频代理转码/LUT 烧录/转码；
  没有时功能降级并给出可操作提示。
- 不引入商业闭源库；优先系统框架 + 少量 MIT/BSD 依赖（需在 `macos/README.md` 列出）。

## 3. 数据契约（必须与 Windows 版一致）

核心表（详见 docs/PROJECT-HANDBOOK.md §4）：
- `assets`：id、library_id、full_path（唯一）、file_name、relative_path、kind、format_code、尺寸/时长、
  拍摄时间（含时区）、相机 make/model、GPS、city、themes_json、tone、rating、color_label、
  is_pick（NULL=未标记 / 1=选用 / 0=废片）、post_process、is_log、origin、rotation/flip、
  ai 来源与置信度、last_error。
- `asset_custom(asset_id, dimension, value)`：用户自建分类维度。
- `collections` / `collection_assets`：影像合集。
- `merge_groups` / `merge_group_assets`：合并组（封面 + 成员）。
- `libraries`：媒体库根目录。

语义坑（务必照做）：
- 「废片」= `is_pick = 0`，**不能**用"非 1"；
- 「未填写」筛选用伪值 `__unset__` → SQL 展开 `IS NULL OR ''`；
- 多主题 `themes_json`：第一个是主主题；按任意主题筛都要能命中；
- 移动/改名必须同时更新 `full_path` 与 `file_name`；
- 缩略图缓存键 = 路径 + 大小 + 修改时间 + 编辑状态(旋转/翻转) + LUT。

## 4. 功能清单（按阶段，全部要）

### P0 基础框架（先跑通）
1. SwiftUI 主窗口：`NavigationSplitView` 三栏骨架 + 侧边栏导航 + 工具条 + 状态栏。
2. 打开数据目录（NSOpenPanel）→ 读现有 `catalog.db` → 网格显示缩略图（QuickLook/ImageIO）。
3. 原生列表交互：单击选中、⌘ 单击追加、⇧ 连选、⌘A 全选、空格 Quick Look 预览、双击 Preview 页。
4. 深浅色跟随系统；中文界面；⌘, 设置窗口；菜单与快捷键；窗口尺寸/位置恢复（@SceneStorage）。
5. 打包：`scripts/build-dmg.sh` 产出 `dist/STJMediaViewer-<版本>-macos-universal.dmg`；
   未签名时给"右键→打开"说明，有 `CODESIGN_IDENTITY`/公证凭据时自动签名 + notarize。

### P1 浏览与筛选（核心体验）
6. 筛选面板（侧边栏内或 Inspector）：媒体类型、文件格式、常用设备（>100 张）、拍摄设备、拍摄地点（含"未分类"）、
   年份/月份、主题/影调（含"未填写"）、评分、色标、选用/废片、后期状态、Log、影像合集、合并组、云同步来源、自定义类别。
   多选 = 同组 OR，跨组 AND；可选值**随分面数据刷新**，空分组自动隐藏。
7. 快捷筛选（只看 RAW / Log / 未调色 / 已调色）随媒体类型收敛。
8. 搜索（文件名/关键词/标题/描述/地点）、排序（拍摄时间/文件名/修改时间/大小/评分/入库时间）、升降序。
9. 密度切换（小/中/大/列表）、RAW+JPG 折叠开关、分页/无限滚动。
10. 框选多选（macOS 用 ⌘ 拖拽或空白处拖拽矩形）+ 边缘自动滚动；选中集与列表始终一致。
11. 拖拽导出到 Finder / Photoshop / Lightroom / Capture One（JPG+RAW 配对一起给；多选拖一个带整批）。
12. 检视面板：完整元数据、分类编辑（评分/色标/选用/城市/主题多选/影调/后期/Log/自定义类别），多选批量写入。
13. 合并组：库里只显示封面卡（角标"合并 · N 张"），双击展开、顶部横幅 + 返回（恢复筛选与滚动位置）。
14. 影像合集：创建/重命名/删除、加入/移出、筛选、合集横幅（全选/批量编辑/查看元数据/重命名/删除）。
15. 画廊（全屏大图 + 胶片带 + 键盘浏览，Esc 返回）与查重（精确 + 近重复）。

### P2 写入与整理
16. 批量填写页：一次写评分/色标/选用/废片/城市（单框自由输入）/主题（多选）/影调/后期/Log/自定义类别；
    支持"当前筛选全部"作为目标；合并组封面自动展开成员。
17. XMP 边车读取/写入（`.xmp`、全名式与同名式；写 rating/label/keywords/city/creator 等，非破坏）。
18. 整理（真实移动文件）：一级/二级/三级目录（设备/品牌/年份/年月/月份/日期/城市/国家/主题/影调/自定义类别/
    格式/类型/评分/色标/扩展名/GPS 细分位置/AI 整理两层）；先出计划（原→新、冲突、大小）再执行；
    冲突策略 加序号/跳过/覆盖；边车跟随；可删空源目录；可撤销；云端整理（WebDAV MOVE）。
19. 删除到废纸篓（NSWorkspace.recycle）+ 索引清理；「清理失效记录」「媒体库重新定位」。

### P3 AI / LUT / 视频
20. AI 分类（OpenAI 兼容 Chat Completions）：设置 BaseUrl/模型/Key（Keychain）、测试连接、
    图片缩放到 1024 后 base64、RAW 用内嵌预览、JSON Schema → json_object → 纯文本三级回退、
    批量队列（并发可调、退避重试、进度、成功率）、结果写回（不覆盖人工值）。
21. LUT：导入 `.cube`、设备↔LUT 绑定、Log 素材自动套用（预览/缩略图/视频代理）；
    视频播放失败时用 ffmpeg 生成 720p H.264 代理（缓存键含 LUT）。
22. 视频转码/压缩（ffmpeg 预设，HEVC/H.264，硬件编码可选）。
23. 地图：MapKit 显示 GPS 点、聚合、按区域筛选；时间线：按年/月/日聚合。

### P4 云同步 / 水印 / 打磨
24. 云同步：WebDAV（坚果云/Nextcloud/群晖/123pan）+ 本地挂载目录；
    双向/仅上传/仅下载、冲突策略、自动同步轮询、传输后核验；
    连接诊断（连接→鉴权→列目录→上传探针→核验→清理）；
    断连退避重试 + 节流 + 全局串行 + 600s 超时；**暂停/继续/取消**；
    「只上传某一类素材」（分类维度+值 + 文件格式含视频 + 只看选用 + 云端一/二/三级目录 + 边车同目录）；
    群组协作写 `dc:creator` 与 `.stj-authors.json`；下载素材打 origin 供「来自云同步」筛选。
25. 水印工作台：5 个品牌字标（STJARNA/HASSELBLAD/Canon/Nikon/SONY）、6 种风格预设、
    大小/透明度/垂直位置/投影、JPG/PNG/WEBP × 四档质量、批量导出；本地 Core Graphics/Core Image 渲染。
26. 关于页（作者、项目地址）、新用户引导、诊断/日志查看器、崩溃上报（写入 `~/Library/Logs/STJMediaViewer/`）。

## 5. macOS 原生 UI 要求（评审会逐条看）

- 结构：`NavigationSplitView { Sidebar } content: { ... } detail: { ... }`；场景 `WindowGroup` + `Settings` + `Window("预览")` 可选。
- 侧边栏：分组（素材库 / 工作台 / 工具 / 关于），系统图标（SF Symbols：photo.on.rectangle、film、
  square.grid.2x2、wand.and.stars、cloud、paintbrush.pointed、externaldrive、clock、map、gearshape）。
- 工具条：右侧放主操作（扫描/导入/AI 队列/筛选/检视面板），左侧标题与计数；用 `ToolbarItemGroup`。
- 表格/网格：`LazyVGrid`（网格密度）或 `List`（列表密度）；`ScrollView` + `.scrollPosition` 保存位置。
- 详情：`.inspector(isPresented:)` 右侧检视；宽度可拖拽。
- 对话框：`.alert`/`.confirmationDialog`/`.sheet`，不要自绘遮罩弹窗。
- 表单：`Form` + `LabeledContent`；设置窗口用 TabView（通用/媒体库/AI/云同步/缓存/关于）。
- 菜单：文件（打开数据目录、导入…）、编辑（全选、查找）、视图（切换侧边栏/检视面板/密度/排序）、
  素材（批量填写、加合集、合并、删除到废纸篓）、窗口、帮助。
- 快捷键：⌘O 打开库、⌘F 搜索、⌘A 全选、⌘, 设置、空格 Quick Look、⌘⌥S 侧边栏、⌘⌥I 检视面板、⌘⌫ 删除。
- 动效：系统默认（`.animation` 克制使用），页面切换不要自造 200ms 淡入；支持"减少动态效果"。
- 可访问性：VoiceOver 标签、键盘全操作、对比度（系统强调色/材质）。
- 拖拽：`onDrag`/`NSItemProvider` 给 file URL；拖入窗口可导入。
- 禁止：仿 Fluent 胶囊按钮、仿 Windows 阴影/圆角、固定 1760 宽度、左上角自绘标题栏。

## 6. 验收标准（每阶段结束必须给出证据）

**通用**：`swift build -c release` 零警告（或说明原因）；应用能启动到主界面；截图 2 张（浅色/深色）放进 `macos/shots/`；
日志写到 `~/Library/Logs/STJMediaViewer/app.log`（含导航面包屑与网络请求一行摘要）。

**业务断言（做成 `stjcheck` 命令行 + XCTest，至少覆盖）**：
1. 扫描临时目录：识别 jpg/raw/mp4/坏文件，排除 `._*`、`Thumbs.db`、`.git`；
2. 增量重扫不产生重复记录；删除文件后清理失效记录（库根不可访问时不清理）；
3. 九维分类：EXIF 时间/相机、GPS→城市、RAW/JPG 标记、Log 判定、主题/影调；
4. 筛选语义：`is_pick=0` 废片、`__unset__` 未填写、多主题任一命中、跨组 AND；
5. 多选批量写入只写选中；合并组封面展开成全体成员；
6. 全选 = 筛选全部结果（不是当前页）；
7. 整理路径生成：一级/二级/三级、重复维度去重、自定义类别单独成夹、边车跟随、冲突策略、撤销；
8. XMP 写入后再读回一致（rating/label/city/keywords/creator）；
9. WebDAV（用仓库 `tools/MockWebDav/server.py` 起本地服务器）：上传大文件（带 Expect）、下载、MOVE、列目录；
   暂停/继续/取消；边车与主文件同目录；
10. AI：用 `tools/MockAiServer` 验证请求体、三级回退解析、人工值不被覆盖；
11. LUT：`.cube` 解析、绑定命中才套、缓存键含 LUT；
12. 水印：渲染非空、导出尺寸/格式/质量正确。

**性能目标**：8000 条库首屏 < 1.5s（含缩略图前 100 张）；滚动 60fps；框选单帧 < 4ms；
扫描 1000 文件 < 15s（SSD）；内存常驻 < 800MB。

**UI 评审**：主窗口、筛选、检视、设置、云同步、整理、批量填写各 1 张截图；深浅色各一套；
与 Apple 原生 app（如 Photos / Finder）并排截图对比，确认"像 Mac 软件"。

## 7. 已知坑（照做，别重踩）

- **跨线程写 UI**：macOS 用 `@MainActor`；所有 ViewModel 状态更新回主线程（`await MainActor.run` 或 `@MainActor` 类型）。
- **取消**：所有长任务（扫描/导入/AI/云同步/转码）用 `Task` + `CancellationError`；云同步要"文件之间"检查取消与暂停。
- **文件协调**：访问用户目录用 `NSFileCoordinator`（尤其 iCloud Drive / 网络卷），否则可能读到旧数据或失败。
- **沙盒**：若上架 App Store 需沙盒 + security-scoped bookmark；若只 DMG 分发可不开沙盒（在 README 写清）。
- **WebDAV**：PUT 大文件要显式 `Expect: 100-continue`（123pan 必需）；对 401 challenge 要重放请求；
  限流会返回连接中断，需退避重试（1.2s/3.5s）+ 节流 + 全局串行；超时 600s。
- **路径唯一键**：任何移动/改名同时更新 `full_path` 与 `file_name`，否则会出现"幽灵记录"。
- **分页 + 折叠**：offset 基于原始行数，不是卡片数。
- **菜单与快捷键**：不要和系统冲突（⌘Q/⌘W/⌘S 保持系统语义）。
- **退出前保存**：窗口关闭时保存筛选/滚动位置（`@SceneStorage` 或 UserDefaults）。
- **不要伪造数据**：截图、演示数据必须来自真实库或明确标注的样例库；不允许假素材。

## 8. 工作方式（给 DSH 的要求）

1. 先输出 `macos/PLAN.md` 与阶段划分，再动手；每阶段结束：编译通过 + 截图 + 自检通过 + 更新 CHANGELOG。
2. 小步提交：`git -c user.email=macos@stj.local -c user.name=macos commit`，提交信息中文，写清"做了什么/为什么"。
3. 不要一次改超过 2–3 个模块；每次改动后 `swift build` 自证。
4. 遇到不确定的行为，回到 `docs/PROJECT-HANDBOOK.md` 查 Windows 版的做法与坑；仍不确定就在回复里列 2–3 个方案让我选。
5. 版本号规则：`1.25.0` 起步（与 Windows 同一个大版本线），每次对外交付 +1；更新 `macos/Resources/Info.plist`、
   `macos/README.md`、`CHANGELOG.md`。
6. 交付：源码（SwiftPM/Xcode 均可）+ `scripts/build-dmg.sh` + 截图 + `macos/README.md` 使用说明 + CHANGELOG。
7. 回复用中文；先讲结论，再讲改了什么、怎么验证、还有什么风险。

## 9. 第一个里程碑（本次会话就要完成）

- 读文档 → 写 `macos/PLAN.md`
- 把现有 P1 骨架升级为：原生三栏主窗口（Sidebar/内容/Inspector）+ 系统工具条 + 菜单 + 设置场景
- 打开既有 `catalog.db` → 网格/列表显示 → 筛选（类型/年份/城市/设备/主题/评分/选用/Log）→ 检视面板
- ⌘A 全选、空格 Quick Look、拖拽到 Finder
- `swift build -c release` 通过，出 2 张截图（浅/深），更新 `macos/README.md`

完成后再进入 P2（写入与整理）。不要跳过 P0/P1 直接做云同步或水印。
````

---

## 附：给用户的三点说明

1. **仓库里已有 macOS P1 骨架**（`macos/`，SwiftUI + SQLite 只读 Windows 的 `catalog.db`，含 `build-dmg.sh`），
   提示词让 DSH 在它上面继续，而不是从零开始。
2. 提示词把**数据契约与筛选语义**写死了（`is_pick` 三态、`__unset__`、多主题、路径唯一键），
   这样 macOS 版能直接读 Windows 整理好的库，两边不会各写一套。
3. 把「已知坑」和「验收标准」都写进了提示词，是因为这些正是 Windows 版踩过的：
   stowed exception / 跨线程写 UI / WebDAV Expect 与限流 / 分页 offset / 幽灵记录。
   macOS 上同类问题会以 `@MainActor`、`CancellationError`、`NSFileCoordinator`、URLSession 重试的形式再出现一次。