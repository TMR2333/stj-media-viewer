# 快速开始

## 系统要求

- Windows 10 / 11 x64
- 建议预留足够的缩略图缓存空间
- AI 分类、视频转码、音效波形需要 ffmpeg；部分功能在缺少 ffmpeg 时会降级

## 安装

从 [GitCode Releases](https://gitcode.com/TMR2333/stj-media-viewer/releases/latest) 或 [GitHub Releases](https://github.com/TMR2333/stj-media-viewer/releases/latest) 下载：

| 文件 | 说明 |
| --- | --- |
| `STJMediaViewer-<版本>-Setup.exe` | 安装版 |
| `STJMediaViewer-<版本>-portable.exe` | 便携版，免安装 |
| `STJMediaViewer-<版本>-macos-arm64-x86_64.dmg` | macOS 版 |
| `STJMediaViewer-Android-*.apk` | Android 移动伴生版 |
| `STJMobile-*-unsigned.ipa` | iOS 版 |

便携版可以放到任意目录双击运行；移动软件目录后，如果缩略图不显示，重新在设置里指定缓存目录或重新扫描即可。

## 首次启动

首次启动会自动进入新用户引导：

![新用户引导](assets/final-onboarding.png)

1. **欢迎**：了解分类、AI 与只读扫描。
2. **素材库**：选择一个素材文件夹，只读扫描建立索引；也可以跳过。
3. **AI 识别**：填写 BaseUrl、API Key 与模型名，可先测试连接；也可以跳过。
4. **偏好**：设置 Sony Log 自动 LUT、后台缩略图预热与缓存上限。
5. **完成**：进入素材库。

之后可以在「设置 → 关于 → 重新播放新用户引导」再次打开。

## 添加素材库

1. 打开素材库页面。
2. 在设置或库管理里添加一个或多个素材文件夹。
3. 等待扫描完成（枚举 → 读元数据 → 写索引）。
4. 扫描完成后，素材会按格式、设备、时间、地点、主题等维度分类。

![设置页](assets/final-settings.png)

## 下一步

- [界面与快捷键](interface.md)
- [素材库与筛选](library.md)
- [常见问题](faq.md)
