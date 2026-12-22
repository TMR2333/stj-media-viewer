# 开发文档

Wiki 主要面向使用者。开发与验证相关的入口如下：

## 参考文档

- [项目 README](https://gitcode.com/TMR2333/stj-media-viewer/blob/master/README.md)：功能清单、快速开始与下载
- [更新日志](https://gitcode.com/TMR2333/stj-media-viewer/blob/master/CHANGELOG.md)
- [Wiki 源文件](https://gitcode.com/TMR2333/stj-media-viewer/tree/master/wiki)

## 工程结构

- `src/StjMediaViewer.App`：WinUI 3 桌面应用
- `src/StjMediaViewer.Core`：扫描、元数据、索引、整理、云同步等核心逻辑
- `tools/SelfCheck`：自检与回归测试
- `tools/Installer`：Windows 安装包
- `android/`：Android 伴生版
- `macos` 分支：macOS / iPadOS 原生版

## 本地构建与验证

```powershell
dotnet build src/StjMediaViewer.App/StjMediaViewer.App.csproj -c Debug
```

自检：

```powershell
dotnet build tools/SelfCheck/StjMediaViewer.SelfCheck.csproj -c Debug
tools/SelfCheck/bin/Debug/net10.0-windows10.0.19041.0/win-x64/StjMediaViewer.SelfCheck.exe `
  --library tools/SampleLibrary/out/library --data .tmp/selfcheck-data
```

## 更新 Wiki

Wiki 源文件位于仓库的 `wiki/` 目录，使用 MkDocs Material 构建：

```bash
pip install -r requirements.txt
mkdocs serve
```

构建：

```bash
mkdocs build
```

修改页面时请同步更新 `mkdocs.yml` 的导航，并把截图放到 `wiki/assets/`。

## 发版流程

版本号规则见 `CHANGELOG.md` 顶部说明；每次更新提升版本号、同步仓库并发布发行版。
