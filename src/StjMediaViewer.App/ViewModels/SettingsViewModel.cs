using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Exchange;
using StjMediaViewer.Core.Geo;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
#pragma warning disable MVVMTK0045 // 本应用未启用 AOT；[ObservableProperty] 字段写法在 WinUI 3 下等价且更易读


namespace StjMediaViewer.App.ViewModels;

/// <summary>媒体库列表里的一行。</summary>
public sealed partial class LibraryItemViewModel : ObservableObject
{
    public LibraryItemViewModel(LibraryRoot root)
    {
        Root = root;
    }

    public LibraryRoot Root { get; }

    public string Id => Root.Id;
    public string Name => string.IsNullOrWhiteSpace(Root.Name) ? Root.Path : Root.Name;
    public string Path => Root.Path;

    [ObservableProperty]
    private int _assetCount;

    [ObservableProperty]
    private string _sizeText = "—";

    [ObservableProperty]
    private string _lastScanText = "从未扫描";

    [ObservableProperty]
    private string _countText = "";
}

/// <summary>
/// 设置页状态：AI 接入 / 设计语言 / 媒体库 / 工具链 / 关于。
/// 所有改动即时写回 <see cref="AppServices.Settings"/> 并防抖 SaveAsync（400ms），
/// API Key 只在内存里保留明文，落盘前一律 <see cref="ISettingsService.ProtectSecret"/>。
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private const int SaveDebounceMs = 400;

    public static SettingsViewModel Shared { get; } = new();

    private readonly DispatcherQueueTimer? _saveTimer;
    private readonly DispatcherQueueTimer? _hintTimer;
    private bool _loading;

    private SettingsViewModel()
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        if (queue is not null)
        {
            _saveTimer = queue.CreateTimer();
            _saveTimer.Interval = TimeSpan.FromMilliseconds(SaveDebounceMs);
            _saveTimer.IsRepeating = false;
            _saveTimer.Tick += async (_, _) => await SaveAsync();

            _hintTimer = queue.CreateTimer();
            _hintTimer.Interval = TimeSpan.FromSeconds(2.5);
            _hintTimer.IsRepeating = false;
            _hintTimer.Tick += (_, _) => SavedHintVisibility = Visibility.Collapsed;
        }
    }

    // ==================================================================================
    //  AI 接入
    // ==================================================================================
    [ObservableProperty]
    private string _providerId = "openai";

    [ObservableProperty]
    private string _providerName = "OpenAI";

    [ObservableProperty]
    private string _baseUrl = "";

    /// <summary>明文 API Key，只在内存；落盘走 ProtectSecret。由码后 PasswordBox 写入。</summary>
    public string ApiKey { get; private set; } = "";

    [ObservableProperty]
    private string _keyStatusText = "尚未配置 API Key";

    [ObservableProperty]
    private Visibility _keyConfiguredVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private string _visionModel = "gpt-4o-mini";

    [ObservableProperty]
    private string _textModel = "";

    [ObservableProperty]
    private bool _useJsonSchema = true;

    [ObservableProperty]
    private bool _dryRun;

    [ObservableProperty]
    private int _concurrency = 3;

    [ObservableProperty]
    private int _timeoutSeconds = 90;

    [ObservableProperty]
    private int _maxImageDimension = 1024;

    [ObservableProperty]
    private int _jpegQuality = 82;

    [ObservableProperty]
    private int _dailyCallLimit = 2000;

    [ObservableProperty]
    private string _customPrompt = "";

    [ObservableProperty]
    private string _testStatus = "";

    [ObservableProperty]
    private Visibility _testSuccessVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private Visibility _testErrorVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private string _testErrorText = "";

    [ObservableProperty]
    private bool _isTesting;

    [ObservableProperty]
    private string _testButtonText = "测试连接";

    [ObservableProperty]
    private bool _hasApiKey;

    public Visibility OpenAiSelectedVisibility => ProviderId == "openai" ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AzureSelectedVisibility => ProviderId == "azure-openai" ? Visibility.Visible : Visibility.Collapsed;
    public Visibility OllamaSelectedVisibility => ProviderId == "ollama" ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CustomSelectedVisibility => ProviderId == "custom" ? Visibility.Visible : Visibility.Collapsed;

    partial void OnProviderIdChanged(string value)
    {
        ProviderName = ProviderId switch
        {
            "azure-openai" => "Azure OpenAI",
            "ollama" => "Ollama（本地）",
            "custom" => "自定义网关",
            _ => "OpenAI",
        };
        OnPropertyChanged(nameof(OpenAiSelectedVisibility));
        OnPropertyChanged(nameof(AzureSelectedVisibility));
        OnPropertyChanged(nameof(OllamaSelectedVisibility));
        OnPropertyChanged(nameof(CustomSelectedVisibility));
    }

    /// <summary>切换 Provider 预设：自动填 BaseUrl / 模型（Azure 与自定义保留用户已填内容）。</summary>
    public void ApplyProviderPreset(string id)
    {
        ProviderId = id;
        switch (id)
        {
            case "openai":
                if (string.IsNullOrWhiteSpace(BaseUrl) || BaseUrl.Contains("127.0.0.1") || BaseUrl.Contains("azure") || BaseUrl.Contains("localhost"))
                    BaseUrl = "https://api.openai.com/v1";
                if (string.IsNullOrWhiteSpace(VisionModel) || VisionModel.StartsWith("llava") || VisionModel.StartsWith("mock"))
                    VisionModel = "gpt-4o-mini";
                break;
            case "azure-openai":
                if (string.IsNullOrWhiteSpace(BaseUrl) || BaseUrl.Contains("api.openai.com") || BaseUrl.Contains("127.0.0.1"))
                    BaseUrl = "https://YOUR-RESOURCE.openai.azure.com/openai/deployments/YOUR-DEPLOYMENT";
                break;
            case "ollama":
                BaseUrl = "http://127.0.0.1:11434/v1";
                if (string.IsNullOrWhiteSpace(VisionModel) || VisionModel.StartsWith("gpt") || VisionModel.StartsWith("mock"))
                    VisionModel = "llava";
                break;
            case "custom":
                if (BaseUrl.Contains("api.openai.com") || BaseUrl.Contains("YOUR-RESOURCE"))
                    BaseUrl = "";
                break;
        }
        ScheduleSave();
    }

    /// <summary>重新播放新用户引导（设置里随时可回看）。</summary>
    public void ReplayOnboarding()
    {
        AppServices.Settings.Current.OnboardingCompleted = false;
        _ = AppServices.Settings.SaveAsync();
        Views.ShellPage.Current?.ShowOnboarding(replay: true);
    }

    public void SetApiKey(string? key)
    {
        ApiKey = key ?? "";
        HasApiKey = !string.IsNullOrWhiteSpace(ApiKey);
        KeyStatusText = HasApiKey ? "已填写（保存后 DPAPI 加密落盘）" : "尚未配置 API Key";
        KeyConfiguredVisibility = HasApiKey ? Visibility.Visible : Visibility.Collapsed;
        ScheduleSave();
    }

    partial void OnHasApiKeyChanged(bool value) => OnPropertyChanged(nameof(ApiReadyVisibility));

    public Visibility ApiReadyVisibility => HasApiKey || DryRun ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>未配置 Key 时的引导卡片可见性。</summary>
    public Visibility ApiMissingVisibility => HasApiKey ? Visibility.Collapsed : Visibility.Visible;

    partial void OnDryRunChanged(bool value)
    {
        OnPropertyChanged(nameof(ApiReadyVisibility));
        OnPropertyChanged(nameof(ApiMissingVisibility));
        ScheduleSave();
    }

    // ==================================================================================
    //  外观 / 明暗（设计语言已收敛为单一 Fluent，不再提供切换）
    // ==================================================================================
    [ObservableProperty]
    private string _designId = DesignLanguageIds.Fluent;

    [ObservableProperty]
    private string _themeMode = "system";

    public async Task ApplyThemeModeAsync(string mode)
    {
        ThemeMode = mode;
        try
        {
            await AppServices.Design.SetThemeModeAsync(mode);
            ShellPageThemeHook();
            AppEvents.SetStatus(mode switch
            {
                "light" => "已切换到浅色主题",
                "dark" => "已切换到深色主题",
                _ => "已切换为跟随系统主题",
            });
        }
        catch (Exception ex)
        {
            Log.Warn("切换明暗模式失败", ex);
        }
    }

    /// <summary>设置页改主题后同步 Shell 的根元素（ShellPage 自己会从设置解析）。</summary>
    private static void ShellPageThemeHook()
    {
        try { Views.ShellPage.Current?.ApplyThemeFromSettings(); }
        catch (Exception ex) { Log.Warn("同步 Shell 主题失败", ex); }
    }

    public static string DesignDisplayName(string id) => "Fluent Design";

    // ==================================================================================
    //  媒体库
    // ==================================================================================
    public ObservableCollection<LibraryItemViewModel> Libraries { get; } = new();

    /// <summary>媒体库扫描时排除的文件夹。</summary>
    public ObservableCollection<string> ExcludedFolders { get; } = new();

    [ObservableProperty] private string _excludedFoldersStatus = "未排除任何文件夹";

    public Visibility ExcludedEmptyVisibility => ExcludedFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public void LoadExcludedFolders()
    {
        ExcludedFolders.Clear();
        foreach (var folder in AppServices.Settings.Current.ExcludedFolders) ExcludedFolders.Add(folder);
        RefreshExcludedStatus();
    }

    public async Task AddExcludedFolderAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;
        var list = AppServices.Settings.Current.ExcludedFolders;
        if (list.Any(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase))) return;
        // 如果已有父目录被排除，子目录不必重复添加
        if (list.Any(f => folder.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))) return;
        list.Add(folder);
        await SaveAsync();
        LoadExcludedFolders();
        ExcludedFoldersStatus = "已排除，点「刷新」重新扫描后生效";
    }

    public async Task RemoveExcludedFolderAsync(string folder)
    {
        var list = AppServices.Settings.Current.ExcludedFolders;
        var removed = list.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return;
        await SaveAsync();
        LoadExcludedFolders();
        ExcludedFoldersStatus = "已移除排除，点「刷新」重新扫描后生效";
    }

    private void RefreshExcludedStatus()
    {
        ExcludedFoldersStatus = ExcludedFolders.Count == 0
            ? "未排除任何文件夹"
            : $"已排除 {ExcludedFolders.Count} 个文件夹（扫描时跳过，重新扫描后生效）";
        OnPropertyChanged(nameof(ExcludedEmptyVisibility));
    }

    [ObservableProperty]
    private string _librarySummary = "";

    [ObservableProperty]
    private Visibility _libraryEmptyVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private bool _isLibraryBusy;

    [ObservableProperty]
    private string _libraryBusyText = "";

    // ==================================================================================
    //  工具链
    // ==================================================================================
    [ObservableProperty]
    private string _cachePath = "";

    [ObservableProperty]
    private int _cacheLimitMb = 512;

    [ObservableProperty]
    private bool _cacheAutoClean = true;

    [ObservableProperty]
    private int _cacheMaxAgeDays = 90;

    [ObservableProperty]
    private int _cacheCleanIntervalHours = 6;

    [ObservableProperty]
    private string _cacheCleanStatus = "";

    [ObservableProperty]
    private string _ffmpegPath = "";

    [ObservableProperty]
    private string _ffmpegStatus = "";

    [ObservableProperty]
    private Visibility _ffmpegOkVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private Visibility _ffmpegMissingVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private string _geocoderStatus = "";

    [ObservableProperty]
    private Visibility _geocoderOkVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private Visibility _geocoderMissingVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private string _cacheText = "";

    // ---------------- 缩略图预热 ----------------
    [ObservableProperty] private string _warmupText = "缩略图预热：未开始";
    [ObservableProperty] private double _warmupProgress;
    [ObservableProperty] private Visibility _warmupProgressVisibility = Visibility.Collapsed;
    [ObservableProperty] private string _warmupButtonText = "后台预热整个库";
    [ObservableProperty] private bool _warmupRunning;

    [ObservableProperty]
    private bool _isClearingCache;

    // ==================================================================================
    //  关于
    // ==================================================================================
    [ObservableProperty]
    private string _versionText = "";

    [ObservableProperty]
    private string _settingsPath = "";

    [ObservableProperty]
    private string _appDataPath = "";

    [ObservableProperty]
    private string _runtimeSummary = "";

    [ObservableProperty]
    private string _demoReason = "";

    [ObservableProperty]
    private Visibility _demoVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private string _savedHint = "已保存";

    [ObservableProperty]
    private Visibility _savedHintVisibility = Visibility.Collapsed;

    // ==================================================================================
    //  加载
    // ==================================================================================

    // ==================================================================================
    //  自定义字体
    // ==================================================================================
    public const string FontDefaultLabel = "（系统默认）";

    public ObservableCollection<string> FontFamilies { get; } = new();

    [ObservableProperty] private string _fontFamily = FontDefaultLabel;
    [ObservableProperty] private bool _fontPerRole;
    [ObservableProperty] private string _fontDisplay = FontDefaultLabel;
    [ObservableProperty] private string _fontTitle = FontDefaultLabel;
    [ObservableProperty] private string _fontSubtitle = FontDefaultLabel;
    [ObservableProperty] private string _fontBody = FontDefaultLabel;
    [ObservableProperty] private string _fontCaption = FontDefaultLabel;

    public Visibility FontPerRoleVisibility => FontPerRole ? Visibility.Visible : Visibility.Collapsed;

    partial void OnFontPerRoleChanged(bool value)
    {
        OnPropertyChanged(nameof(FontPerRoleVisibility));
        if (!_loading) _ = ApplyFontSettingsAsync();
    }

    private void EnsureFontFamilies()
    {
        if (FontFamilies.Count > 0) return;
        FontFamilies.Add(FontDefaultLabel);
        foreach (var family in AppServices.Font.InstalledFonts) FontFamilies.Add(family);
    }

    private void LoadFontSettings(FontSettings? font)
    {
        EnsureFontFamilies();
        font ??= new FontSettings();
        FontFamily = PickFont(font.Family);
        FontPerRole = font.PerRole;
        FontDisplay = PickFont(font.DisplayFamily);
        FontTitle = PickFont(font.TitleFamily);
        FontSubtitle = PickFont(font.SubtitleFamily);
        FontBody = PickFont(font.BodyFamily);
        FontCaption = PickFont(font.CaptionFamily);
    }

    private string PickFont(string? family)
        => string.IsNullOrWhiteSpace(family) || !FontFamilies.Contains(family) ? FontDefaultLabel : family!;

    private static string? UnpickFont(string value)
        => string.IsNullOrWhiteSpace(value) || value == FontDefaultLabel ? null : value;

    /// <summary>把界面上的字体选择写回设置并立即生效（会重建视觉树）。</summary>
    public async Task ApplyFontSettingsAsync()
    {
        try
        {
            var font = AppServices.Settings.Current.Font ??= new FontSettings();
            font.Family = UnpickFont(FontFamily);
            font.PerRole = FontPerRole;
            font.DisplayFamily = UnpickFont(FontDisplay);
            font.TitleFamily = UnpickFont(FontTitle);
            font.SubtitleFamily = UnpickFont(FontSubtitle);
            font.BodyFamily = UnpickFont(FontBody);
            font.CaptionFamily = UnpickFont(FontCaption);
            await AppServices.Settings.SaveAsync();
            AppServices.Font.Apply(font, rebuild: true);
        }
        catch (Exception ex)
        {
            Log.Warn("应用自定义字体失败", ex);
        }
    }

    public async Task LoadAsync()
    {
        LoadExcludedFolders();
        _loading = true;
        try
        {
            var settings = AppServices.Settings.Current;
            var ai = settings.Ai;
            LoadDragFileMode();

            ProviderId = NormalizeProvider(ai.ProviderId);
            BaseUrl = ai.BaseUrl;
            VisionModel = ai.VisionModel;
            TextModel = ai.TextModel ?? "";
            UseJsonSchema = ai.UseJsonSchema;
            DryRun = ai.DryRun;
            Concurrency = ai.Concurrency <= 0 ? 3 : ai.Concurrency;
            TimeoutSeconds = ai.TimeoutSeconds <= 0 ? 90 : ai.TimeoutSeconds;
            MaxImageDimension = ai.MaxImageDimension <= 0 ? 1024 : ai.MaxImageDimension;
            JpegQuality = ai.JpegQuality is <= 0 or > 100 ? 82 : ai.JpegQuality;
            DailyCallLimit = ai.DailyCallLimit <= 0 ? 2000 : ai.DailyCallLimit;
            CustomPrompt = ai.CustomPrompt ?? "";

            ApiKey = DecryptKey(ai.ProtectedApiKey);
            MapApiKey = DecryptKey(settings.ProtectedMapApiKey);
            MapApiKeyStatusText = string.IsNullOrWhiteSpace(MapApiKey)
                ? "尚未配置地图 Web 服务 key（高德 Web 服务 key）"
                : "已配置（DPAPI 加密保存）";
            BackfillText = string.IsNullOrWhiteSpace(settings.LastGeoBackfillReport)
                ? "还没有补齐过" : settings.LastGeoBackfillReport;
            HasApiKey = !string.IsNullOrWhiteSpace(ApiKey);
            KeyStatusText = HasApiKey ? "已配置（DPAPI 加密保存）" : "尚未配置 API Key";
            KeyConfiguredVisibility = HasApiKey ? Visibility.Visible : Visibility.Collapsed;
            OnPropertyChanged(nameof(ApiReadyVisibility));
            OnPropertyChanged(nameof(ApiMissingVisibility));

            DesignId = AppServices.Design.CurrentId;
            ThemeMode = (settings.ThemeMode ?? "system").ToLowerInvariant();
            LoadFontSettings(settings.Font);

            FfmpegPath = settings.FfmpegPath ?? "";
            CachePath = settings.CacheDirectory ?? "";
            CacheLimitMb = settings.ThumbnailCacheMb <= 0 ? 512 : settings.ThumbnailCacheMb;
            CacheAutoClean = settings.CacheAutoCleanEnabled;
            CacheMaxAgeDays = settings.CacheMaxAgeDays;
            CacheCleanIntervalHours = settings.CacheCleanIntervalHours <= 0 ? 6 : settings.CacheCleanIntervalHours;
            CacheCleanStatus = AppServices.CacheMaintenance?.LastRun is { } last && last > DateTimeOffset.MinValue
                ? $"上次自动清理：{last:yyyy-MM-dd HH:mm}"
                : "还没自动清理过";
            SettingsPath = AppServices.Settings.SettingsFilePath;
            AppDataPath = AppServices.Settings.AppDataDirectory;
            VersionText = ResolveVersion();
            DemoVisibility = AppServices.IsDemoMode ? Visibility.Visible : Visibility.Collapsed;
            DemoReason = AppServices.DemoTakenReason ?? "";
            RuntimeSummary = BuildRuntimeSummary();

            await RefreshLibrariesAsync();
            LoadSplitLibrarySetting();
            await LoadDeviceAliasesAsync();
            await LoadDeviceLutBindingsAsync();
            await RefreshToolStatusAsync();
            await RefreshCacheSizeAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("加载设置失败", ex);
            AppEvents.SetError($"加载设置失败：{ex.Message}");
        }
        finally
        {
            _loading = false;
        }
    }

    private static string NormalizeProvider(string? id) => (id ?? "").Trim().ToLowerInvariant() switch
    {
        "azure-openai" or "azure" => "azure-openai",
        "ollama" => "ollama",
        "custom" => "custom",
        _ => "openai",
    };

    private static string DecryptKey(string? protectedKey)
    {
        if (string.IsNullOrWhiteSpace(protectedKey)) return "";
        try { return AppServices.Settings.UnprotectSecret(protectedKey) ?? ""; }
        catch (Exception ex)
        {
            Log.Warn("解密 API Key 失败", ex);
            return "";
        }
    }

    private static string ResolveVersion()
    {
        try
        {
            var asm = typeof(App).Assembly;
            var info = asm.GetName().Version;
            var attr = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault();
            var v = attr?.InformationalVersion ?? info?.ToString() ?? "1.0.0";
            var plus = v.IndexOf('+');
            if (plus > 0) v = v[..plus];
            return $"STJ Media Viewer {v}";
        }
        catch
        {
            return "STJ Media Viewer";
        }
    }

    private static string BuildRuntimeSummary()
    {
        try
        {
            var parts = new List<string>
            {
                $".NET {Environment.Version}",
                Environment.Is64BitProcess ? "x64" : "x86",
                $"OS {Environment.OSVersion.Version}",
            };
            if (AppServices.IsDemoMode)
                parts.Add("演示模式");
            else
                parts.Add("已接入真实索引库");
            return string.Join(" · ", parts);
        }
        catch
        {
            return "";
        }
    }

    // ==================================================================================
    //  保存
    // ==================================================================================
    public void ScheduleSave()
    {
        if (_loading) return;
        _saveTimer?.Stop();
        _saveTimer?.Start();
    }

    // ==================================================================
    //  设置与图片数据导入导出（跨平台交换文件 v1）
    // ==================================================================

    [ObservableProperty] private string _exchangeStatus =
        "把界面偏好与图片编辑成果在 Windows / macOS 之间搬运；不含任何密钥、口令或缓存路径。";
    [ObservableProperty] private bool _exchangeBusy;

    public Visibility ExchangeBusyVisibility =>
        ExchangeBusy ? Visibility.Visible : Visibility.Collapsed;

    public bool ExchangeIdle => !ExchangeBusy;

    partial void OnExchangeBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(ExchangeBusyVisibility));
        OnPropertyChanged(nameof(ExchangeIdle));
    }

    /// <summary>导入预览（解析 + 匹配，尚未写库）。</summary>
    public sealed record ExchangePreview(string FilePath, ExchangeDocument Document, ExchangeImportPlan Plan)
    {
        public string Summary
        {
            get
            {
                var app = Document.App;
                var when = app.ExportedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                var parts = new List<string>
                {
                    $"来自 {app.Version} · {app.Platform} · {when}",
                    $"素材：匹配 {Plan.MatchedCount} 条，未匹配 {Plan.UnmatchedCount} 条",
                };
                if (Plan.Ambiguous.Count > 0) parts.Add($"其中 {Plan.Ambiguous.Count} 条同名同大小有歧义（按第一条处理）");
                parts.Add(Plan.HasSettings ? "包含界面设置" : "不含界面设置");
                parts.Add(Plan.HasCollections ? $"包含合集 {Plan.Collections.Count} 个" : "不含合集");
                parts.Add("不含密钥");
                if (Plan.UnmatchedCount > 0 && Plan.Unmatched.Count > 0)
                    parts.Add("未匹配示例：" + string.Join("、", Plan.Unmatched.Take(3)));
                return string.Join("\n", parts);
            }
        }
    }

    /// <summary>导出设置与图片数据到指定路径。</summary>
    public async Task ExportExchangeAsync(string path)
    {
        if (ExchangeBusy) return;
        ExchangeBusy = true;
        ExchangeStatus = "正在导出…";
        try
        {
            var service = new SettingsExchangeService(AppServices.Store);
            var doc = await service.ExportAsync(
                path, AppServices.Settings.Current, ResolveVersion(),
                LibraryViewModel.Shared.SortKey, !LibraryViewModel.Shared.Descending);
            ExchangeStatus = $"已导出 {doc.Assets.Count} 条素材编辑、{doc.Collections.Count} 个合集 → {path}";
            AppEvents.SetStatus("设置与图片数据已导出");
        }
        catch (Exception ex)
        {
            ExchangeStatus = "导出失败：" + ex.Message;
            Log.Warn("[exchange] 导出失败", ex);
        }
        finally
        {
            ExchangeBusy = false;
        }
    }

    /// <summary>解析交换文件并生成导入预览；格式/版本不对直接返回 null 并把原因写进状态。</summary>
    public async Task<ExchangePreview?> PrepareImportAsync(string path)
    {
        if (ExchangeBusy) return null;
        ExchangeBusy = true;
        ExchangeStatus = "正在读取交换文件…";
        try
        {
            var doc = await SettingsExchangeService.LoadAsync(path);
            var service = new SettingsExchangeService(AppServices.Store);
            var plan = await service.BuildImportPlanAsync(doc);
            ExchangeStatus = plan.MatchedCount == 0
                ? "没有匹配的素材（检查文件是否来自同一批素材）"
                : "请选择导入方式";
            return new ExchangePreview(path, doc, plan);
        }
        catch (Exception ex)
        {
            ExchangeStatus = "导入失败：" + ex.Message;
            Log.Warn("[exchange] 读取交换文件失败", ex);
            return null;
        }
        finally
        {
            ExchangeBusy = false;
        }
    }

    /// <summary>按合并策略写库，并应用可跨平台的界面设置。</summary>
    public async Task<ExchangeImportSummary?> ApplyImportAsync(ExchangePreview preview, ExchangeMergeMode mode)
    {
        if (ExchangeBusy) return null;
        ExchangeBusy = true;
        ExchangeStatus = "正在导入…";
        try
        {
            var service = new SettingsExchangeService(AppServices.Store);
            var summary = await service.ApplyAsync(preview.Plan, mode);

            var settingsResult = SettingsExchangeService.ApplySettings(preview.Document, AppServices.Settings.Current);
            if (settingsResult.ThemeApplied && settingsResult.ThemeMode is { } theme)
            {
                try { await AppServices.Design.SetThemeModeAsync(theme); } catch { /* 主题切换失败不影响数据 */ }
                ThemeMode = theme;
            }
            if (settingsResult.DensityApplied) AppEvents.RaiseDensityChanged();
            if (settingsResult.SortKey is { } sortKey)
                LibraryViewModel.Shared.SetSort(sortKey, descending: !settingsResult.SortAscending);

            try { await AppServices.Settings.SaveAsync(); }
            catch (Exception ex) { Log.Warn("[exchange] 设置已应用但写回失败", ex); }
            AppEvents.RaiseLibraryContentChanged();

            var notes = new List<string> { summary.Describe() };
            if (settingsResult.Notes.Count > 0) notes.Add("设置：" + string.Join("、", settingsResult.Notes));
            if (summary.Unmatched > 0) notes.Add($"未匹配 {summary.Unmatched} 条（不会新建素材）");
            if (summary.Messages.Count > 0) notes.Add(string.Join("；", summary.Messages.Take(2)));
            ExchangeStatus = string.Join("\n", notes);
            AppEvents.SetStatus("设置与图片数据已导入");
            return summary;
        }
        catch (Exception ex)
        {
            ExchangeStatus = "导入失败：" + ex.Message;
            Log.Warn("[exchange] 导入失败", ex);
            return null;
        }
        finally
        {
            ExchangeBusy = false;
        }
    }

    public async Task SaveAsync()
    {
        try
        {
            var ai = AppServices.Settings.Current.Ai;
            ai.ProviderId = ProviderId;
            ai.BaseUrl = string.IsNullOrWhiteSpace(BaseUrl) ? "https://api.openai.com/v1" : BaseUrl.Trim();
            ai.VisionModel = string.IsNullOrWhiteSpace(VisionModel) ? "gpt-4o-mini" : VisionModel.Trim();
            ai.TextModel = string.IsNullOrWhiteSpace(TextModel) ? null : TextModel.Trim();
            ai.UseJsonSchema = UseJsonSchema;
            ai.DryRun = DryRun;
            ai.Concurrency = Math.Clamp(Concurrency, 1, 16);
            ai.TimeoutSeconds = Math.Clamp(TimeoutSeconds, 5, 600);
            ai.MaxImageDimension = Math.Clamp(MaxImageDimension, 256, 4096);
            ai.JpegQuality = Math.Clamp(JpegQuality, 30, 100);
            ai.DailyCallLimit = Math.Max(0, DailyCallLimit);
            ai.CustomPrompt = string.IsNullOrWhiteSpace(CustomPrompt) ? null : CustomPrompt;
            ai.ProtectedApiKey = string.IsNullOrWhiteSpace(ApiKey) ? null : AppServices.Settings.ProtectSecret(ApiKey);
            AppServices.Settings.Current.ProtectedMapApiKey =
                string.IsNullOrWhiteSpace(MapApiKey) ? null : AppServices.Settings.ProtectSecret(MapApiKey);

            AppServices.Settings.Current.FfmpegPath = string.IsNullOrWhiteSpace(FfmpegPath) ? null : FfmpegPath.Trim();

            var oldCachePath = AppServices.Settings.Current.CacheDirectory;
            var newCachePath = string.IsNullOrWhiteSpace(CachePath) ? null : CachePath.Trim();
            AppServices.Settings.Current.CacheDirectory = newCachePath;
            AppServices.Settings.Current.ThumbnailCacheMb = Math.Clamp(CacheLimitMb, 64, 65536);
            AppServices.Settings.Current.CacheAutoCleanEnabled = CacheAutoClean;
            AppServices.Settings.Current.CacheMaxAgeDays = Math.Clamp(CacheMaxAgeDays, 0, 3650);
            AppServices.Settings.Current.CacheCleanIntervalHours = Math.Clamp(CacheCleanIntervalHours, 1, 168);

            await AppServices.Settings.SaveAsync();

            // 缓存路径变了：热切换缩略图服务（旧缓存留在旧目录，不会自动删）
            if (!string.Equals(oldCachePath ?? "", newCachePath ?? "", StringComparison.OrdinalIgnoreCase))
            {
                AppServices.ReloadThumbnailCache();
                await RefreshCacheSizeAsync();
            }
            ShowSavedHint();
        }
        catch (Exception ex)
        {
            Log.Warn("保存设置失败", ex);
            AppEvents.SetError($"保存设置失败：{ex.Message}");
        }
    }

    private void ShowSavedHint()
    {
        SavedHintVisibility = Visibility.Visible;
        _hintTimer?.Stop();
        _hintTimer?.Start();
    }

    // 数值/开关类属性改动即时落库
    partial void OnBaseUrlChanged(string value) => ScheduleSave();
    partial void OnVisionModelChanged(string value) => ScheduleSave();
    partial void OnTextModelChanged(string value) => ScheduleSave();
    partial void OnUseJsonSchemaChanged(bool value) => ScheduleSave();
    partial void OnConcurrencyChanged(int value) => ScheduleSave();
    partial void OnTimeoutSecondsChanged(int value) => ScheduleSave();
    partial void OnMaxImageDimensionChanged(int value) => ScheduleSave();
    partial void OnJpegQualityChanged(int value) => ScheduleSave();
    partial void OnDailyCallLimitChanged(int value) => ScheduleSave();
    partial void OnCustomPromptChanged(string value) => ScheduleSave();
    partial void OnFfmpegPathChanged(string value) => ScheduleSave();

    // ==================================================================================
    //  测试连接
    // ==================================================================================
    public async Task TestConnectionAsync()
    {
        if (IsTesting) return;
        IsTesting = true;
        TestButtonText = "连接中…";
        TestStatus = "";
        TestSuccessVisibility = Visibility.Collapsed;
        TestErrorVisibility = Visibility.Collapsed;
        try
        {
            await SaveAsync();
            var settings = AppServices.Settings.Current.Ai;
            if (!settings.HasApiKey)
            {
                ShowTestError("请先填写 API Key（Ollama 本地服务可以随便填一个非空值）。");
                return;
            }

            var result = await AppServices.AiClient.TestConnectionAsync(settings);
            if (result.Success)
            {
                var model = string.IsNullOrWhiteSpace(result.ModelEcho) ? settings.VisionModel : result.ModelEcho!;
                TestStatus = $"连接成功 · 模型 {model} · 延迟 {result.LatencyMs} ms";
                TestSuccessVisibility = Visibility.Visible;
                AppEvents.SetStatus("AI 连接测试成功");
            }
            else
            {
                ShowTestError(DescribeError(result.Message));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("测试 AI 连接失败", ex);
            ShowTestError(DescribeError(ex.Message));
        }
        finally
        {
            IsTesting = false;
            TestButtonText = "测试连接";
        }
    }

    private void ShowTestError(string message)
    {
        TestErrorText = message;
        TestErrorVisibility = Visibility.Visible;
        TestSuccessVisibility = Visibility.Collapsed;
        AppEvents.SetError("AI 连接测试失败");
    }

    /// <summary>把常见的 HTTP / 网络错误翻译成用户能动手修的人话，同时保留原文。</summary>
    private static string DescribeError(string? raw)
    {
        var message = (raw ?? "").Trim();
        var lower = message.ToLowerInvariant();
        string hint;
        if (lower.Contains("401") || lower.Contains("unauthorized") || lower.Contains("invalid api key") || lower.Contains("api-key"))
            hint = "API Key 无效或没有权限（401）。检查 Key 是否完整、是否属于当前 Provider。";
        else if (lower.Contains("403") || lower.Contains("forbidden"))
            hint = "访问被拒绝（403）。检查 Azure 的 deployment 名、网关白名单或账号权限。";
        else if (lower.Contains("404") || lower.Contains("not found") || lower.Contains("model_not_found"))
            hint = "地址或模型不存在（404）。检查 BaseUrl 是否带 /v1、模型名是否拼写正确。";
        else if (lower.Contains("429") || lower.Contains("rate limit") || lower.Contains("quota"))
            hint = "被限流或额度用尽（429）。稍后重试，或检查账号额度 / 每日上限。";
        else if (lower.Contains("timeout") || lower.Contains("timed out") || lower.Contains("taskcanceled") || lower.Contains("取消"))
            hint = "连接超时。检查网络、代理，或把超时时间调长。";
        else if (lower.Contains("connect") || lower.Contains("refused") || lower.Contains("dns") || lower.Contains("socket") || lower.Contains("no such host"))
            hint = "无法连接到服务器。检查 BaseUrl 主机/端口是否可达（本地服务请确认已启动）。";
        else if (lower.Contains("500") || lower.Contains("502") || lower.Contains("503"))
            hint = "服务端错误（5xx）。稍后重试或检查网关日志。";
        else
            hint = "连接失败。请核对 Provider、BaseUrl、API Key 与模型名。";

        return string.IsNullOrWhiteSpace(message) ? hint : $"{hint}\n\n原始错误：{message}";
    }

    // ==================================================================================
    //  媒体库
    // ==================================================================================
    // ==================================================================================
    //  照片 / 视频分库
    // ==================================================================================
    // ------------------------------------------------------------------
    //  拖拽到外部软件时包含哪些文件
    // ------------------------------------------------------------------
    [ObservableProperty] private string _dragFileMode = "all";

    public void LoadDragFileMode()
    {
        DragFileMode = string.IsNullOrWhiteSpace(AppServices.Settings.Current.DragFileMode)
            ? "all"
            : AppServices.Settings.Current.DragFileMode;
    }

    partial void OnDragFileModeChanged(string value)
    {
        try
        {
            AppServices.Settings.Current.DragFileMode = value;
            _ = AppServices.Settings.SaveAsync();
        }
        catch (Exception ex) { Log.Warn("保存拖拽模式失败", ex); }
    }

    [ObservableProperty] private bool _splitMediaKindLibraries;

    [ObservableProperty] private string _splitLibraryStatus = "";

    public void LoadSplitLibrarySetting()
    {
        SplitMediaKindLibraries = AppServices.Settings.Current.SplitMediaKindLibraries;
        SplitLibraryStatus = SplitMediaKindLibraries
            ? "已开启：侧边栏显示「照片库」和「视频库」两个入口；导卡时按文件类型自动分到对应库。"
            : "已关闭：侧边栏只有一个「素材库」，照片和视频放在一起。";
    }

    partial void OnSplitMediaKindLibrariesChanged(bool value)
    {
        try
        {
            AppServices.Settings.Current.SplitMediaKindLibraries = value;
            _ = AppServices.Settings.SaveAsync();
            SplitLibraryStatus = value
                ? "已开启：侧边栏显示「照片库」和「视频库」两个入口；导卡时按文件类型自动分到对应库。"
                : "已关闭：侧边栏只有一个「素材库」，照片和视频放在一起。";
            StjMediaViewer.App.Views.ShellPage.Current?.RefreshLibraryNavMode();
            AppEvents.SetStatus(value ? "照片 / 视频已分成两个库" : "已合并为一个素材库");
        }
        catch (Exception ex)
        {
            Log.Warn("保存分库设置失败", ex);
        }
    }

    // ==================================================================================
    //  设备名称（自定义设备名）
    // ==================================================================================
    public ObservableCollection<DeviceAliasRow> DeviceAliases { get; } = new();

    [ObservableProperty] private string _deviceAliasStatus = "";
    [ObservableProperty] private Visibility _deviceAliasEmptyVisibility = Visibility.Collapsed;

    /// <summary>读出全库设备（按素材量降序），并带上已保存的自定义名称。</summary>
    public async Task LoadDeviceAliasesAsync()
    {
        try
        {
            var facets = await AppServices.Store.GetFacetsAsync(new Core.Models.AssetQuery());
            var aliases = AppServices.Settings.Current.DeviceAliases;

            DeviceAliases.Clear();
            foreach (var (deviceKey, count) in facets.ByDevice.OrderByDescending(kv => kv.Value))
            {
                var alias = aliases is not null && aliases.TryGetValue(deviceKey, out var saved) ? saved : "";
                DeviceAliases.Add(new DeviceAliasRow(deviceKey, count, alias ?? ""));
            }
            DeviceAliasEmptyVisibility = DeviceAliases.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Warn("加载设备名称失败", ex);
            DeviceAliasStatus = $"加载失败：{ex.Message}";
        }
    }

    /// <summary>保存自定义设备名：空值 / 与原名相同 = 删除别名。</summary>
    public async Task SaveDeviceAliasesAsync()
    {
        try
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in DeviceAliases)
            {
                var alias = (row.Alias ?? "").Trim();
                if (alias.Length == 0 || string.Equals(alias, row.Key, StringComparison.OrdinalIgnoreCase)) continue;
                map[row.Key] = alias;
            }

            var settings = AppServices.Settings.Current;
            settings.DeviceAliases = map;
            await AppServices.Settings.SaveAsync();

            // 界面立即刷新（筛选面板 / 卡片 / 检视面板都用新名字）
            LibraryViewModel.Shared.RequestRefresh();
            DeviceAliasStatus = map.Count == 0 ? "已清空自定义名称" : $"已保存 {map.Count} 个设备名称";
            AppEvents.SetStatus(DeviceAliasStatus);
        }
        catch (Exception ex)
        {
            Log.Warn("保存设备名称失败", ex);
            DeviceAliasStatus = $"保存失败：{ex.Message}";
            AppEvents.SetError(DeviceAliasStatus);
        }
    }

    // ==================================================================================
    //  设备 ↔ LUT 绑定（Log 监视）
    // ==================================================================================
    public ObservableCollection<DeviceLutRow> DeviceLutRows { get; } = new();

    [ObservableProperty] private string _deviceLutStatus = "";
    [ObservableProperty] private Visibility _deviceLutEmptyVisibility = Visibility.Collapsed;

    /// <summary>LUT 下拉选项（第一条 = 不自动套用）；设备行共用同一份。</summary>
    public ObservableCollection<LutOption> DeviceLutOptions { get; } = new();

    public async Task LoadDeviceLutBindingsAsync()
    {
        try
        {
            DeviceLutOptions.Clear();
            DeviceLutOptions.Add(new LutOption("", "不自动套用"));
            foreach (var entry in await AppServices.Luts.ListAsync())
                DeviceLutOptions.Add(new LutOption(entry.Id, entry.Name));

            var facets = await AppServices.Store.GetFacetsAsync(new Core.Models.AssetQuery());
            var bindings = AppServices.Settings.Current.DeviceLutBindings ?? new List<Core.Models.DeviceLutBinding>();
            var map = bindings
                .Where(b => !string.IsNullOrWhiteSpace(b.DeviceKey))
                .GroupBy(b => b.DeviceKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            DeviceLutRows.Clear();
            foreach (var (deviceKey, count) in facets.ByDevice.OrderByDescending(kv => kv.Value))
            {
                var lutId = map.TryGetValue(deviceKey, out var binding) ? (binding.LutId ?? "") : "";
                DeviceLutRows.Add(new DeviceLutRow(deviceKey, count, lutId, DeviceLutOptions));
            }
            DeviceLutEmptyVisibility = DeviceLutRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DeviceLutStatus = DeviceLutRows.Count == 0
                ? ""
                : "只有「设备命中绑定 + 素材标记为 Log」才会自动套 LUT；没绑定的设备一律不套。";
        }
        catch (Exception ex)
        {
            Log.Warn("加载设备 LUT 绑定失败", ex);
            DeviceLutStatus = $"加载失败：{ex.Message}";
        }
    }

    /// <summary>把 Sony 设备的 LUT 自动填成内置 S-Log3 → Rec.709（只填，不立即保存）。</summary>
    public void SuggestSonyLuts()
    {
        int filled = 0;
        foreach (var row in DeviceLutRows)
        {
            if (!string.IsNullOrWhiteSpace(row.SelectedLutId)) continue;
            var suggestion = Core.Color.DeviceLutRules.SuggestBuiltInLutId(row.Key);
            if (string.IsNullOrWhiteSpace(suggestion)) continue;
            if (DeviceLutOptions.All(o => o.Id != suggestion)) continue;
            row.SelectedLutId = suggestion;
            filled++;
        }
        DeviceLutStatus = filled == 0
            ? "没有可自动推荐的设备（非 Sony 设备需要先导入官方 .cube，再在下拉里选）。"
            : $"已为 {filled} 台 Sony 设备预填内置 S-Log3 → Rec.709，点「保存绑定」生效。";
    }

    public async Task SaveDeviceLutBindingsAsync()
    {
        try
        {
            var settings = AppServices.Settings.Current;
            settings.DeviceLutBindings = DeviceLutRows
                .Where(r => !string.IsNullOrWhiteSpace(r.Key) && !string.IsNullOrWhiteSpace(r.SelectedLutId))
                .Select(r => new Core.Models.DeviceLutBinding
                {
                    DeviceKey = r.Key,
                    LutId = r.SelectedLutId,
                    Enabled = true,
                })
                .ToList();
            await AppServices.Settings.SaveAsync();

            // LUT 变了：缩略图缓存按 lutKey 分文件，直接清内存图并刷新即可
            AppServices.Thumbs.Clear();
            LibraryViewModel.Shared.RequestRefresh();
            DeviceLutStatus = settings.DeviceLutBindings.Count == 0
                ? "已清空所有绑定：Log 素材不再自动套 LUT"
                : $"已保存 {settings.DeviceLutBindings.Count} 条设备 LUT 绑定";
            AppEvents.SetStatus(DeviceLutStatus);
        }
        catch (Exception ex)
        {
            Log.Warn("保存设备 LUT 绑定失败", ex);
            DeviceLutStatus = $"保存失败：{ex.Message}";
            AppEvents.SetError(DeviceLutStatus);
        }
    }

    public void ResetDeviceLutBindings()
    {
        foreach (var row in DeviceLutRows) row.SelectedLutId = "";
        DeviceLutStatus = "已清空下拉选择（点「保存绑定」生效）";
    }

    public void ResetDeviceAliases()
    {
        foreach (var row in DeviceAliases) row.Alias = "";
        DeviceAliasStatus = "已清空，点「保存名称」生效";
    }

    public async Task RefreshLibrariesAsync()
    {
        try
        {
            var roots = await AppServices.Library.GetLibrariesAsync();
            Libraries.Clear();
            long totalBytes = 0;
            int totalCount = 0;
            foreach (var root in roots)
            {
                var item = new LibraryItemViewModel(root)
                {
                    LastScanText = root.LastScanAt is null ? "从未扫描" : $"上次扫描 {Formatting.DateTime(root.LastScanAt)}",
                };

                try
                {
                    var paths = await AppServices.Store.ListAllPathsAsync(root.Id);
                    item.AssetCount = paths.Count;
                    item.SizeText = Formatting.FileSize(paths.Sum(p => p.SizeBytes));
                    totalBytes += paths.Sum(p => p.SizeBytes);
                    totalCount += paths.Count;
                }
                catch (Exception ex)
                {
                    Log.Warn($"统计媒体库 {root.Path} 失败", ex);
                }

                item.CountText = $"{item.AssetCount} 个素材 · {item.SizeText}";
                Libraries.Add(item);
            }

            LibrarySummary = Libraries.Count == 0
                ? "还没有添加媒体库"
                : $"{Libraries.Count} 个媒体库 · {totalCount} 个素材 · {Formatting.FileSize(totalBytes)}";
            LibraryEmptyVisibility = Libraries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Warn("读取媒体库列表失败", ex);
            AppEvents.SetError($"读取媒体库失败：{ex.Message}");
        }
    }

    public async Task AddLibraryAsync(string folderPath)
    {
        IsLibraryBusy = true;
        LibraryBusyText = $"正在添加并扫描 {folderPath} …";
        try
        {
            AppEvents.ReportScan(new ScanStatus { IsActive = true, IsIndeterminate = true, Text = $"正在扫描 {folderPath} …" });
            var root = await AppServices.Library.AddLibraryAsync(folderPath);
            var progress = new Progress<ScanProgress>(p => AppEvents.ReportScan(new ScanStatus
            {
                IsActive = true,
                IsIndeterminate = p.Total <= 0,
                Percent = p.Percent,
                Text = $"{p.Phase} · {p.Processed}/{p.Total} · {Path.GetFileName(p.CurrentPath ?? "")}",
            }));

            var result = await AppServices.Library.ScanLibraryAsync(root, AppServices.NewScanOptions(), progress);
            AppEvents.ReportScan(new ScanStatus
            {
                IsActive = false,
                Text = $"扫描完成：发现 {result.MediaFound} 个媒体文件（新增 {result.Added}）",
            });
            AppEvents.RaiseLibraryContentChanged();
            await RefreshLibrariesAsync();
            await RefreshToolStatusAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("添加媒体库失败", ex);
            AppEvents.ReportScan(new ScanStatus { IsActive = false });
            AppEvents.SetError($"添加媒体库失败：{ex.Message}");
        }
        finally
        {
            IsLibraryBusy = false;
            LibraryBusyText = "";
        }
    }

    public async Task RemoveLibraryAsync(LibraryItemViewModel item)
    {
        var ok = await AppServices.Dialogs.ConfirmAsync(
            "移除媒体库",
            $"从列表中移除「{item.Name}」？\n\n只移除索引条目，磁盘上的文件不会被删除。",
            "移除", "取消");
        if (!ok) return;

        try
        {
            await AppServices.Library.RemoveLibraryAsync(item.Id);
            AppEvents.RaiseLibraryContentChanged();
            await RefreshLibrariesAsync();
            AppEvents.SetStatus($"已移除媒体库 {item.Name}");
        }
        catch (Exception ex)
        {
            Log.Warn("移除媒体库失败", ex);
            AppEvents.SetError($"移除媒体库失败：{ex.Message}");
        }
    }

    public async Task RescanAsync(LibraryItemViewModel item)
    {
        IsLibraryBusy = true;
        LibraryBusyText = $"正在重新扫描 {item.Name} …";
        try
        {
            AppEvents.ReportScan(new ScanStatus { IsActive = true, IsIndeterminate = true, Text = $"正在重新扫描 {item.Name} …" });
            var progress = new Progress<ScanProgress>(p => AppEvents.ReportScan(new ScanStatus
            {
                IsActive = true,
                IsIndeterminate = p.Total <= 0,
                Percent = p.Percent,
                Text = $"{p.Phase} · {p.Processed}/{p.Total}",
            }));
            var result = await AppServices.Library.ScanLibraryAsync(item.Root, AppServices.NewScanOptions(), progress);
            AppEvents.ReportScan(new ScanStatus { IsActive = false, Text = $"重新扫描完成：{result.MediaFound} 个媒体文件" });
            AppEvents.RaiseLibraryContentChanged();
            await RefreshLibrariesAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("重新扫描失败", ex);
            AppEvents.ReportScan(new ScanStatus { IsActive = false });
            AppEvents.SetError($"重新扫描失败：{ex.Message}");
        }
        finally
        {
            IsLibraryBusy = false;
            LibraryBusyText = "";
        }
    }

    /// <summary>媒体库目录被删/移动后重新定位：按相对路径修复已有素材，缩略图会自动重生成。</summary>
    public async Task RelocateLibraryAsync(LibraryItemViewModel item, string newFolderPath)
    {
        try
        {
            var result = await AppServices.Library.RelocateLibraryAsync(item.Id, newFolderPath);
            await RefreshLibrariesAsync();
            AppEvents.SetStatus(result.Missing > 0
                ? $"已重新定位到 {result.NewPath}：修复 {result.Updated} 条，{result.Missing} 条在新目录里找不到（可用「清理失效记录」移除）"
                : $"已重新定位到 {result.NewPath}：修复 {result.Updated} 条，缩略图会随浏览自动重新生成");
        }
        catch (Exception ex)
        {
            Log.Warn("重新定位媒体库失败", ex);
            AppEvents.SetError($"重新定位失败：{ex.Message}");
        }
    }

    public async Task PurgeMissingAsync(LibraryItemViewModel item)
    {
        try
        {
            var removed = await AppServices.Library.PurgeMissingAsync(item.Id);
            await RefreshLibrariesAsync();
            AppEvents.SetStatus($"已清理 {removed} 条失效记录");
        }
        catch (Exception ex)
        {
            Log.Warn("清理失效记录失败", ex);
            AppEvents.SetError($"清理失败：{ex.Message}");
        }
    }

    // ==================================================================================
    //  工具链 / 缓存
    // ==================================================================================
    public async Task RefreshToolStatusAsync()
    {
        try
        {
            var ffmpeg = AppServices.Ffmpeg;
            var available = ffmpeg?.IsAvailable == true;
            FfmpegStatus = available
                ? $"已就绪：{ffmpeg!.FfmpegPath}"
                : "未找到 ffmpeg（视频抽帧会回落到系统缩略图）。把 ffmpeg.exe 放到 tools/ffmpeg/bin/ 或在上方填写路径。";
            FfmpegOkVisibility = available ? Visibility.Visible : Visibility.Collapsed;
            FfmpegMissingVisibility = available ? Visibility.Collapsed : Visibility.Visible;
            if (available && string.IsNullOrWhiteSpace(FfmpegPath)) FfmpegPath = ffmpeg!.FfmpegPath ?? "";
        }
        catch (Exception ex)
        {
            Log.Warn("读取 ffmpeg 状态失败", ex);
        }

        try
        {
            var geocoder = AppServices.Geocoder;
            var ready = geocoder?.IsReady == true;
            var cityCount = -1;
            if (geocoder is StjMediaViewer.Core.Geo.OfflineGeocoder offline) cityCount = offline.CityCount;
            GeocoderStatus = cityCount > 0
                ? $"已加载 {cityCount:N0} 个城市（离线反向地理编码）"
                : ready
                    ? "城市库已就绪"
                    : "城市库尚未加载（首次反查 GPS 时会自动加载）";
            GeocoderOkVisibility = ready ? Visibility.Visible : Visibility.Collapsed;
            GeocoderMissingVisibility = ready ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log.Warn("读取城市库状态失败", ex);
        }

        await RefreshCacheSizeAsync();
    }

    public async Task RefreshCacheSizeAsync()
    {
        try
        {
            var bytes = await AppServices.Thumbnails.GetCacheSizeBytesAsync();
            CacheText = bytes > 0
                ? $"缩略图缓存 {Formatting.FileSize(bytes)}（{AppServices.ThumbnailCacheDirectory}）"
                : "缩略图缓存为空";
        }
        catch (Exception ex)
        {
            Log.Warn("读取缓存大小失败", ex);
            CacheText = "缓存大小未知";
        }
    }

    // ---------------------------------------------------------------- 缩略图预热

    /// <summary>开始/停止后台全库预热。</summary>
    public void ToggleWarmup()
    {
        var warmup = AppServices.Warmup;
        if (warmup.IsRunning)
        {
            warmup.Cancel();
            WarmupRunning = false;
            WarmupText = $"缩略图预热：已停止（{warmup.Done}/{Math.Max(warmup.Total, warmup.Done)}）";
            WarmupButtonText = "继续预热";
            WarmupProgressVisibility = Visibility.Collapsed;
            return;
        }

        var dispatcher = App.MainWindow?.DispatcherQueue;
        warmup.ProgressChanged -= OnWarmupProgress;
        warmup.ProgressChanged += OnWarmupProgress;
        warmup.Finished -= OnWarmupFinished;
        warmup.Finished += OnWarmupFinished;

        if (!warmup.Start()) return;
        WarmupRunning = true;
        WarmupButtonText = "停止预热";
        WarmupProgressVisibility = Visibility.Visible;
        WarmupProgress = 0;
        WarmupText = "缩略图预热：准备中…";
        AppEvents.SetStatus("已开始后台预热缩略图（低优先级，不抢前台）");
    }

    private void OnWarmupProgress(object? sender, EventArgs e)
    {
        var warmup = AppServices.Warmup;
        var total = Math.Max(warmup.Total, 1);
        var done = warmup.Done;
        var failed = warmup.Failed;

        var dispatcher = App.MainWindow?.DispatcherQueue;
        void Apply()
        {
            WarmupProgress = Math.Clamp(done * 100.0 / total, 0, 100);
            WarmupText = $"缩略图预热：{done}/{warmup.Total}" + (failed > 0 ? $"（失败 {failed}）" : "");
        }

        if (dispatcher is null) Apply();
        else dispatcher.TryEnqueue(Apply);
    }

    private void OnWarmupFinished(object? sender, EventArgs e)
    {
        var warmup = AppServices.Warmup;
        var dispatcher = App.MainWindow?.DispatcherQueue;
        void Apply()
        {
            WarmupRunning = false;
            WarmupButtonText = "后台预热整个库";
            WarmupProgressVisibility = Visibility.Collapsed;
            WarmupText = $"缩略图预热：完成 {warmup.Done}/{warmup.Total}" + (warmup.Failed > 0 ? $"（失败 {warmup.Failed}）" : "");
            AppEvents.SetStatus($"缩略图预热完成：{warmup.Done} 张已就绪");
        }
        if (dispatcher is null) Apply();
        else dispatcher.TryEnqueue(Apply);
    }

    /// <summary>立即按当前规则清理一次缓存（设置页按钮）。</summary>

    // ==================================================================================
    //  地图与定位
    // ==================================================================================
    /// <summary>地图 Web 服务 key 明文，只在内存；落盘走 ProtectSecret</summary>
    public string MapApiKey { get; private set; } = "";

    [ObservableProperty] private string _mapApiKeyStatusText = "尚未配置地图 Web 服务 key（高德 Web 服务 key）";

    public void SetMapApiKey(string? key)
    {
        MapApiKey = key ?? "";
        MapApiKeyStatusText = string.IsNullOrWhiteSpace(MapApiKey)
            ? "尚未配置地图 Web 服务 key（高德 Web 服务 key）"
            : "已配置（DPAPI 加密保存）";
        AppServices.Settings.Current.ProtectedMapApiKey =
            string.IsNullOrWhiteSpace(MapApiKey) ? null : AppServices.Settings.ProtectSecret(MapApiKey);
    }

    [ObservableProperty] private bool _backfillRunning;
    [ObservableProperty] private string _geoInfDelButtonText = "清理地图数据";
    [ObservableProperty] private string _backfillButtonText = "立即补齐地图位置";
    [ObservableProperty] private string _backfillText = "还没有补齐过";
    [ObservableProperty] private double _backfillProgress;
    [ObservableProperty] private Visibility _backfillProgressVisibility = Visibility.Collapsed;

    private CancellationTokenSource? _backfillCts;
    private int _backfillRunId;

    /// <summary>开始或取消地图位置回填</summary>
    private bool _amapPlaceBusy;

    /// <summary>用高德逆地理编码把「坐标 → 国家/省份/城市」批量补全（按 100m 网格缓存去重）。</summary>
    public async Task AmapPlaceFillAsync()
    {
        if (_amapPlaceBusy) return;
        var key = AppServices.Settings.UnprotectSecret(AppServices.Settings.Current.ProtectedMapApiKey);
        if (string.IsNullOrWhiteSpace(key))
        {
            AppEvents.SetError("先在设置里填入高德 Web 服务 key");
            return;
        }

        _amapPlaceBusy = true;
        try
        {
            AppEvents.SetStatus("正在读取带经纬度的素材…");
            var assets = await AppServices.Store.QueryAsync(new AssetQuery { Limit = 0 });
            var targets = assets.Where(a => a.Latitude is not null && a.Longitude is not null).ToList();
            if (targets.Count == 0)
            {
                AppEvents.SetStatus("没有带经纬度的素材（先在 XMP/照片里写入坐标）");
                return;
            }

            var groups = targets
                .GroupBy(a => Math.Round(a.Latitude!.Value, 3).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "," +
                              Math.Round(a.Longitude!.Value, 3).ToString("F3", System.Globalization.CultureInfo.InvariantCulture))
                .ToList();

            using var geo = new StjMediaViewer.Core.Geo.AmapReverseGeocode(key);
            int done = 0, updated = 0;
            foreach (var group in groups)
            {
                var first = group.First();
                var place = await geo.ReverseAsync(first.Latitude!.Value, first.Longitude!.Value);
                done++;
                if (place is not null)
                {
                    var patch = new BatchEditPatch
                    {
                        Country = string.IsNullOrWhiteSpace(place.Country) ? null : place.Country,
                        Province = string.IsNullOrWhiteSpace(place.Province) ? null : place.Province,
                        City = string.IsNullOrWhiteSpace(place.City) ? null : place.City,
                    };
                    if (patch.HasChanges)
                        updated += await AppServices.Store.ApplyBatchEditAsync(group.Select(a => a.Id).ToList(), patch);
                }
                AppEvents.SetStatus($"高德反查补全中… {done}/{groups.Count} 组，已更新 {updated} 条");
            }

            AppEvents.SetStatus($"高德反查完成：{updated} 条素材已补全 国家/省份/城市");
            AppEvents.RaiseLibraryContentChanged();
        }
        catch (Exception ex)
        {
            Log.Warn("高德反查补全失败", ex);
            AppEvents.SetError("高德反查失败：" + ex.Message);
        }
        finally { _amapPlaceBusy = false; }
    }

    // ---------------- 软件更新 ----------------
    public IReadOnlyList<string> UpdateSources { get; } = new[] { "GitHub", "GitCode" };
    public string UpdateCurrentVersionText => "当前版本 v" + Services.UpdateService.CurrentVersionText;

    [ObservableProperty] private int _updateSourceIndex;
    [ObservableProperty] private string _updateStatusText = "未检查";
    [ObservableProperty] private double _updateProgress;
    [ObservableProperty] private bool _updateBusy;
    private Services.ReleaseInfo? _pendingRelease;

    public async Task CheckUpdateAsync()
    {
        if (UpdateBusy) return;
        UpdateBusy = true;
        UpdateStatusText = "正在检查更新…";
        try
        {
            var release = await Services.UpdateService.CheckAsync(UpdateSourceIndex == 1);
            if (release is null)
            {
                UpdateStatusText = "没有找到发行版";
                return;
            }
            _pendingRelease = release;
            if (Services.UpdateService.CompareTags(release.Tag, "v" + Services.UpdateService.CurrentVersionText) <= 0)
            {
                UpdateStatusText = $"已是最新版本（{release.Tag}）";
                AppEvents.SetStatus("当前已是最新版本");
            }
            else
            {
                UpdateStatusText = $"发现新版本 {release.Tag}（{release.Source}）";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText = "检查失败：" + ex.Message;
        }
        finally { UpdateBusy = false; }
    }

    public async Task DownloadAndInstallUpdateAsync()
    {
        if (UpdateBusy) return;
        if (_pendingRelease is null)
        {
            await CheckUpdateAsync();
            if (_pendingRelease is null) return;
        }
        if (Services.UpdateService.CompareTags(_pendingRelease.Tag, "v" + Services.UpdateService.CurrentVersionText) <= 0)
        {
            AppEvents.SetStatus("当前已是最新版本");
            return;
        }
        UpdateBusy = true;
        UpdateProgress = 0;
        UpdateStatusText = "正在下载安装包…";
        var progress = new Progress<(long received, long total)>(x =>
        {
            UpdateProgress = x.total > 0 ? Math.Clamp(x.received * 100.0 / x.total, 0, 100) : 0;
            UpdateStatusText = $"下载安装包 {Formatting.FileSize(x.received)}" + (x.total > 0 ? $" / {Formatting.FileSize(x.total)}" : "");
        });
        try
        {
            var path = await Services.UpdateService.DownloadInstallerAsync(_pendingRelease, progress);
            UpdateStatusText = "下载完成，正在启动安装…";
            Services.UpdateService.LaunchInstaller(path);
            AppEvents.SetStatus("安装程序已启动，本程序即将退出");
            Microsoft.UI.Xaml.Application.Current.Exit();
        }
        catch (Exception ex)
        {
            UpdateStatusText = "更新失败：" + ex.Message;
            AppEvents.SetError("更新失败：" + ex.Message);
        }
        finally { UpdateBusy = false; }
    }

    // ---------------- 画面搜索模型（本地 CLIP） ----------------
    public IReadOnlyList<string> VisualSearchMirrors { get; } =
        Services.VisualSearchModelService.Mirrors.Select(m => m.Name).ToList();

    [ObservableProperty] private int _selectedVisualSearchMirrorIndex;
    [ObservableProperty] private string _visualSearchStatusText = Services.VisualSearchModelService.StatusText();
    [ObservableProperty] private double _visualSearchProgress;
    [ObservableProperty] private bool _visualSearchBusy;

    public async Task DownloadVisualSearchModelAsync()
    {
        if (VisualSearchBusy) return;
        var index = Math.Clamp(SelectedVisualSearchMirrorIndex, 0, Services.VisualSearchModelService.Mirrors.Length - 1);
        var mirror = Services.VisualSearchModelService.Mirrors[index];
        VisualSearchBusy = true;
        VisualSearchProgress = 0;
        VisualSearchStatusText = $"正在从 {mirror.Name} 下载…";
        AppEvents.SetStatus($"开始下载画面搜索模型（{mirror.Name}）");
        var progress = new Progress<(long received, long total, string file)>(p =>
        {
            VisualSearchProgress = p.total > 0 ? Math.Clamp(p.received * 100.0 / p.total, 0, 100) : 0;
            VisualSearchStatusText = p.total > 0
                ? $"下载中 {VisualSearchProgress:0}% · {Formatting.FileSize(p.received)} / {Formatting.FileSize(p.total)} · {p.file}"
                : $"下载 {p.file} · {Formatting.FileSize(p.received)}";
        });
        try
        {
            await Services.VisualSearchModelService.DownloadAsync(mirror, progress);
            VisualSearchStatusText = Services.VisualSearchModelService.StatusText();
            VisualSearchProgress = 100;
            if (Services.VisualSearchModelService.IsReady)
            {
                AppEvents.SetStatus("画面搜索模型下载完成");
            }
            else
            {
                VisualSearchStatusText = "未完成，缺少：" + string.Join("、", Services.VisualSearchModelService.MissingFiles.Select(Path.GetFileName));
                AppEvents.SetError("画面搜索模型不完整，可重试或换镜像");
            }
        }
        catch (OperationCanceledException)
        {
            VisualSearchStatusText = "已取消";
        }
        catch (Exception ex)
        {
            VisualSearchStatusText = "下载失败：" + ex.Message;
            AppEvents.SetError("画面搜索模型下载失败：" + ex.Message);
        }
        finally
        {
            VisualSearchBusy = false;
            VisualSearchProgress = Services.VisualSearchModelService.IsReady ? 100 : 0;
        }
    }

    public Task VerifyVisualSearchModelAsync()
    {
        VisualSearchStatusText = Services.VisualSearchModelService.StatusText();
        AppEvents.SetStatus(Services.VisualSearchModelService.IsReady ? "画面搜索模型已就绪" : "画面搜索模型" + VisualSearchStatusText);
        return Task.CompletedTask;
    }

    public async Task DeleteVisualSearchModelAsync()
    {
        await Services.VisualSearchModelService.DeleteAsync();
        VisualSearchStatusText = Services.VisualSearchModelService.StatusText();
        VisualSearchProgress = 0;
        AppEvents.SetStatus("已删除画面搜索模型");
    }

    public void OpenVisualSearchModelFolder() => Services.VisualSearchModelService.OpenFolder();

    public async Task ToggleBackfillAsync()
    {
        if (BackfillRunning)
        {
            _backfillCts?.Cancel();
            BackfillText = "正在停止…";
            return;
        }

        if (!AppServices.Settings.Current.HasMapApiKey)
        {
            BackfillText = "还没填地图 Web 服务 key，先把上面的 key 填上";
            AppEvents.SetStatus("地图位置补齐：未配置地图 Web 服务 key，先到「地图与定位」里填写并保存");
            Log.Warn("[geo] backfill 跳过：未配置地图 Web 服务 key");
            return;
        }

        _backfillCts = new CancellationTokenSource();
        var runId = ++_backfillRunId;
        var ct = _backfillCts.Token;
        BackfillRunning = true;
        BackfillButtonText = "停止补齐";
        BackfillProgressVisibility = Visibility.Visible;
        BackfillProgress = 0;
        BackfillText = "正在读取有位置信息的素材…";

        try
        {
            var targets = await LoadGeoTargetsAsync(ct);
            Log.Info($"[geo] backfill 开始：待补齐素材 {targets.Count} 张");
            if (targets.Count == 0)
            {
                BackfillText = "没有带定位信息的素材，先添加媒体库并扫描";
                AppEvents.SetStatus("地图位置补齐：库里没有带 GPS 的素材");
                return;
            }
            BackfillText = $"共 {targets.Count} 张待补齐，正在获取地标…";
            AppEvents.SetStatus($"开始补齐地图位置：{targets.Count} 张");
            using var store = new GeoStore(AppServices.LibraryDatabasePath);
            await store.InitializeAsync(ct);

            using var transport = AmapAroundSearch.FromSettings(AppServices.Settings);
            var poiHub = new POIHub(store, transport);
            var backfill = new GeoBackfill(store, poiHub, AppServices.Geocoder);

            var progress = new Progress<double>(ratio =>
            {
                var dispatcher = App.MainWindow?.DispatcherQueue;
                void Apply()
                {
                    if (runId != _backfillRunId) return;
                    BackfillProgress = Math.Clamp(ratio * 100, 0, 100);
                    BackfillText = $"已补齐 {BackfillProgress:0}%";
                }
                if (dispatcher is null) Apply(); else dispatcher.TryEnqueue(Apply);
            });
            GeoBackfillReport report = await backfill.RunAsync(targets, progress, ct);
            BackfillText = $"已完成位置信息补齐，共 {report.Total} 张，" +
                $"其中 {report.HaveLandmark} 张有精确定位信息，" +
                $"{report.WithoutLandmark} 张定位到商圈/社区，" +
                $"{report.Failed} 张获取失败";
            AppServices.Settings.Current.LastGeoBackfillReport = BackfillText;
            AppEvents.SetStatus($"地图位置补齐完成：共 {report.HaveLandmark} 张有精确定位");
        }
        catch (OperationCanceledException)
        {
            BackfillText = $"已取消（{BackfillProgress:0}%）";
        }
        catch (Exception ex)
        {
            Log.Warn("地图位置回填失败", ex);
            BackfillText = "补齐失败：" + ex.Message;
        }
        finally
        {
            _backfillRunId++;
            BackfillRunning = false;
            BackfillButtonText = "立即补齐地图位置";
            BackfillProgressVisibility = Visibility.Collapsed;
        }
    }

    public async Task DeleteAllGeoListAsync()
    {
        try
        {
            using var store = new GeoStore(AppServices.LibraryDatabasePath);
            await store.InitializeAsync();
            BackfillText = "正在删除所有缓存的地理位置信息...";
            await store.DeleteAllGeoList();
            BackfillText = "地理位置信息清空成功";
        }
        catch (Exception ex)
        {
            BackfillText = "地理位置信息清空失败";
            Log.Warn("地理位置删除失败", ex);
        }
    }

    private static async Task<List<GeoAssetPoint>> LoadGeoTargetsAsync(CancellationToken ct)
    {
        var points = new List<GeoAssetPoint>();
        const int roundLimit = 1145;
        int offset = 0;
        while (true)
        {
            var round = await AppServices.Store.QueryAsync(
                new AssetQuery { HasGps = true, CollapseGroups = true, Limit = roundLimit, Offset = offset }, ct);
            if (round.Count == 0) break;
            foreach (var asset in round)
            {
                if (asset.Latitude is not { } latitude || asset.Longitude is not { } longitude) continue;
                points.Add(new GeoAssetPoint(asset.Id, latitude, longitude));
            }
            offset += roundLimit;
            if (round.Count < roundLimit) break;
        }
        return points;
    }

    public async Task CleanCacheNowAsync()
    {
        try
        {
            CacheCleanStatus = "正在清理…";
            var result = await AppServices.CacheMaintenance.RunNowAsync();
            CacheCleanStatus = $"上次清理：{DateTimeOffset.Now:HH:mm} · {result.Summary}";
            await RefreshCacheSizeAsync();
            AppEvents.SetStatus("缓存清理完成：" + result.Summary);
        }
        catch (Exception ex)
        {
            CacheCleanStatus = "清理失败：" + ex.Message;
            Log.Warn("立即清理缓存失败", ex);
        }
    }

    public void ResetCachePath() => CachePath = "";

    public async Task ClearCacheAsync()
    {
        if (IsClearingCache) return;
        IsClearingCache = true;
        try
        {
            await AppServices.Thumbnails.ClearCacheAsync();
            AppServices.Thumbs.Clear();
            await RefreshCacheSizeAsync();
            AppEvents.SetStatus("缩略图缓存已清空");
        }
        catch (Exception ex)
        {
            Log.Warn("清空缓存失败", ex);
            AppEvents.SetError($"清空缓存失败：{ex.Message}");
        }
        finally
        {
            IsClearingCache = false;
        }
    }

    public async Task ReloadFfmpegAsync()
    {
        try
        {
            await SaveAsync();
            AppServices.ReinitializeTools();
            await RefreshToolStatusAsync();
            AppEvents.SetStatus(AppServices.Ffmpeg.IsAvailable ? "已找到 ffmpeg" : "仍未找到 ffmpeg");
        }
        catch (Exception ex)
        {
            Log.Warn("重新探测 ffmpeg 失败", ex);
        }
    }
}

/// <summary>设置里的一个设备（可改名）。</summary>
public sealed partial class DeviceAliasRow : ObservableObject
{
    public DeviceAliasRow(string key, int count, string alias)
    {
        Key = key;
        Count = count;
        Alias = alias;
    }

    /// <summary>设备标识（device_key，素材库筛选用的就是它）。</summary>
    public string Key { get; }
    public int Count { get; }
    public string CountText => $"{Count} 张";

    [ObservableProperty] private string _alias;
}

/// <summary>设备 ↔ LUT 绑定的一行。</summary>
public sealed partial class DeviceLutRow : ObservableObject
{
    public DeviceLutRow(string key, int count, string? lutId, IEnumerable<LutOption>? options = null)
    {
        Key = key;
        Count = count;
        SelectedLutId = lutId ?? "";
        Options = options?.ToList() ?? new List<LutOption> { new("", "不自动套用") };
    }

    /// <summary>LUT 下拉项（每行各自持有同一份列表的引用，方便 DataTemplate 绑定）。</summary>
    public IReadOnlyList<LutOption> Options { get; }

    public string Key { get; }
    public int Count { get; }
    public string CountText => $"{Count} 张";
    public string DisplayName => AppServices.DeviceAlias(Key);

    /// <summary>没有自定义名称时别名=原名，此时不再重复显示一模一样的设备键。</summary>
    public Visibility KeyVisibility =>
        string.Equals(DisplayName, Key, StringComparison.OrdinalIgnoreCase) ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty] private string _selectedLutId;
}

/// <summary>LUT 下拉项。</summary>
public sealed record LutOption(string Id, string Name);