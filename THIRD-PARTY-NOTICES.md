# 第三方组件与数据声明

本项目采用 **GPL-3.0-only** 许可证（见根目录 [LICENSE](LICENSE)）。以下列出自带或依赖的第三方组件、数据与许可，相关版权归各自作者所有。

## 随应用分发的组件 / 运行时

| 组件 | 用途 | 许可证 | 版权 / 来源 |
| --- | --- | --- | --- |
| [MetadataExtractor](https://github.com/drewnoakes/metadata-extractor-dotnet) | EXIF / IPTC / ICC 元数据解析 | Apache-2.0 | Copyright Drew Noakes |
| [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/) | 素材索引数据库 | MIT | © Microsoft Corporation |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) / SQLite | SQLite 绑定与引擎 | Apache-2.0 / Public Domain | SQLitePCLRaw 作者；SQLite 作者 |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM | MIT | © .NET Foundation and Contributors |
| [SkiaSharp](https://github.com/mono/SkiaSharp) / SkiaSharp.NativeAssets.Win32 | 图像与 SVG 渲染 | MIT | © Microsoft Corporation |
| [Svg.Skia](https://github.com/wieslawsoltes/Svg.Skia) | SVG 渲染 | MIT | Copyright © Wiesław Šoltés |
| [Microsoft.ML.OnnxRuntime](https://github.com/microsoft/onnxruntime) | 本地视觉模型推理 | MIT | © Microsoft Corporation |
| [Microsoft.WindowsAppSDK](https://learn.microsoft.com/windows/apps/windows-app-sdk/) / WinUI 3 | Windows 应用运行时与界面框架 | Microsoft Software License Terms | © Microsoft Corporation |
| .NET Runtime | 自包含运行时 | MIT | © .NET Foundation and Contributors |

> `Microsoft.WindowsAppSDK` 的许可为 Microsoft Software License Terms（见 NuGet 包内 `license.txt`），不是 MIT 许可。完整条款以随包或微软发布页面为准。

## 外部工具（默认不随安装包分发）

| 组件 | 用途 | 许可证 | 说明 |
| --- | --- | --- | --- |
| [FFmpeg](https://ffmpeg.org/) | 视频抽帧、代理转码、音效波形与时长探测 | LGPL / GPL（取决于构建） | 本项目通过外部可执行文件调用，不静态链接、默认不随包分发。若分发方选择随包附带 ffmpeg，请自行遵守所使用 FFmpeg 构建的许可证并附对应源码/许可文本。 |

## 数据与内容

| 数据 | 用途 | 许可证 | 说明 |
| --- | --- | --- | --- |
| [GeoNames cities15000](https://download.geonames.org/export/dump/) | 离线反向地理编码城市库（31,701 城市） | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) | 本项目使用并转换了 GeoNames 数据；GeoNames 版权归其贡献者所有。 |

内置 Sony 色彩空间 LUT 在运行时生成（33×33×33 立方体），不随包分发第三方 LUT 文件。界面字体使用系统内置的 Segoe UI Variable / Segoe Fluent Icons，不随包分发第三方字体。

## 构建期工具（不随应用分发）

| 组件 | 用途 | 许可证 |
| --- | --- | --- |
| Microsoft.Windows.SDK.BuildTools | Windows SDK 构建工具链 | Microsoft 许可条款 |

## 许可证全文

- 本项目：GPL-3.0-only，见 [LICENSE](LICENSE)。
- MIT 组件：保留上述版权声明与许可声明，许可全文见 <https://opensource.org/license/mit>。
- Apache-2.0 组件（MetadataExtractor、SQLitePCLRaw）：许可全文见 <https://www.apache.org/licenses/LICENSE-2.0>。
- CC BY 4.0（GeoNames）：许可全文见 <https://creativecommons.org/licenses/by/4.0/>。
- Microsoft.WindowsAppSDK：许可见 NuGet 包内 `license.txt` 或 <https://www.nuget.org/packages/Microsoft.WindowsAppSDK>。

## 其他说明

- 本项目源代码仓库：[GitHub](https://github.com/TMR2333/stj-media-viewer) · [GitCode](https://gitcode.com/TMR2333/stj-media-viewer)
- `STJ Media Viewer` 名称与图标归项目作者所有；GPL-3.0 不授予商标权，修改版分发时不得暗示官方背书。
- 本项目按“现状”提供，不附带任何明示或暗示的担保，详见 GPL-3.0 条款。
