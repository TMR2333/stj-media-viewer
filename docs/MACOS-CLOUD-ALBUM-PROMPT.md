# macOS 云相册实现提示词（给 macOS 仓库的 DSH）

> 仓库：`https://gitcode.com/TMR2333/stj-media-viewer-macos`（Swift / SwiftUI，Apple 原生界面）。
> 规范：[`CLOUD-ALBUM-SPEC.md`](CLOUD-ALBUM-SPEC.md)（已在 Windows 仓库 v1.28.0 落地，请对齐）。
> 本文件可直接作为 macOS 侧 DSH 的任务提示词。

---

你在 **stj-media-viewer-macos** 仓库工作（Swift + SwiftUI，Apple 原生界面；素材库/索引/元数据/交换文件/云同步已在仓库里）。

## 任务

把「云同步」升级为「**云相册**」：在同一个页面里提供 **云端浏览 / 预览 / 导入 / 导出**，并**合并**原有云同步（目标管理、差异计划、执行、按分类上传、暂停/取消、报告、诊断）。同时遵守 `CLOUD-ALBUM-SPEC.md` 的跨平台语义（与 Windows / Android 一致）。

## 必做（P0）

1. **存储层**
   - `WebDavStorage` 增加 `listFolder(relativeDir:) async throws -> [CloudEntry]`：PROPFIND `Depth: 1`，解析 `DAV:response`（href / getcontentlength / getlastmodified / resourcetype collection），href 需 percent-decode；只返回直接子项，目录在前按名称排序。
   - 增加 `readRange(path:offset:length:) async throws -> Data?`：
     - `URLRequest` 设 `Range: bytes=off-end`；
     - **手动处理 301/302/303/307/308**（`URLSession` 的 `willPerformHTTPRedirection` 里原样保留 Range 头再发），最多 6 跳；
     - 206 直接用；200 时本地切段；失败返回 nil（上层退化整文件）。
   - 本地挂载目标同样实现两个方法（FileHandle seek + read）。
2. **缩略图服务** `CloudAlbumService`：
   - 缓存目录 `~/Library/Caches/StjMediaViewer/cloud-album`；
   - 键 `sha1(相对路径|大小|mtime|目标px)`；
   - ≤12MB 整下载后用 `CGImageSourceCreateWithURL`/`QuickLookThumbnailing` 生成 ≤320px JPEG；
   - 大 RAW：先 Range 读 2MB 头 → 解析 TIFF IFD0/IFD1/SubIFD 的 513/514 → Range 取预览（≤20MB）→ 解码；失败且 ≤48MB 才整下载；否则占位；
   - 并发 3 个，失败负缓存 5 分钟。
3. **导入/导出**
   - `import(entries:to libraryRoot:)`：下载到本地库根目录（保持相对路径，防目录穿越），完成后触发扫描；返回报告（下载数/失败数/字节/耗时）。
   - `export(assets:to remoteDir:)`：上传原文件 + 存在的 `文件名.xmp` / `stem.xmp`；必要时 MKCOL；返回报告。
4. **UI（SwiftUI）**
   - 侧栏「云相册」页：顶部账号/目标选择；`面包屑 + 上一级 + 刷新 + 全选 + 下载到素材库 + 上传所选素材` 工具条；
   - `LazyVGrid` 自适应网格，卡片 = 缩略图（异步，占位灰色+云图标）/ 文件夹图标 + 名称 + 大小 + 选中态；
   - 双击文件夹进入、上一级返回；双击图片打开大图预览（`QuickLook` 或自绘 `Image`，支持缩放）；
   - 底部/顶部状态行显示连接结果、进度、错误原因；操作进行中禁用按钮；
   - **下方保留原云同步全部卡片**（目标列表、差异预览、立即同步、按分类上传、暂停/取消、报告、诊断），文案说明「云相册包含同步」。
5. **安全**：密码只进 Keychain（沿用现有实现）；日志/报告脱敏；拒绝 `..`/绝对路径。
6. **测试**：新增 XCTest（用本地目录模拟云端）：
   - 列目录只返回一层；子目录进入；
   - Range 读回与本地文件一致；
   - JPG/RAW 缩略图非空；
   - 导入文件大小一致；导出原文件 + XMP 存在；
   - 不支持 Range 时返回 nil（降级）。
7. **版本与文档**：macOS 版本号 +1；更新 CHANGELOG/README；
   说明与 Windows/Android 的云相册一致（引用 `CLOUD-ALBUM-SPEC.md`）。

## 约束

- 全部中文 UI；Apple 原生控件与动效（不要搬 Windows Fluent 组件）；跟随系统深浅色；
- 不要改动 `stj-media-viewer/exchange` v1 契约（云相册不依赖它）；
- 不要引入服务端能力假设（Nextcloud preview API 等）；
- 大文件路径必须走 Range，禁止"先下整库再生成缩略图"。

## 验收

按 `CLOUD-ALBUM-SPEC.md` §6 逐条在 macOS 上过一遍，特别是 123pan（302+Range）场景。
完成后给出：构建命令、测试结果、截图（浏览/预览/导入导出/同步区）。

---

## 给 macOS 侧的状态说明（当前三端进度）

| 平台 | 状态 |
| --- | --- |
| Windows v1.28.0 | ✅ 已实现（`CloudAlbumService` + 云相册页 + 474 项自检） |
| Android 0.2.0 | ✅ 已实现（`WebDavClient` + `CloudAlbumScreen`，Range 缩略图/导入/上传） |
| macOS | ⏳ 待按本提示词实现（仓库 `stj-media-viewer-macos`） |