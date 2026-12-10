# macOS 版功能补全清单（对照 Windows 1.85.0）

> 对照基线：Windows `master` **v1.85.0**（2026-12-09）↔ macOS 分支 **d8e2b9b / v1.43.4**（2026-12-07）。
> 两端共用同一份 `catalog.db`（schema 以 `src/StjMediaViewer.Core/Catalog/CatalogSchema.cs` 为准），
> 因此差异集中在**功能与交互**，不涉及数据结构重写。
> macOS 源码在 `macos` 分支（`Sources/STJCore`、`Sources/STJMediaViewer`、`ios/`），
> 本次核对方式：Windows 端 CHANGELOG v1.44.0→v1.85.0 逐条对照 + macOS 源码关键字检查。

## 一、总体结论

- macOS 落后 42 个小版本，但其中 **30+ 个版本是 Windows 专属的 UI 打磨与安装器改造**（工具条、菜单模板、字体令牌、云母/亚克力、三步安装向导），与 macOS 无关。
- 真正的**跨平台功能缺口 12 项**：3 项体量大（画面搜索、标签页、地图重做），5 项是元数据/编辑闭环，4 项是长尾体验。
- macOS 侧另有 6 项 Windows 没有的能力（见第四节），补全时不要被“追平”误导而删掉。

## 二、缺口清单（按优先级）

### P0 · 影响核心能力，建议优先做

| # | 功能 | Windows 参考实现 | macOS 现状 | 落点 | 估时 |
|---|------|------------------|-----------|------|------|
| 1 | **画面搜索（CLIP 语义检索）** | `Services/VisualSearchModelService.cs`（模型下载/校验/镜像）、`Services/Clip*` 推理、`clip_embeddings` 向量表、中文查询翻译表（约 200 条摄影词）、`LibraryViewModel` 检索融合与相似度排序、设置「画面搜索模型」卡（建索引/删除/状态） | 源码中 `CLIP / ONNX / embedding / 画面搜索` **0 命中**，完全没有 | `STJCore` 新增索引/推理层（ONNX Runtime Swift 或 CoreML 转换），`LibraryModel` 加语义检索分支，`SettingsView` 加模型管理 | 8–12 人天 |
| 2 | **地图页重做** | `Views/MapPage.xaml(.cs)` + `Assets/Map/map.js`：聚合点、右侧素材列表↔详情切换、列表项进检视、封面点开 QuickLook、地址搜索联想（280ms 防抖）、地图选点改坐标、改坐标后 900ms 防抖重聚合 | `MapView.swift` 仅 104 行：逐张 pin、点选选中、双击进画廊；无聚合/列表/搜索/选点 | `MapView.swift` 重写为 `Map + 侧栏列表`（可用 `.inspector`），MapKit 自带聚合替代 AMap 聚合 | 3–5 人天 |
| 3 | **逆地理编码 + 地点格式统一** | `Core/Geo/AmapReverseGeocode.cs`、设置「高德反查补全地点」（100m 网格缓存 + 350ms 节流）、`Formatting.Place` 统一输出「国家_省份_城市」 | 无 `高德 / regeo / 逆地理` 命中；`country/province/city` 字段有，但无补全与统一展示 | 优先用 `CLGeocoder`（免 Key）实现反查；`Model.swift` 加 `placeText` 计算属性，检视/整理共用 | 1–2 人天 |
| 4 | **浏览器式标签页** | `LibraryPage` 标签栏：新建/关闭/切换、拖动重排、右侧手柄调宽 120–520、筛选项拖到标签或空白处建标签、每标签独立筛选+搜索状态、⌘/Ctrl+Tab 循环 | 无对应：现有“目录标签页”是**工作区目录范围**，不是多筛选标签 | `LibraryContentView` 顶部加标签条，`LibraryModel` 把 filter/search 抽成 `TabState` 数组 | 6–9 人天 |

### P1 · 元数据与编辑闭环

| # | 功能 | Windows 参考 | macOS 现状 | 落点 | 估时 |
|---|------|--------------|-----------|------|------|
| 5 | 经纬度写入（批量填写 + 检视面板 + 地图选点） | `BatchEditPatch.Latitude/Longitude`、`InspectorViewModel.SetLocation`、`LocationEditor` 控件 | `BatchEditView` 8 个字段无经纬度；`InspectorView` 无坐标编辑 | 两端各加 2 个字段 + 地图选点弹窗（复用 P0-2 地图） | 1.5 人天 |
| 6 | **XMP 写 GPS 并读回** | v1.46.0：`exif:GPSLatitude/GPSLongitude` 写入与扫描回读 | `XMPWriter` 无 GPS 分支（`GPS` 仅出现在 EXIF 读取） | `STJCore/XMPReader.swift` 增写/读，`MediaScanner` 合并 XMP 坐标 | 1 人天 |
| 7 | **整理/移动后 XMP 跟随 + 找回未转移 XMP** | v1.44.1：sidecar 跟随最终文件名（含 ` (1)` 后缀）、整理后补写、模糊匹配找回 | `Organizer.swift` **完全没有 XMP 处理**，移动/改名后边车会脱节；无找回功能 | `Organizer` 改名时同步 `.xmp`，新增「找回未转移的 XMP」命令 | 2 人天 |
| 8 | **手动配对 RAW/JPG（重命名）** | v1.44/v1.45.1：多选 RAW+JPG 时出现菜单项，把 RAW 及边车重命名成 JPG 主名后重扫配对 | 只有自动配对（同目录同基名）与配对导出；无手动配对 | `LibraryModel` 加 `pairSelectedRawJPG()`，改名后触发重扫 | 1.5 人天 |
| 9 | **删除废片（批量）** | 素材库「删除废片」：把 `is_pick = 0` 的素材整批移废纸篓 | 只有“移动选中项到废纸篓”，废片是筛选维度，无一键清理 | `LibraryModel.deleteRejects()`，带确认与数量提示 | 0.5 人天 |
| 10 | 质量分排序 | 排序字段含「质量分」（`quality_score`） | `SortKey` 6 种（拍摄/文件名/修改/大小/评分/入库）无质量分 | `Model.swift` 加 `case qualityScore` + Catalog 排序 | 0.5 人天 |
| 11 | 批量填写字段补齐 | 品牌 / 机型 / 自定义维度+值 / 关键词 / 标题 / 经纬度 | 仅 评分/色标/选用/城市/主题/影调/Log/调色状态 | `BatchEditView` 按 Windows 字段表补 6 组 | 1.5 人天 |

### P2 · 长尾体验

| # | 功能 | 说明 | 估时 |
|---|------|------|------|
| 12 | 视频转码对话框 | Windows `TranscodeDialog` 处理不支持的编码；macOS 走 AVPlayer 一般够用，仅在 HEVC/ProRes 边缘格式需要 | 2 人天（可选） |
| 13 | 搜索 0 结果引导建索引 | 依赖 P0-1；无索引时提示“已按关键字搜索（设置→画面搜索模型）” | 0.5 人天 |
| 14 | AI 批量队列页 | macOS 已能对选中项调 `AITagger`，但没有 Windows `AiQueuePage` 那样的队列/进度/失败重试页 | 2 人天 |
| 15 | 「来自文件夹」筛面 | Windows 按 `relative_path` 首段分组；macOS 已有“目录工作区标签”这一更重的等价物，**建议不做** | — |
| 16 | 自定义字体 | Windows 专属（WinUI 令牌体系）；macOS 保持系统字体更符合 HIG，**建议不做** | — |
| 17 | 内置查看器 | Windows 自绘 `ImageViewerWindow`（缩放/旋转/复制/导入/以默认应用打开）；macOS 用系统 QuickLook 更自然，**建议不做** | — |

## 三、不建议同步的平台差异

- **Windows 专属**：三步安装向导、文件关联注册、云母/亚克力背板、工具条幽灵化、菜单无留白模板、字体令牌体系、“显示/排序/功能”下拉结构。
- macOS 侧有 `GlassSupport.swift`（Liquid Glass / Material 回退），Windows 端反而没有的视觉层次，不要为了“统一”削平。

## 四、macOS 已经领先 / Windows 缺失的能力

补全时注意别退化，这些能力 Windows 目前**没有**：

1. **目录工作区标签**（多目录各自索引、共享一个 `catalog.db`）
2. **配对导出**（JPG+RAW 成对复制，`PairExport.swift`）
3. **素材库备份 / 恢复**（`LibraryBackup.swift`；Windows 无对应入口）
4. **WebDAV 上传 + 六步连接诊断**（`WebDAV.swift`）
5. **Liquid Glass 外观**（macOS 26+）
6. **系统 QuickLook 集成**（空格快速查看、Finder 级预览）

## 五、建议实施顺序

1. **M7（1 周）**：XMP 闭环（#5 #6 #7 #8）——纯 STJCore 改动，可先用 `stjcheck` 断言，不需要 UI 大改。
2. **M8（1.5 周）**：地图重做 + 逆地理 + 地点格式（#2 #3 #5 的地图选点）——先出可用地图页，再挂坐标编辑。
3. **M9（2 周）**：画面搜索（#1 #13）——macOS 建议用 CoreML 转换后的 ViT-B/32，索引存 `clip_embeddings`，与 Windows 共用同一张表即可互通。
4. **M10（1.5 周）**：标签页（#4）+ 删除废片/质量分排序/批量字段（#9 #10 #11）。
5. **M11（可选）**：AI 队列页（#14）、转码（#12）。

## 六、验证与风险

- **本机（Windows）无法编译 Swift**：`swift build` / `swift test` / `scripts/build-dmg.sh` 必须在 Mac 或 CI 上跑；本清单只做了静态代码核对（文件命中、函数存在性、字段对比），没有运行验证。
- 共用库的**写回要谨慎**：macOS 直接写 `catalog.db`，新增表（如 `clip_embeddings`）需与 Windows 侧同 schema，否则会互相判为“未知表”或索引为空。
- WAL 模式：macOS 侧保持读写连接 + `busy_timeout`，不要只拷贝 `.db` 单文件。
- 若做 CoreML 版 CLIP，注意与 Windows ONNX 版的**向量空间一致性**（同一份权重、同一套预处理：短边缩放 + 中心裁切 + 归一化），否则两端相似度分数不可比。