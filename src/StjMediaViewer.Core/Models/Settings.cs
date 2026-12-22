namespace StjMediaViewer.Core.Models;

/// <summary>媒体库重新定位的结果（用户删了/移动了库目录后修复用）。</summary>
public sealed record LibraryRelocateResult(
    int Updated,
    int Missing,
    string OldPath,
    string NewPath)
{
    public int Total => Updated + Missing;
}

public sealed class LibraryRoot
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IncludeSubfolders { get; set; } = true;
    public bool WatchForChanges { get; set; } = true;
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastScanAt { get; set; }
    public int AssetCount { get; set; }
    public long TotalBytes { get; set; }
}

public sealed class AiSettings
{
    /// <summary>openai | azure-openai | ollama | custom —— 全部走 OpenAI 兼容协议。</summary>
    public string ProviderId { get; set; } = "openai";
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    /// <summary>DPAPI 加密后的密文（Base64）。空表示未配置。</summary>
    public string? ProtectedApiKey { get; set; }
    public string VisionModel { get; set; } = "gpt-4o-mini";
    public string? TextModel { get; set; }
    public bool VisionEnabled { get; set; } = true;
    public bool UseJsonSchema { get; set; } = true;
    public int Concurrency { get; set; } = 3;
    public int MaxImageDimension { get; set; } = 1024;
    public int JpegQuality { get; set; } = 82;
    public int TimeoutSeconds { get; set; } = 90;
    public double Temperature { get; set; } = 0.2;
    public int DailyCallLimit { get; set; } = 2000;
    public int MaxRetries { get; set; } = 2;
    public bool DryRun { get; set; }
    public Dictionary<string, string> ExtraHeaders { get; set; } = new();
    public string? CustomPrompt { get; set; }

    public bool HasApiKey => !string.IsNullOrWhiteSpace(ProtectedApiKey);
}

public sealed class GridSettings
{
    public int CardSize { get; set; } = 220;
    public bool ShowFilename { get; set; } = true;
    public bool ShowBadges { get; set; } = true;
    public string Density { get; set; } = "comfortable"; // compact | comfortable | spacious
    public int ThumbnailQuality { get; set; } = 320;
}

/// <summary>字体设置：可整体替换字体家族，也可给各字号层级分别指定。</summary>
public sealed class FontSettings
{
    /// <summary>统一字体家族；空 = 系统默认。</summary>
    public string? Family { get; set; }

    /// <summary>是否分别设置各层级字体。</summary>
    public bool PerRole { get; set; }

    public string? DisplayFamily { get; set; }
    public string? TitleFamily { get; set; }
    public string? SubtitleFamily { get; set; }
    public string? BodyFamily { get; set; }
    public string? CaptionFamily { get; set; }
}

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public string DesignLanguage { get; set; } = DesignLanguageIds.Fluent;
    public string ThemeMode { get; set; } = "system";  // system | light | dark
    /// <summary>窗口背板：mica（云母，Win11 默认）| acrylic（亚克力毛玻璃）| none（纯色）。</summary>
    public string BackdropMode { get; set; } = "mica";
    public string Locale { get; set; } = "zh-CN";
    public List<LibraryRoot> Libraries { get; set; } = new();

    /// <summary>
    /// 从云同步下载下来的文件 → 来源目标名（完整路径为键）。
    /// 扫描入库时用它给素材打上「来自云同步」标记，素材库就能按来源筛选。
    /// </summary>
    public Dictionary<string, string> CloudOrigins { get; set; } = new();
    public string? LastLibraryId { get; set; }
    public AiSettings Ai { get; set; } = new();
    public GridSettings Grid { get; set; } = new();
    public FontSettings Font { get; set; } = new();

    public string? FfmpegPath { get; set; }
    public string? FfprobePath { get; set; }
    public bool UseFfmpegWhenAvailable { get; set; } = true;
    public bool UseOnlineGeocoding { get; set; }

    /// <summary>地图 Web 服务 key 的 DPAPI 密文（Base64），空表示未配置。</summary>
    public string? ProtectedMapApiKey { get; set; }
    public bool HasMapApiKey => !string.IsNullOrWhiteSpace(ProtectedMapApiKey);

    /// <summary>最近一次地图位置补齐的结果说明。</summary>
    public string LastGeoBackfillReport { get; set; } = "还没有补齐过";
    public bool WriteXmpOnSave { get; set; } = true;

    /// <summary>拖到外部软件时带哪些文件：all=RAW+JPEG（默认）/ raw / jpeg / main（只主文件）。</summary>
    public string DragFileMode { get; set; } = "all";
    public bool AutoClassifyOnImport { get; set; }
    public int ThumbnailCacheMb { get; set; } = 512;

    /// <summary>缩略图缓存根目录；null/空 = 默认 %LOCALAPPDATA%\StjMediaViewer\Cache。</summary>
    public string? CacheDirectory { get; set; }

    /// <summary>自动清理缓存（启动时 + 按间隔）。</summary>
    public bool CacheAutoCleanEnabled { get; set; } = true;

    /// <summary>缓存文件最多保留多少天（0 = 不限）。</summary>
    public int CacheMaxAgeDays { get; set; } = 90;

    /// <summary>自动清理间隔（小时）。</summary>
    public int CacheCleanIntervalHours { get; set; } = 6;
    public int ScanParallelism { get; set; } = 4;
    public bool WatchLibraries { get; set; } = true;

    /// <summary>用户 LUT 目录（放 .cube 文件的文件夹；为空时用默认目录）。</summary>
    public string? LutFolderPath { get; set; }
    /// <summary>识别到 Sony 相机 + Log 素材时自动套用内置基准 LUT。</summary>
    /// <summary>总开关：是否按"设备绑定"给 Log 素材自动套监视 LUT。</summary>
    public bool AutoAssignLutForSony { get; set; } = true;

    /// <summary>
    /// 照片 / 视频分成两个媒体库（侧边栏两个入口，不同图标）。默认开启。
    /// 只影响展示与导卡后的落位，不动磁盘文件、不复制素材。
    /// </summary>
    public bool SplitMediaKindLibraries { get; set; } = true;

    /// <summary>
    /// 导卡时创建的临时素材库（library root id → 信息）。
    /// 主素材库视图会排除这些库根，只有临时库标签页显示；「导入到素材库」或关闭标签页选择合并时才解除。
    /// </summary>
    public List<TempLibraryInfo> TempLibraries { get; set; } = new();

    /// <summary>设备 ↔ LUT 绑定表（设备键 → LUT id）。只有命中的设备才会自动套。</summary>
    public List<DeviceLutBinding> DeviceLutBindings { get; set; } = new();

    /// <summary>自定义设备名：设备标识（device_key）→ 用户起的名字，例如 "SONY ILCE-7M4" → "我的 A7M4"。</summary>
    public Dictionary<string, string> DeviceAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>云同步目标（坚果云 WebDAV / Nextcloud / 群晖 NAS / 本地挂载目录）。</summary>
    public List<CloudTarget> CloudTargets { get; set; } = new();

    /// <summary>音效库扫描的文件夹（可多个，递归扫描音频文件）。</summary>
    public List<string> SoundLibraryFolders { get; set; } = new();

    /// <summary>媒体库扫描时排除的文件夹（不索引、不显示）。</summary>
    public List<string> ExcludedFolders { get; set; } = new();

    /// <summary>自动同步总开关（单目标另有自己的 AutoSync）。</summary>
    public bool CloudAutoSyncEnabled { get; set; } = true;
    /// <summary>新用户引导是否已完成（false → 启动时进入引导页）。</summary>
    public bool OnboardingCompleted { get; set; }

    /// <summary>进入引导前的主题（引导演示固定用浅色，结束后恢复/切深色用）。</summary>
    public string? ThemeBeforeOnboarding { get; set; }

    public bool ShowGlassShowcase { get; set; }

    /// <summary>素材库「显示 → 画面搜索」开关，记住上次状态。</summary>
    public bool VisualSearchEnabled { get; set; }

    /// <summary>
    /// 用户是否手动改过「画面搜索」开关。没改过时按“默认开启”处理——
    /// 否则索引都建好了却因为一个默认关着的开关搜不了，很容易被当成功能坏了。
    /// </summary>
    public bool VisualSearchChosen { get; set; }
    public string? LastViewId { get; set; }

    /// <summary>素材双击 / 回车打开方式：system（系统默认应用，默认）| builtin（内置预览层）。</summary>
    public string DoubleClickOpenMode { get; set; } = "system";

    /// <summary>LocalSend 远程导入与素材网址分享设置。</summary>
    public LocalSendSettings LocalSend { get; set; } = new();

    /// <summary>视频预览代理设置。</summary>
    public VideoProxySettings VideoProxy { get; set; } = new();
}

/// <summary>LocalSend 远程导入 / 分享设置。</summary>
public sealed class LocalSendSettings
{
    /// <summary>是否随应用启动 LocalSend 远程导入接收。</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>自定义用户名（本机在局域网里显示的名字）；空 = 系统用户名。</summary>
    public string? Alias { get; set; }
    /// <summary>接收端口（默认 53317，协议默认端口）。</summary>
    public int Port { get; set; } = 53317;
    /// <summary>可选 PIN；非空时发送端必须在 prepare-upload 里带上相同 PIN。</summary>
    public string? Pin { get; set; }
    /// <summary>接收后进入临时素材库（与导入页勾选「导入到临时素材库」等价）。</summary>
    public bool ReceiveToTempLibrary { get; set; }
    /// <summary>分享素材网址时同时附带/生成同名 XMP 边车。</summary>
    public bool ShareIncludeXmp { get; set; } = true;
}

/// <summary>视频预览代理设置。</summary>
public sealed class VideoProxySettings
{
    /// <summary>Quick Look 播放视频时自动使用已缓存的预览代理。</summary>
    public bool AutoUseInQuickLook { get; set; } = true;
    /// <summary>设置页扫描目录里的「高规格」判定阈值：宽度/像素超过此值视为高规格（0=仅按编码/位深判断）。</summary>
    public int HighSpecMinWidth { get; set; } = 3840;
}

/// <summary>
/// 设计语言标识。当前产品只保留一套：Fluent（微软设计语言）。
/// 历史版本尝试过 Material Design 3 与 Liquid Glass 皮肤，因观感不达标已下线；
/// 这里保留 Normalize 收口，保证旧 settings.json 里的 "md3"/"glass" 会安全回落到 Fluent。
/// </summary>
public static class DesignLanguageIds
{
    public const string Fluent = "fluent";

    public static readonly string[] All = { Fluent };

    public static bool IsValid(string? id) => id is Fluent;
    public static string Normalize(string? id) => Fluent;
}