# macOS 功能补全 · 任务板与分支计划

> 依据 `MACOS-PARITY.md`（Windows v1.85.0 ↔ macOS v1.43.4 / `d8e2b9b`）。
> 目标：把 P0/P1 的 11 项跨平台缺口补齐，P2 长尾按需；不删除 macOS 侧 Windows 没有的 6 项能力。

## 一、任务板（共享 Team 任务）

| 任务 | 内容 | 分支 / 工作区 | 状态 |
|------|------|---------------|------|
| T3 | M7-1 写入 XMP + GPS 回读（STJCore） | `parity/xmp` · `/tmp/parity-xmp` | 待验收 |
| T4 | M7-2 整理/改名后 XMP 跟随 + 找回 | `parity/xmp` | 依赖 T3 |
| T5 | M7-3 手动配对 RAW+JPG | `parity/xmp` | 依赖 T3 |
| T6 | M8-1 地图页重做（聚合/列表/搜索/选点） | `parity/map` · `/tmp/parity-map` | 进行中 |
| T7 | M8-2 逆地理 + placeText + 经纬度 + 批量字段 | `parity/map` | 依赖 T6 |
| T8 | P1 删除废片 + 质量分排序 | `parity/map` | 依赖 T6 |
| T9 | M10 浏览器式多筛选标签页 | `parity/tabs` · `/tmp/parity-tabs` | 进行中 |
| T10 | M9 画面搜索 CLIP（spike → 索引 → UI） | `parity/clip` · `/tmp/parity-clip` | 进行中 |
| T11 | P2 搜索 0 结果引导 + AI 队列页 + 转码评估 | `parity/p2` · `/tmp/parity-p2` | 待做 |

依赖关系写在任务板描述里；同一分支内的任务串行提交，分支之间文件写入范围尽量不重叠；
`LibraryModel.swift` / `Commands.swift` / `Model.swift` / `Catalog.swift` 是交叉热点，
合并顺序见第三节。

## 二、验收标准（每个分支合入前都必须满足）

```bash
swift build --product STJMediaViewer
swift test                      # 基线 92 项 0 失败，新增测试全绿
swift run -q stjcheck --data-dir .testdata   # 20 项 0 失败
```

- 不破坏既有能力：目录工作区、配对导出、备份/恢复、WebDAV 云相册、QuickLook、Liquid Glass、音效库、地图/时间线。
- `catalog.db` 结构必须与 Windows 兼容：新增表用 `CREATE TABLE IF NOT EXISTS`，不改既有列。
- 每个任务一个 commit，commit message 用 `feat(macos): …` / `fix(macos): …`。

## 三、合并顺序（lead 执行）

1. `parity/xmp` → macos（XMP 闭环，改动集中在 STJCore/Organizer/MediaScanner）
2. `parity/map` → macos（地图 + 元数据；冲突点：`MapView`、`BatchEditView`、`InspectorView`、`Model`、`Catalog`）
3. `parity/tabs` → macos（标签条；冲突点：`LibraryModel`、`LibraryContentView`、`Commands`）
4. `parity/clip` → macos（画面搜索；冲突点：`LibraryContentView` 工具栏、`SettingsView`、`Catalog`）
5. `parity/p2` → macos（0 结果引导、AI 队列、转码文档）

每合入一条跑一次全量测试；全部合完跑截图验证（浅/深色）→ 升版本（macOS 1.44.0）→ README/CHANGELOG → dmg → commit/push → tag → GitCode/GitHub release。

## 四、风险与降级

- **CLIP**：Swift 没有现成 ONNX Runtime 包、模型约 300MB 需运行时下载、向量空间必须与 Windows 一致的 Xenova CLIP。Spike 不通就交付 Vision feature-print「以图搜图」，文搜图标 blocked 并说明原因。
- **地图**：MapKit 不能直接复用高德 map.js；聚合/列表/搜索/选点用 MapKit 原生能力实现，坐标统一 WGS-84。
- **逆地理**：CLGeocoder 需网络且有限流；缓存 100m 网格 + 节流，失败静默跳过。
- **标签页**：单窗口内多筛选状态，不新开窗口；旧「多目录标签」语义已在 1.43.0 删除，勿复活。