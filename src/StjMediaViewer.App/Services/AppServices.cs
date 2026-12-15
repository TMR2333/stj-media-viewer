using StjMediaViewer.Core.Color;
using StjMediaViewer.Core.Abstractions;
using StjMediaViewer.Core.Cloud;
using StjMediaViewer.Core.Devices;
using StjMediaViewer.Core.Import;
using StjMediaViewer.Core.Supply;
using StjMediaViewer.Core.Transcode;
using StjMediaViewer.Core.Ai;
using StjMediaViewer.Core.Catalog;
using StjMediaViewer.Core.Classification;
using StjMediaViewer.Core.Dedup;
using StjMediaViewer.Core.Geo;
using StjMediaViewer.Core.Media;
using StjMediaViewer.Core.Metadata;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Scanning;
using StjMediaViewer.Core.Settings;
using StjMediaViewer.Core.Util;
using StjMediaViewer.Core.Write;
using Microsoft.UI.Xaml;
using StjMediaViewer.App.ViewModels;

namespace StjMediaViewer.App.Services;

/// <summary>
/// 全应用服务容器（手写 DI，够用且零依赖）。
/// 装配顺序：Settings → 基础设施 → 索引库 → 扫描/库 → 智能层 → UI 服务。
/// 真实实现装配失败时自动降级到 demo 实现，保证界面永远能起来（用户至少能看到错误提示）。
/// </summary>
public static class AppServices
{
    public static ISettingsService Settings { get; private set; } = null!;

    /// <summary>统一构造扫描选项：带上设置里的排除文件夹。</summary>
    public static StjMediaViewer.Core.Models.ScanOptions NewScanOptions()
    {
        var opts = new StjMediaViewer.Core.Models.ScanOptions();
        try { opts.ExcludedFolders.AddRange(Settings.Current.ExcludedFolders); } catch { }
        return opts;
    }
    public static IAssetStore Store { get; private set; } = null!;
    public static ILibraryScanner Scanner { get; private set; } = null!;
    public static ILibraryService Library { get; private set; } = null!;
    public static IMetadataService Metadata { get; private set; } = null!;
    public static IMediaDecoder Decoder { get; private set; } = null!;
    public static IImageEncoder Encoder { get; private set; } = null!;
    public static IImageAnalyzer Analyzer { get; private set; } = null!;
    public static IThumbnailService Thumbnails { get; private set; } = null!;
    public static IFfmpegService Ffmpeg { get; private set; } = null!;
    public static IDuplicateFinder Duplicates { get; private set; } = null!;
    public static IRuleClassifier Classifier { get; private set; } = null!;
    public static IAiClient AiClient { get; private set; } = null!;
    public static IAiClassificationService Ai { get; private set; } = null!;
    public static IGeocoder Geocoder { get; private set; } = null!;
    public static IXmpWriter Xmp { get; private set; } = null!;
    public static IAssetOperations Operations { get; private set; } = null!;

    // ---- 外部设备 / 导入 / 核验 ----
    public static IStorageDeviceService Devices { get; private set; } = null!;
    public static IImportService Import { get; private set; } = null!;
    public static IVerificationService Verify { get; private set; } = null!;

    // ---- 云同步 ----
    public static ICloudSyncService Cloud { get; private set; } = null!;
    public static OrganizerService Organizer { get; private set; } = null!;
    public static CloudAutoSyncService CloudAuto { get; private set; } = null!;

    // ---- 转码 / 压缩 ----
    public static ITranscodeService Transcode { get; private set; } = null!;

    // ---- LUT 调色 ----
    public static ILutService Luts { get; private set; } = null!;

    // ---- 后台缩略图预热 ----
    public static ThumbnailWarmup Warmup { get; private set; } = null!;

    /// <summary>视频预览代理：系统解码器不支持 4:2:2 / 10-bit / HEVC 时用 ffmpeg 转 720p 代理再播。</summary>
    public static VideoProxyService VideoProxy { get; private set; } = null!;

    /// <summary>缩略图缓存自动清理服务。</summary>
    public static CacheMaintenanceService CacheMaintenance { get; private set; } = null!;

    /// <summary>LocalSend 远程导入 / 素材网址分享服务。</summary>
    public static LocalSendService LocalSend { get; } = new();

    /// <summary>高规格视频扫描与预览代理批量生成服务。</summary>
    public static VideoProxyBatchService VideoProxyBatch { get; } = new();

    /// <summary>密码加解密（DPAPI）：UI 只碰明文，落盘一律密文。</summary>
    public static class Secrets
    {
        public static string Protect(string plain) => Dpapi.Protect(plain) ?? "";
        public static bool TryUnprotect(string? protectedText, out string plain)
        {
            plain = "";
            if (string.IsNullOrEmpty(protectedText)) return false;
            var raw = Dpapi.Unprotect(protectedText);
            if (raw is null) return false;
            plain = raw;
            return true;
        }
    }

    // ---- UI 侧服务 ----
    public static IDesignLanguageService Design { get; private set; } = null!;

    /// <summary>自定义字体服务（枚举系统字体 + 应用字体 token）。</summary>
    public static FontService Font { get; } = new();

    /// <summary>临时素材库（导卡）：创建、登记、合并到主素材库。</summary>
    public static TempLibraryService TempLibraries { get; } = new();
    public static IThumbnailLoader Thumbs { get; private set; } = null!;
    public static IWindowChromeService WindowChrome { get; private set; } = null!;
    public static IDialogService Dialogs { get; private set; } = null!;

    public static bool IsReady { get; private set; }
    public static bool IsDemoMode { get; private set; }
    public static string? DemoTakenReason { get; private set; }

    public static event EventHandler? Ready;
    public static event EventHandler? ServicesReplaced;

    public static string AppDataDirectory => Settings.AppDataDirectory;
    /// <summary>缓存根目录：自定义路径优先，否则 %LOCALAPPDATA%\StjMediaViewer\Cache。</summary>
    public static string CacheRootDirectory
    {
        get
        {
            var custom = Settings.Current.CacheDirectory;
            if (!string.IsNullOrWhiteSpace(custom))
            {
                try
                {
                    var full = Path.GetFullPath(custom!);
                    Directory.CreateDirectory(full);   // 旧缓存目录被删掉时自动重建
                    return full;
                }
                catch (Exception ex)
                {
                    // 自定义缓存目录不可用（比如指向已删除的软件文件夹 / 拔掉的移动硬盘）：
                    // 回退到默认目录，保证缩略图还能生成。
                    Log.Warn("自定义缓存目录不可用，回退默认缓存目录", ex);
                }
            }
            return Path.Combine(Settings.AppDataDirectory, "Cache");
        }
    }

    public static string ThumbnailCacheDirectory => Path.Combine(CacheRootDirectory, "thumbs");

    /// <summary>设置里改了缓存路径后热切换：重建缩略图服务 / 加载器 / 预热器（旧缓存留在原目录，可手动清）。</summary>
    public static void ReloadThumbnailCache()
    {
        try
        {
            Thumbnails = new ThumbnailService(Decoder, Encoder, ThumbnailCacheDirectory);
            Thumbs = new ThumbnailLoader(Thumbnails);
            Warmup = new ThumbnailWarmup(Store, Thumbnails, Luts);
        VideoProxy = new VideoProxyService(Ffmpeg, CacheRootDirectory);
            Log.Info($"缩略图缓存目录已切换：{ThumbnailCacheDirectory}");
        }
        catch (Exception ex)
        {
            Log.Warn("切换缩略图缓存目录失败", ex);
        }
    }

    /// <summary>按当前设置清理一次缩略图缓存。</summary>
    public static async Task<CacheCleanResult> CleanThumbnailCacheAsync(CancellationToken ct = default)
    {
        var settings = Settings.Current;
        var maxBytes = settings.ThumbnailCacheMb > 0 ? settings.ThumbnailCacheMb * 1024L * 1024L : 0;
        return await ThumbnailCacheCleaner.CleanAsync(
            ThumbnailCacheDirectory, maxBytes, settings.CacheMaxAgeDays, ct).ConfigureAwait(false);
    }
    public static string LibraryDatabasePath => Path.Combine(Settings.AppDataDirectory, "catalog.db");

    /// <summary>
    /// 经纬度 → 地点：配置了高德 Web 服务 key 时优先走高德逆地理编码，失败或未配置时回退离线城市库。
    /// 批量填写/检视面板/地图选点都走这里，保证「地点分类」口径一致。
    /// </summary>
    public static async Task<GeoPlace?> ResolvePlaceAsync(double latitude, double longitude, CancellationToken ct = default)
    {
        try
        {
            var key = Settings.UnprotectSecret(Settings.Current.ProtectedMapApiKey);
            var envKey = Environment.GetEnvironmentVariable("STJ_MAP_API_KEY");
            if (!string.IsNullOrWhiteSpace(key) || !string.IsNullOrWhiteSpace(envKey))
            {
                using var amap = new StjMediaViewer.Core.Geo.AmapReverseGeocode(string.IsNullOrWhiteSpace(key) ? envKey : key);
                var place = await amap.ReverseAsync(latitude, longitude, ct).ConfigureAwait(false);
                if (place is not null) return place;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn("[geo] 高德逆地理失败，回退离线城市库", ex);
        }
        try { return Geocoder?.Reverse(latitude, longitude); }
        catch (Exception ex)
        {
            Log.Warn("[geo] 离线逆地理失败", ex);
            return null;
        }
    }

    /// <summary>
    /// 启动时补齐历史数据的缺失地点：已有经纬度但国家/省/市为空的素材，按坐标分组逆地理（高德优先、离线城市库回退），
    /// 写回素材库与地图分组（GeoStore），并刷新素材库界面。
    /// </summary>
    public static async Task<int> BackfillMissingPlacesAsync(CancellationToken ct = default)
    {
        try
        {
            if (IsDemoMode || Store is null) return 0;
            var assets = await Store.QueryAsync(new AssetQuery { Limit = 1_000_000 }, ct).ConfigureAwait(false);
            var targets = assets.Where(a => a.Latitude is not null && a.Longitude is not null &&
                (string.IsNullOrWhiteSpace(a.City) || string.IsNullOrWhiteSpace(a.Province) || string.IsNullOrWhiteSpace(a.Country))).ToList();
            if (targets.Count == 0) return 0;

            var groups = targets
                .GroupBy(a => (
                    Math.Round(a.Latitude!.Value, 3),
                    Math.Round(a.Longitude!.Value, 3)))
                .ToList();
            var updated = 0;
            using var geo = new GeoStore(LibraryDatabasePath);
            await geo.InitializeAsync().ConfigureAwait(false);

            foreach (var group in groups)
            {
                ct.ThrowIfCancellationRequested();
                var first = group.First();
                var place = await ResolvePlaceAsync(first.Latitude!.Value, first.Longitude!.Value, ct).ConfigureAwait(false);
                if (place is null) continue;

                foreach (var asset in group)
                {
                    var patch = new BatchEditPatch
                    {
                        Country = string.IsNullOrWhiteSpace(asset.Country) && !string.IsNullOrWhiteSpace(place.Country) ? place.Country : null,
                        Province = string.IsNullOrWhiteSpace(asset.Province) && !string.IsNullOrWhiteSpace(place.Province) ? place.Province : null,
                        City = string.IsNullOrWhiteSpace(asset.City) && !string.IsNullOrWhiteSpace(place.City) ? place.City : null,
                    };
                    if (!patch.HasChanges) continue;
                    var affected = await Store.ApplyBatchEditAsync(new[] { asset.Id }, patch, ct).ConfigureAwait(false);
                    if (affected <= 0) continue;
                    updated++;

                    try
                    {
                        var country = string.IsNullOrWhiteSpace(asset.Country) ? place.Country : asset.Country;
                        var province = string.IsNullOrWhiteSpace(asset.Province) ? place.Province : asset.Province;
                        var city = string.IsNullOrWhiteSpace(asset.City) ? place.City : asset.City;
                        var geoPath = GeoPath.FromSegments(country, province, city, place.District);
                        var source = place.Source == "amap" ? "amap" : "offline";
                        await geo.SetAssetGeoAsync(asset.Id, geoPath, asset.Latitude!.Value, asset.Longitude!.Value, source).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("[geo] 补齐地图分组失败", ex);
                    }
                }
            }

            if (updated > 0)
            {
                Log.Info($"[geo] 启动补齐缺失地点 {updated} 条（共 {targets.Count} 条缺地点素材，{groups.Count} 组坐标）");
                var queue = App.MainWindow?.DispatcherQueue;
                if (queue is null || queue.HasThreadAccess)
                {
                    AppEvents.RaiseLibraryContentChanged();
                }
                else
                {
                    queue.TryEnqueue(() => AppEvents.RaiseLibraryContentChanged());
                }
            }
            return updated;
        }
        catch (OperationCanceledException) { return 0; }
        catch (Exception ex)
        {
            Log.Warn("[geo] 启动补齐缺失地点失败", ex);
            return 0;
        }
    }

    public static async Task InitializeAsync()
    {
        Settings = new JsonSettingsService();
        await Settings.LoadAsync();
        Log.Init(Settings.AppDataDirectory);
        Log.Info("=== STJ Media Viewer 启动 ===");

        try
        {
            await InitializeRealAsync();
            IsDemoMode = false;
        }
        catch (Exception ex)
        {
            DemoTakenReason = ex.Message;
            Log.Error("真实服务装配失败，降级到演示模式", ex);
            await InitializeDemoAsync();
            IsDemoMode = true;
        }

        Thumbs = new ThumbnailLoader(Thumbnails);
        Dialogs = new DialogService();
        Design = new DesignLanguageService();
        WindowChrome = new WindowChromeService();

        // LUT：后台生成内置 LUT + 扫描用户目录，避免首帧缩略图错过自动调色
        _ = Task.Run(async () =>
        {
            try { await Luts.ListAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log.Warn("LUT 预热失败", ex); }
        });

        CacheMaintenance = new CacheMaintenanceService(Settings);
        CacheMaintenance.Start();

        IsReady = true;
        ServicesReplaced?.Invoke(null, EventArgs.Empty);
        Ready?.Invoke(null, EventArgs.Empty);
        _ = LocalSend.StartIfEnabledAsync();
        Log.Info($"服务初始化完成（demo={IsDemoMode}, ffmpeg={Ffmpeg.IsAvailable}, geocoder={Geocoder.IsReady}）");
    }

    private static async Task InitializeRealAsync()
    {
        Metadata = new MetadataService();
        Classifier = new RuleBasedClassifier();
        Geocoder = new OfflineGeocoder();
        Ffmpeg = new FfmpegService(Settings);
        Encoder = new ImageEncoder();
        Analyzer = new ImageAnalyzer();
        Decoder = new MediaDecoder(Metadata, Ffmpeg);
        Thumbnails = new ThumbnailService(Decoder, Encoder, ThumbnailCacheDirectory);

        Store = new SqliteAssetStore(LibraryDatabasePath);
        await Store.InitializeAsync();

        Scanner = new LibraryScanner(Metadata, Classifier, Geocoder, Settings);
        Library = new LibraryService(Store, Scanner, Settings);
        Duplicates = new DuplicateFinder(Decoder);
        Xmp = new XmpWriter();
        Operations = new AssetOperations(Store);

        Devices = new StorageDeviceService();
        Import = new ImportService(Metadata, Geocoder, Library);
        Verify = new FileVerificationService();
        Transcode = new TranscodeService(Ffmpeg);
        Luts = new LutService(Settings, Decoder, Encoder);
        Warmup = new ThumbnailWarmup(Store, Thumbnails, Luts);
        VideoProxy = new VideoProxyService(Ffmpeg, CacheRootDirectory);
        Cloud = new CloudSyncService(store: Store, xmp: Xmp);
        // 下载成功 → 记住"这个文件来自哪个云同步目标"，素材库可据此筛选「来自云同步」
        CloudSyncService.FileDownloaded += (path, origin) =>
        {
            try
            {
                var settings = Settings.Current;
                lock (settings.CloudOrigins) settings.CloudOrigins[PathUtil.Normalize(path)] = origin;
                _ = Settings.SaveAsync();
            }
            catch (Exception ex) { Log.Warn($"[cloud] 记录来源失败：{ex.Message}"); }
        };
        // 别把 App 自己的缓存/数据目录当素材同步（缩略图缓存被用户放进库里时也安全）
        CloudSyncService.ExcludeDirectory(Path.Combine(Settings.AppDataDirectory, "Cache"));
        CloudSyncService.ExcludeDirectory(ThumbnailCacheDirectory);
        CloudAuto = new CloudAutoSyncService(Settings, Cloud);
        Organizer = new OrganizerService(Settings.AppDataDirectory, Cloud);

        AiClient = new OpenAiCompatibleClient(Settings);
        Ai = new AiClassificationService(AiClient, Decoder, Encoder, Settings);

        // 地理编码库（约 2 万城市）懒加载，不阻塞启动
        _ = Task.Run(async () =>
        {
            try { await Geocoder.EnsureLoadedAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log.Warn("地理编码库加载失败", ex); }
        });
    }

    private static Task InitializeDemoAsync()
    {
        var demo = DemoLibrary.Build();
        Store = new FallbackAssetStore(demo);
        Thumbnails = new FallbackThumbnailService();
        Library = new FallbackLibraryService(Store);
        Duplicates = new FallbackDuplicateFinder();
        Xmp = new FallbackXmpWriter();
        Operations = new FallbackAssetOperations();
        Metadata = new NullMetadataService();
        Decoder = new NullMediaDecoder();
        Encoder = new NullImageEncoder();
        Analyzer = new NullImageAnalyzer();
        Ffmpeg = new NullFfmpegService();
        Scanner = new FallbackScanner();
        Classifier = new FallbackRuleClassifier();
        AiClient = new NullAiClient();
        Ai = new NullAiClassificationService();
        Geocoder = new FallbackGeocoder();
        Devices = new FallbackStorageDeviceService();
        Import = new FallbackImportService();
        Verify = new FallbackVerificationService();
        Transcode = new FallbackTranscodeService();
        Luts = new FallbackLutService();
        Warmup = new ThumbnailWarmup(Store, Thumbnails, Luts);
        VideoProxy = new VideoProxyService(Ffmpeg, CacheRootDirectory);
        Cloud = new FallbackCloudSyncService();
        CloudAuto = new CloudAutoSyncService(Settings, Cloud);
        Organizer = new OrganizerService(Settings.AppDataDirectory, Cloud);
        return Task.CompletedTask;
    }

    /// <summary>设备显示名（自定义名称优先，没设置就用 device_key）。</summary>
    public static string DeviceAlias(string? deviceKey)
        => Core.Models.DeviceNames.Display(deviceKey, Settings?.Current?.DeviceAliases);

    /// <summary>设置变更后重新执行一遍按设置初始化的部分（当前只有 ffmpeg 路径）。</summary>
    public static void ReinitializeTools()
    {
        try { Ffmpeg = new FfmpegService(Settings); }
        catch (Exception ex) { Log.Warn("重新初始化 ffmpeg 失败", ex); }
    }
}