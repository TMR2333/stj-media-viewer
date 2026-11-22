# 给 Windows 版实现「设置与图片数据导入导出」的提示词

> 用途：把 macOS 版（`TMR2333/stj-media-viewer-macos` 1.38.0）已经落地的跨平台交换格式搬到 Windows 版（`TMR2333/stj-media-viewer`，WinUI 3）。
> 阅读建议：先看「契约」，再按「实现步骤」写代码，最后跑「验收用例」。
> 参考实现：macOS 仓库 `Sources/STJCore/SettingsExchange.swift`，命令行入口 `Sources/stjcheck/main.swift`（`--export-exchange` / `--import-exchange`）。

---

## 1. 目标与边界

需求：在软件内提供「设置与图片数据」的**导出**与**导入**，让用户在 Windows 与 macOS 之间搬运**界面偏好 + 编辑成果**。

它**不是**备份整个素材库：

- 导出 = 设置子集 + 每条素材的用户编辑 + 合集结构，写成一个 JSON 文件（几百 KB 量级）。
- 导入 = 按素材身份匹配**当前已打开素材库**里的行，然后填空或覆盖字段；不新建素材行、不复制媒体文件、不移动/删除文件。
- 两端共用同一套 `catalog.db`（同一 schema、同一语义），所以字段含义不需要转换；需要转换的只有「界面设置的枚举命名」。
- **绝不导出任何密钥**：AI API Key（Windows 是 DPAPI 密文）、WebDAV 口令、令牌等一律不进入文件。

明确不在契约内（不要实现、也不要报错）：水印样式（Windows 是品牌/预设图形模型，macOS 是文字水印）、缓存目录与清理策略、库列表、设备别名/LUT 绑定、云同步目标、窗口位置、日志。

---

## 2. 契约：`stj-media-viewer/exchange` v1

文件扩展名 `.json`；UTF-8；键名 camelCase；导出的字段可以省略（省略 = 默认值/未设置）。

```json
{
  "format": "stj-media-viewer/exchange",
  "formatVersion": 1,
  "app": {
    "name": "STJ Media Viewer",
    "version": "1.38.0",
    "platform": "windows",
    "exportedAt": "2026-11-22T12:55:46Z"
  },
  "settings": {
    "themeMode": "system",
    "density": "medium",
    "sort": { "key": "captured", "ascending": false },
    "panels": { "sidebar": true, "inspector": false },
    "foldRawPairs": false
  },
  "assets": [
    {
      "fileName": "SH_20260819_0001_bund.jpg",
      "sizeBytes": 69421,
      "relativePath": "media/images/SH_20260819_0001_bund.jpg",
      "rating": 4,
      "colorLabel": "蓝",
      "isPick": 1,
      "country": "中国",
      "province": "上海市",
      "city": "上海",
      "themes": ["城市夜景", "延时"],
      "tone": "冷调",
      "keywords": ["外滩", "夜景", "航拍"],
      "title": "外滩夜色",
      "postProcess": 2
    }
  ],
  "collections": [
    {
      "name": "跨平台合集",
      "assets": [
        { "fileName": "SH_20260819_0001_bund.jpg", "sizeBytes": 69421 }
      ]
    }
  ]
}
```

### 2.1 顶层字段

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `format` | string | 固定 `stj-media-viewer/exchange`；不匹配 → 报「不是本软件的交换文件」 |
| `formatVersion` | int | 当前 1；收到 >1 → 报「需要更新版本」；<1 也应拒绝 |
| `app.name` / `app.version` / `app.platform` | string | 导出端信息，`platform` 取 `windows` / `macos` |
| `app.exportedAt` | ISO-8601 UTC 字符串 | 导入预览里显示「来自 1.38.0 · macOS · 2026-11-22 20:55」 |
| `settings` | object | 可为空对象（表示「只导图片数据」） |
| `assets` | array | 编辑过的素材条目 |
| `collections` | array | 合集（可空） |

### 2.2 `settings` 子集（只含可跨平台的部分）

| 字段 | 取值 | Windows 对应 |
| --- | --- | --- |
| `themeMode` | `system` / `light` / `dark` | `AppSettings.ThemeMode`（同名） |
| `density` | `small` / `medium` / `large` / `list` | `Grid.Density`：`compact`↔`small`、`comfortable`↔`medium`、`spacious`↔`large`；`list` 仅 macOS 有（Windows 无列表密度，忽略） |
| `sort.key` | `captured` / `fileName` / `modified` / `size` / `rating` / `indexed` | Windows 若枚举名不同需映射（都表示同一排序意图） |
| `sort.ascending` | bool | — |
| `panels.sidebar` / `panels.inspector` | bool | Windows 导航栏/详情栏是否显示（没有对应开关就忽略） |
| `foldRawPairs` | bool | macOS 专有显示偏好；Windows 有「RAW+JPEG 配对」概念但不折叠，导入时忽略即可 |

未列出的 Windows 设置（FFmpeg 路径、地理编码、缩略图缓存、设备别名、云端目标……）都**不要**放进文件。

### 2.3 `assets[]` 条目

只导出「非默认」字段，因此大部分素材条目只有 `fileName` / `sizeBytes`（用于合集成员）+ 少数编辑字段。

| 字段 | 类型 | 默认 | 说明 |
| --- | --- | --- | --- |
| `fileName` | string | 必填 | 文件名（含扩展名），匹配时转小写比较 |
| `sizeBytes` | int64 | 必填 | `assets.size_bytes`；匹配的第二关键字 |
| `relativePath` | string? | nil | 仅当「同名同大小」多行时用于消歧（正斜杠） |
| `rating` | int? | nil=未设置 | 0–5；导出时 0 视为未设置、省略 |
| `colorLabel` | string? | nil | 中文色标名（`红/橙/黄/绿/蓝/紫`），与 `assets.color_label` 原值一致 |
| `isPick` | int? | nil | 三态：`1` 选用、`0` 废片、`null` 未标记（**不要用「非 1」判断废片**） |
| `country` / `province` / `city` | string? | nil | 地点 |
| `themes` | string[]? | nil | 多主题；**第一个是主主题**，同时写 `assets.theme` |
| `tone` | string? | nil | 影调 |
| `keywords` | string[]? | nil | 关键词；导入时按「并集、去重、保序」合并 |
| `title` | string? | nil | 标题 |
| `postProcess` | int? | nil | 调色状态：0/1 = 未调色，>1 = 已调色（macOS 只在 >1 时导出） |

字段为空字符串时等同于「未设置」（`fillEmpty` 模式会写入）。

### 2.4 `collections[]`

```json
{ "name": "合集名", "assets": [ { "fileName": "...", "sizeBytes": 123 } ] }
```

导入时按名字查找合集：存在则补成员，不存在则新建；已存在的成员跳过。

---

## 3. 语义

### 3.1 匹配

```
key = (fileName.lowercased(), sizeBytes)
```

1. 先在当前库的全量 `assets`（含合并组隐藏成员）里建 `key → assetId` 索引。
2. 同一 key 命中多行时，用 `relativePath` 再比（标准化正斜杠、忽略大小写）；仍不唯一则取第一行并在统计里记为「有歧义」。
3. 未命中的条目计入「未匹配」，**不创建素材**，导入结果里列出前几条文件名。

### 3.2 合并策略

- `fillEmpty`（默认，UI 首选）：只写当前为空/默认的字段；用户在本机已经改过的值保留。关键词 = 本机已有 ∪ 文件里的（去重保序）；主题同理，本机已有的主主题优先。
- `overwrite`：文件里有值的字段直接覆盖；文件里没有的字段保持不动。

两种模式对 `keywords` / `themes` 都按并集语义（而不是整体替换），避免丢失本机新增。

### 3.3 事务与结果

- 全部写入放在一个事务里（SQLite `BEGIN IMMEDIATE ... COMMIT`），失败整体回滚。
- 返回摘要：`updatedAssets`、`skippedAssets`、`matchedCount`、`unmatchedCount`、`createdCollections`、`addedCollectionMembers`、耗时。
- 导入后刷新当前视图（不要重扫磁盘）。

---

## 4. 实现步骤（C# / WinUI 3）

1. **模型**：`ExchangeDocument`、`ExchangeAppInfo`、`ExchangeSettings`、`ExchangeSort`、`ExchangePanels`、`ExchangeAsset`、`ExchangeAssetKey`、`ExchangeCollection`。
   - JSON：`System.Text.Json`，`PropertyNamingPolicy = CamelCase`，`Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping`（与现有 `settings.json` 一致），`DefaultIgnoreCondition = WhenWritingNull`。
   - `sizeBytes` 用 `long`（对应 `assets.size_bytes INTEGER`）。
2. **导出服务** `SettingsExchangeService.Export(AppSettings settings, CatalogRepository catalog, string appVersion)`：
   - 读全量素材（含合并组隐藏成员），把有用户编辑的条目映射成 `ExchangeAsset`；`rating == 0`、`postProcess <= 1`、空字符串等默认值不写。
   - 读合集与成员（`collections` + `collection_assets`），成员转成 `ExchangeAssetKey`。
   - 组装 `settings` 子集；`DateTimeOffset.UtcNow` 写 `exportedAt`。
3. **导入计划** `ImportPlan BuildPlan(ExchangeDocument doc, IReadOnlyList<AssetRow> allAssets)`：建索引、匹配、统计；**先不写库**。
4. **应用** `ImportSummary Apply(ImportPlan plan, MergeMode mode, CatalogRepository catalog)`：单事务写 `assets`、`collections`、`collection_assets`，同时维护 `theme` 与 `themes_json`、`keywords_json` 与 `keywords_flat` 的一致性（与现有保存逻辑复用同一段代码）。
5. **UI**：设置 → 通用（或「数据」）页新增「设置与图片数据迁移」分组：
   - 「导出设置与图片数据…」→ `FileSavePicker`，默认名 `STJ-设置与图片数据-yyyyMMdd-HHmmss.json`；成功提示路径。
   - 「导入设置与图片数据…」→ `FileOpenPicker` → 解析 → 弹出预览对话框：来源（版本/平台/时间）、匹配 N 条 / 未匹配 M 条、文件是否含设置、是否含合集、是否含密钥（恒为否）→ 按钮「只填空字段」「覆盖已有值」「取消」。
   - 进行中禁用按钮并显示进度；错误用对话框显示原因（格式不对/版本过高/文件损坏）。
6. **命令行/自动化（建议一并加）**：`--export-exchange <file>`、`--import-exchange <file> --merge fill|overwrite`，方便 CI 与两端联调（macOS 侧 `stjcheck` 已有同名参数）。

### 容易踩的坑

- `is_pick` 三态：`null` ≠ `0`。导入 `null` 时不要写 0。
- `themes` 第一个是主主题；写库时 `theme = themes[0]`。
- `postProcess` 的 0/1/2+ 语义按仓库现有定义，导出只在 >1 时写。
- 所有路径用正斜杠；`relativePath` 仅消歧不参与主匹配。
- 导入前检查 `format` 与 `formatVersion`，不要「尽力而为」地解析。
- 不要在文件里放 API Key / 口令 / 缓存路径 / 水印样式。
- 导入不要触发重新扫描索引（文件没变），只刷新查询。

---

## 5. 验收用例

1. **往返**：导出 → 立即导入到同一库（`fillEmpty`）→ 摘要 `updatedAssets == 0`、`skippedAssets == 匹配数`，库内容不变。
2. **只填空**：先清空某素材 `rating/city/keywords`，导入后恢复；再导入一次不重复写。
3. **覆盖**：本机 `rating=1`，文件里 `rating=5`，`fillEmpty` 后仍为 1；`overwrite` 后为 5。
4. **匹配规则**：文件里加一条 `NOT_IN_LIBRARY.jpg` + 任意 size → 计入未匹配，不新建素材行。
5. **合集**：导出 3 个合集 → 清空 `collection_assets` → 导入后合集与成员数一致；再导入一次不重复。
6. **不含密钥**：导出文件全文搜索 `apiKey` / `password` / `DPAPI` 均为 0 命中；只导出改动字段（默认值素材不出现多余键）。
7. **版本与格式**：`format` 改错 → 明确报错；`formatVersion = 99` → 报「版本过高」。
8. **设置映射**：macOS `density=large` 导入 Windows 后为 `spacious`；`themeMode=dark` 生效；`themeMode=system` 跟随系统。
9. **大库**：3 万条素材导出 < 2s、导入 < 5s，UI 不卡（后台线程 + 进度）。

---

## 6. 联调方式（两端都可用同一份文件）

1. macOS 端：`stjcheck --data-dir <库> --export-exchange /tmp/exchange.json` → 得到文件。
2. Windows 端：用上面的 CLI 或 UI 导入同一份文件 → 复核素材数、评分 >0 数、关键词条数、合集数。
3. 反向：Windows 导出 → `stjcheck --data-dir <库> --import-exchange /tmp/win.json --merge fill` → 看摘要与复核行。
4. 双方用同一 `.testdata` 样例库（macOS 仓库内有）可复现完全一致的期望值：28 条素材、22 条评分 >0、3 个合集、19 条合集成员。

有问题直接对照 macOS 参考实现 `Sources/STJCore/SettingsExchange.swift`（编码/解码/匹配/合并策略都在里面，UI 只是薄壳）。