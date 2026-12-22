using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
#pragma warning disable MVVMTK0045 // 本应用未启用 AOT；[ObservableProperty] 字段写法在 WinUI 3 下等价且更易读


namespace StjMediaViewer.App.ViewModels;

/// <summary>
/// 素材库页面的状态机：筛选条件 → AssetQuery → 分页增量加载。
/// 所有筛选 / 排序 / 文本搜索都以"取消上一次请求 + 版本号校验"的方式合并，
/// 保证快速切筛选时旧结果不会覆盖新结果。
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private const int PageSize = 200;
    private const int FilterDebounceMs = 110;

    private CancellationTokenSource? _refreshCts;
    private int _refreshVersion;
    private bool _suppressRefresh;

    /// <summary>单例：换设计语言会重建页面，筛选条件与已加载的结果必须保留。</summary>
    public static LibraryViewModel Shared { get; } = new();

    private LibraryViewModel()
    {
        KindGroup = new FilterGroupViewModel(FilterGroupKind.Kind, "媒体类型", true);
        FormatGroup = new FilterGroupViewModel(FilterGroupKind.Format, "文件格式", true);
        FrequentDeviceGroup = new FilterGroupViewModel(FilterGroupKind.Device, "常用设备", true)
        {
            IsExpanded = true,   // 快捷入口：默认展开
        };
        CollectionGroup = new FilterGroupViewModel(FilterGroupKind.Collection, "影像合集", true);
        MergeGroupGroup = new FilterGroupViewModel(FilterGroupKind.MergeGroup, "合并组", true);
        DeviceGroup = new FilterGroupViewModel(FilterGroupKind.Device, "拍摄设备", true);
        YearGroup = new FilterGroupViewModel(FilterGroupKind.Year, "拍摄年份", false);
        MonthGroup = new FilterGroupViewModel(FilterGroupKind.Month, "拍摄月份", false);
        CityGroup = new FilterGroupViewModel(FilterGroupKind.City, "拍摄地点", true);
        FolderGroup = new FilterGroupViewModel(FilterGroupKind.Folder, "来自文件夹", false);
        PostProcessGroup = new FilterGroupViewModel(FilterGroupKind.PostProcess, "后期状态", false);
        RawJpgGroup = new FilterGroupViewModel(FilterGroupKind.RawJpg, "JPG / RAW", false);
        LogGroup = new FilterGroupViewModel(FilterGroupKind.Log, "视频 Log", false);
        ThemeGroup = new FilterGroupViewModel(FilterGroupKind.Theme, "拍摄主题", true);
        ToneGroup = new FilterGroupViewModel(FilterGroupKind.Tone, "拍摄影调", true);
        OriginGroup = new FilterGroupViewModel(FilterGroupKind.Origin, "云同步来源", true);

        Groups = new ObservableCollection<FilterGroupViewModel>
        {
            KindGroup, FormatGroup, FrequentDeviceGroup, DeviceGroup, CollectionGroup, MergeGroupGroup, YearGroup, MonthGroup, CityGroup, FolderGroup,
            PostProcessGroup, RawJpgGroup, LogGroup, ThemeGroup, ToneGroup, OriginGroup,
        };
        foreach (var g in Groups) g.SelectionChanged += OnGroupSelectionChanged;

        BuildInitialOptions();
    }

    // ---------------- 数据 ----------------
    public ObservableCollection<AssetCardItem> Items { get; } = new();
    public ObservableCollection<FilterGroupViewModel> Groups { get; }

    public FilterGroupViewModel KindGroup { get; }
    public FilterGroupViewModel FormatGroup { get; }
    /// <summary>常用设备快捷筛选：拍片量 &gt; 100 的设备。</summary>
    public FilterGroupViewModel FrequentDeviceGroup { get; }

    /// <summary>影像合集筛选（用户自建的素材分组）。</summary>
    public FilterGroupViewModel CollectionGroup { get; }

    /// <summary>合并组筛选（多重曝光 / 星轨 / 演示视频合并成的大文件夹）。</summary>
    public FilterGroupViewModel MergeGroupGroup { get; }

    public FilterGroupViewModel DeviceGroup { get; }
    public FilterGroupViewModel YearGroup { get; }
    public FilterGroupViewModel MonthGroup { get; }
    public FilterGroupViewModel CityGroup { get; }
    /// <summary>来源文件夹（来自哪个目录）。</summary>
    public FilterGroupViewModel FolderGroup { get; }
    public FilterGroupViewModel PostProcessGroup { get; }
    public FilterGroupViewModel RawJpgGroup { get; }
    public FilterGroupViewModel LogGroup { get; }
    public FilterGroupViewModel ThemeGroup { get; }
    public FilterGroupViewModel ToneGroup { get; }
    public FilterGroupViewModel OriginGroup { get; }

    // ---------------- 搜索 / 排序 ----------------
    [ObservableProperty]
    private string _searchText = "";

    public string SortKey { get; private set; } = AssetSortKeys.CapturedAt;

    public bool Descending { get; private set; } = true;

    // ---------------- 快捷筛选 ----------------
    [ObservableProperty]
    private bool _onlyRaw;

    [ObservableProperty]
    private bool _onlyLog;

    /// <summary>只看未调色（未后期且没套 LUT）。</summary>
    [ObservableProperty]
    private bool _onlyUncolored;

    /// <summary>只看已调色（已后期，或已经套用 LUT）。</summary>
    [ObservableProperty]
    private bool _onlyColored;

    /// <summary>按当前媒体类型显示"只看 RAW / 只看 Log"：选视频只留 Log，选图片只留 RAW。</summary>
    [ObservableProperty]
    private Visibility _rawChipVisibility = Visibility.Visible;

    [ObservableProperty]
    private Visibility _logChipVisibility = Visibility.Visible;

    // ---------------- 结果状态 ----------------
    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _filteredCount;

    [ObservableProperty]
    private int _selectionCount;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _hasMore;

    [ObservableProperty]
    private bool _isLibraryEmpty;

    /// <summary>空状态区域正在首屏加载（显示转圈而不是图标）。</summary>
    [ObservableProperty]
    private bool _emptyBusy;

    [ObservableProperty]
    private string _resultText = "";

    [ObservableProperty]
    private string _selectionText = "";

    [ObservableProperty]
    private Visibility _selectionVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private Visibility _emptyVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private Visibility _loadingVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private Visibility _loadMoreVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private string _emptyTitle = "还没有素材";

    [ObservableProperty]
    private string _emptyCaption = "选择一个媒体库文件夹，开始扫描并整理你的素材。";

    /// <summary>空状态里的操作按钮文案：库为空 → 选媒体库；筛没了 → 清筛选。</summary>
    public string EmptyActionText => TotalCount == 0 ? "选择媒体库文件夹" : "清空筛选";

    /// <summary>空状态里的"选择媒体库"按钮：只在库里一条素材都没有时出现。</summary>
    public Visibility EmptyActionVisibility => TotalCount == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>空状态里的"清空筛选"按钮：筛到 0 条时出现。</summary>
    public Visibility EmptyClearVisibility => TotalCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    private string _activeFilterSummary = "";

    [ObservableProperty]
    private Visibility _activeFilterSummaryVisibility = Visibility.Collapsed;

    [ObservableProperty]
    private bool _isDemoMode = AppServices.IsDemoMode;

    public Visibility DemoVisibility => IsDemoMode ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>当前主选中素材（检视面板用）。</summary>
    public MediaAsset? PrimaryAsset { get; private set; }

    /// <summary>当前多选集合（AI 队列"选中项"范围会用到）。</summary>
    public IReadOnlyList<AssetCardItem> SelectedItems { get; private set; } = Array.Empty<AssetCardItem>();

    public event EventHandler<MediaAsset?>? PrimaryAssetChanged;
    public event EventHandler? SelectionChanged;

    public bool IsAnyFilterActive =>
        Groups.Any(g => g.HasSelection) || OnlyRaw || OnlyLog || OnlyColored || OnlyUncolored ||
        !string.IsNullOrWhiteSpace(SearchText);

    // ==================================================================================
    //  初始化 / 刷新
    // ==================================================================================
    /// <summary>影像合集（筛选面板显示名称用）。</summary>
    public IReadOnlyList<Collection> Collections { get; private set; } = Array.Empty<Collection>();

    private bool _collectionsLoaded;

    /// <summary>重新读合集列表（新建/重命名/删除/加入后调用）。</summary>
    public async Task RefreshCollectionsAsync()
    {
        try
        {
            Collections = await AppServices.Store.GetCollectionsAsync();
            _collectionsLoaded = true;
        }
        catch (Exception ex)
        {
            Log.Warn("加载影像合集失败", ex);
        }
        RequestRefresh(immediate: true);
    }

    /// <summary>首屏刷新前保证合集名已就绪（否则筛选面板会因为没有名字而隐藏这个分组）。</summary>
    private async Task EnsureCollectionsLoadedAsync(CancellationToken ct)
    {
        if (_collectionsLoaded) return;
        try
        {
            Collections = await AppServices.Store.GetCollectionsAsync(ct);
            _collectionsLoaded = true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn("加载影像合集失败", ex);
        }
    }

    /// <summary>合并组（网格折叠 + 筛选面板显示名称用）。</summary>
    public IReadOnlyList<MergeGroup> MergeGroups { get; private set; } = Array.Empty<MergeGroup>();

    private bool _mergeGroupsLoaded;

    public async Task RefreshMergeGroupsAsync()
    {
        try
        {
            MergeGroups = await AppServices.Store.GetMergeGroupsAsync();
            _mergeGroupsLoaded = true;
        }
        catch (Exception ex)
        {
            Log.Warn("加载合并组失败", ex);
        }
        RequestRefresh(immediate: true);
    }

    private async Task EnsureMergeGroupsLoadedAsync(CancellationToken ct)
    {
        if (_mergeGroupsLoaded) return;
        try
        {
            MergeGroups = await AppServices.Store.GetMergeGroupsAsync(ct);
            _mergeGroupsLoaded = true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn("加载合并组失败", ex);
        }
    }

    /// <summary>当前库范围（照片库 / 视频库 / 不分库）。侧边栏切换时由 LibraryPage 设置。</summary>
    public LibraryScope Scope { get; private set; } = LibraryScope.All;

    /// <summary>切换库范围：照片库只看图片、视频库只看视频/音频。</summary>
    public void SetScope(LibraryScope scope)
    {
        if (Scope == scope) return;
        Scope = scope;
        OnPropertyChanged(nameof(Scope));
        OnPropertyChanged(nameof(ScopeTitle));
        RequestRefresh(immediate: true);
    }

    public string ScopeTitle => LibraryScopeRules.Title(Scope);

    // ---------------- 视图状态栈（合并组"点开 → 返回上一步"用） ----------------
    /// <summary>素材库视图快照：各筛选组的选中项 + 库范围 + 快捷筛选 + 搜索词。</summary>
    public sealed record LibraryViewState(
        Dictionary<FilterGroupKind, HashableStringSet> Groups,
        LibraryScope Scope,
        bool OnlyRaw,
        bool OnlyLog,
        bool OnlyColored,
        bool OnlyUncolored,
        string SearchText,
        string? PlaceCountry = null,
        string? PlaceProvince = null,
        string? PlaceCity = null);

    /// <summary>可比较的字符串集合（快照用）。</summary>
    public sealed class HashableStringSet : HashSet<string>
    {
        public HashableStringSet() : base(StringComparer.OrdinalIgnoreCase) { }
        public HashableStringSet(IEnumerable<string> items) : base(items, StringComparer.OrdinalIgnoreCase) { }
    }

    private readonly Stack<LibraryViewState> _viewStates = new();
    /// <summary>已经用"组封面卡片"折叠过的合并组（加载更多时要继续跳过它们的成员）。</summary>
    private readonly HashSet<string> _collapsedMergeGroups = new(StringComparer.Ordinal);
    /// <summary>已经取过多少条"原始素材"（分页偏移用；不能拿显示卡片数当偏移，合并组折叠后两者不等）。</summary>
    private int _loadedRawCount;

    public bool CanGoBack => _viewStates.Count > 0;

    [ObservableProperty] private string _mergeGroupBannerText = "";
    [ObservableProperty] private Visibility _mergeGroupBannerVisibility = Visibility.Collapsed;

    /// <summary>抓取当前视图状态快照（标签页用）。</summary>
    public LibraryViewState CaptureViewState()
    {
        var groups = new Dictionary<FilterGroupKind, HashableStringSet>();
        foreach (var group in Groups)
            groups[group.Kind] = new HashableStringSet(group.SelectedIds);
        return new LibraryViewState(
            groups, Scope, OnlyRaw, OnlyLog, OnlyColored, OnlyUncolored,
            ShellViewModel.Shared.SearchText ?? "",
            CityGroup.PlaceCountry, CityGroup.PlaceProvince, CityGroup.PlaceCity);
    }

    /// <summary>只把筛选选择恢复成快照（不触发刷新，用于刷新竞态后的二次校正）。</summary>
    public void ApplyFilterSelectionOnly(LibraryViewState state)
    {
        foreach (var group in Groups)
        {
            if (!state.Groups.TryGetValue(group.Kind, out var ids)) continue;
            foreach (var option in group.Options)
                option.SetSelectedSilently(ids.Contains(option.Id));
        }
        CityGroup.SetPlaceSelection(state.PlaceCountry, state.PlaceProvince, state.PlaceCity);
    }

    /// <summary>应用一个视图状态快照（标签页切换用）。</summary>
    public void ApplyViewState(LibraryViewState state)
    {
        _suppressRefresh = true;
        try
        {
            Scope = state.Scope;
            OnPropertyChanged(nameof(Scope));
            OnPropertyChanged(nameof(ScopeTitle));
            foreach (var group in Groups)
            {
                group.ClearSilently();
                if (!state.Groups.TryGetValue(group.Kind, out var ids)) continue;
                foreach (var option in group.Options)
                    if (ids.Contains(option.Id)) option.SetSelectedSilently(true);
            }
            CityGroup.SetPlaceSelection(state.PlaceCountry, state.PlaceProvince, state.PlaceCity);
            OnlyRaw = state.OnlyRaw;
            OnlyLog = state.OnlyLog;
            OnlyColored = state.OnlyColored;
            OnlyUncolored = state.OnlyUncolored;
            ShellViewModel.Shared.SearchText = state.SearchText;
        }
        finally { _suppressRefresh = false; }
        UpdateActiveFilterSummary();
        UpdateKindChipVisibility();
        RequestRefresh(immediate: true);
    }

    /// <summary>把当前视图状态压栈（打开合并组之前调用）。</summary>
    public void PushViewState()
    {
        _viewStates.Push(CaptureViewState());
        OnPropertyChanged(nameof(CanGoBack));
    }

    /// <summary>返回上一步视图状态。</summary>
    public void PopViewState()
    {
        if (_viewStates.Count == 0) return;
        var state = _viewStates.Pop();
        OnPropertyChanged(nameof(CanGoBack));

        _suppressRefresh = true;
        try
        {
            // 库范围
            Scope = state.Scope;
            OnPropertyChanged(nameof(Scope));
            OnPropertyChanged(nameof(ScopeTitle));

            // 筛选组：先全清，再按快照勾选
            foreach (var group in Groups)
            {
                group.ClearSilently();
                if (!state.Groups.TryGetValue(group.Kind, out var ids)) continue;
                foreach (var option in group.Options)
                    if (ids.Contains(option.Id)) option.SetSelectedSilently(true);
            }
            CityGroup.SetPlaceSelection(state.PlaceCountry, state.PlaceProvince, state.PlaceCity);

            OnlyRaw = state.OnlyRaw;
            OnlyLog = state.OnlyLog;
            OnlyColored = state.OnlyColored;
            OnlyUncolored = state.OnlyUncolored;
            ShellViewModel.Shared.SearchText = state.SearchText;
        }
        finally
        {
            _suppressRefresh = false;
        }

        UpdateActiveFilterSummary();
        UpdateKindChipVisibility();
        RequestRefresh(immediate: true);
    }

    // ---------------- 影像合集横幅（筛选到单个合集时出现操作入口） ----------------
    [ObservableProperty] private string _collectionBannerText = "";
    [ObservableProperty] private Visibility _collectionBannerVisibility = Visibility.Collapsed;

    /// <summary>当前筛选的单个合集 id（没选中或选了多个时为 null）。</summary>
    public string? ActiveCollectionId { get; private set; }

    /// <summary>当前单个合集的素材数（分面计数）。</summary>
    public int ActiveCollectionCount { get; private set; }

    private void RefreshCollectionBanner(FacetCounts facets)
    {
        var selected = CollectionGroup.SelectedIds.ToList();
        if (selected.Count == 1)
        {
            ActiveCollectionId = selected[0];
            var name = Collections.FirstOrDefault(c => c.Id == ActiveCollectionId)?.DisplayName ?? "合集";
            ActiveCollectionCount = facets.ByCollection.TryGetValue(ActiveCollectionId, out var n) ? n : 0;
            CollectionBannerText = $"影像合集：{name} · {ActiveCollectionCount} 张";
            CollectionBannerVisibility = Visibility.Visible;
        }
        else
        {
            ActiveCollectionId = null;
            ActiveCollectionCount = 0;
            CollectionBannerText = "";
            CollectionBannerVisibility = Visibility.Collapsed;
        }
    }

    /// <summary>筛选到单个合并组时显示横幅（带「返回」）。</summary>
    private void RefreshMergeGroupBanner(FacetCounts facets)
    {
        var selected = MergeGroupGroup.SelectedIds.ToList();
        if (selected.Count == 1)
        {
            var group = MergeGroups.FirstOrDefault(g => g.Id == selected[0]);
            var count = facets.ByMergeGroup.TryGetValue(selected[0], out var n) ? n : 0;
            MergeGroupBannerText = $"合并组：{group?.DisplayName ?? "合并组"} · {count} 张（只显示组内素材）";
            MergeGroupBannerVisibility = Visibility.Visible;
        }
        else
        {
            MergeGroupBannerText = "";
            MergeGroupBannerVisibility = Visibility.Collapsed;
        }
    }

    /// <summary>取当前库范围（照片库 / 视频库）里的全部废片（IsPick=false）。</summary>
    public async Task<IReadOnlyList<MediaAsset>> LoadRejectedAsync(CancellationToken ct = default)
    {
        try
        {
            var query = new AssetQuery { OnlyRejected = true, Limit = 0, SortBy = AssetSortKeys.CapturedAt, Descending = true };
            if (Scope != LibraryScope.All) LibraryScopeRules.Apply(query, Scope);
            return await AppServices.Store.QueryAsync(query, ct);
        }
        catch (Exception ex)
        {
            Log.Warn("读取废片失败", ex);
            return Array.Empty<MediaAsset>();
        }
    }

    /// <summary>取某个合集里的全部素材（批量编辑 / 查看元数据用）。</summary>
    public async Task<IReadOnlyList<MediaAsset>> LoadCollectionAssetsAsync(string collectionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(collectionId)) return Array.Empty<MediaAsset>();
        try
        {
            return await AppServices.Store.QueryAsync(BuildFacetlessQuery(collectionId), ct);
        }
        catch (Exception ex)
        {
            Log.Warn("读取合集素材失败", ex);
            return Array.Empty<MediaAsset>();
        }
    }

    private static AssetQuery BuildFacetlessQuery(string collectionId) => new()
    {
        Collections = { collectionId },
        Limit = 0,
        SortBy = AssetSortKeys.CapturedAt,
        Descending = true,
    };

    /// <summary>全选当前筛选结果（含未加载页）；批量操作以它为准。</summary>
    private List<MediaAsset>? _bulkAssets;

    public bool HasBulkSelection => _bulkAssets is { Count: > 0 };

    /// <summary>
    /// 把剩下的分页一次性全部取回来（全选用）。不走 LoadMoreAsync，避免被 IsLoading / 版本号打断，
    /// 用"取到的条数 < 一页"作为结束条件，保证不漏。
    /// </summary>
    public async Task<int> LoadAllRemainingAsync(IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var pages = 0;
        while (pages++ < 400 && !ct.IsCancellationRequested)
        {
            List<MediaAsset> page;
            try
            {
                var query = BuildQuery(_loadedRawCount, PageSize);
                page = (await AppServices.Store.QueryAsync(query, ct)).ToList();
            }
            catch (Exception ex)
            {
                Log.Warn("加载全部素材失败", ex);
                break;
            }
            if (page.Count == 0) { HasMore = false; break; }

            _loadedRawCount += page.Count;
            var displayItems = await BuildDisplayItemsAsync(page, ct, _collapsedMergeGroups);
            foreach (var card in displayItems) Items.Add(card);

            progress?.Report(Items.Count);
            if (page.Count < PageSize) { HasMore = false; break; }
        }
        LoadMoreVisibility = HasMore ? Visibility.Visible : Visibility.Collapsed;
        UpdateResultText();
        return Items.Count;
    }

    /// <summary>全选：把当前筛选结果全部分页加载进网格再全选（上限 2 万张，超过则退化为批量选中）。</summary>
    public async Task<(int Selected, bool LoadedAll)> SelectAllAsync(IProgress<int>? progress = null)
    {
        var total = FilteredCount;
        if (total > 20000)
        {
            var bulkCount = await SelectAllFilteredAsync();
            return (bulkCount, false);
        }

        await LoadAllRemainingAsync(progress);
        // 网格里 RAW/JPEG 默认折叠成一张卡，所以"全部加载"后卡片数仍可能小于筛选数；
        // 选中集以筛选结果为准（批量操作覆盖隐藏的副本），并把已显示的卡片全部高亮。
        var allCount = await SelectAllFilteredAsync();
        SelectionCount = allCount;
        SelectionText = $"已全选 {allCount} 张";
        return (allCount, true);
    }

    /// <summary>全选当前筛选结果：查询全部命中素材（不受 200 张分页限制）。</summary>
    public async Task<int> SelectAllFilteredAsync(CancellationToken ct = default)
    {
        try
        {
            var assets = await AppServices.Store.QueryAsync(BuildQuery(0, 100000), ct);
            _bulkAssets = assets.ToList();
            SelectionText = $"已全选 {_bulkAssets.Count} 张（含未加载页）";
            SelectionVisibility = _bulkAssets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            // 已加载的卡片同步高亮，方便看
            if (Items.Count > 0) SetSelection(Items.ToList(), keepBulk: true);
            return _bulkAssets.Count;
        }
        catch (Exception ex)
        {
            Log.Warn("全选失败", ex);
            return 0;
        }
    }

    /// <summary>批量操作的实际目标：全选结果或当前卡片选择；合并组封面会展开成组内全部成员。</summary>
    public async Task<IReadOnlyList<MediaAsset>> ResolveOperationTargetsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<MediaAsset> baseAssets = _bulkAssets is { Count: > 0 }
            ? _bulkAssets
            : SelectedItems.Select(i => i.Asset).ToList();

        if (baseAssets.Count == 0) return baseAssets;
        try
        {
            return await SelectionExpander.ExpandMergeGroupsAsync(AppServices.Store, baseAssets, ct);
        }
        catch (Exception ex)
        {
            Log.Warn("展开合并组失败", ex);
            return baseAssets;
        }
    }

    /// <summary>清掉"全选"状态（点选 / 框选 / 刷新时调用）。</summary>
    public void ClearBulkSelection()
    {
        if (_bulkAssets is null) return;
        _bulkAssets = null;
        OnPropertyChanged(nameof(HasBulkSelection));
    }

    /// <summary>全选当前网格里已加载的素材（筛选到合集时通常就是全部成员）。</summary>
    public int SelectAllLoaded()
    {
        if (Items.Count == 0) return 0;
        SetSelection(Items.ToList());
        return Items.Count;
    }

    private bool _visualSearchRestored;

    public void Initialize()
    {
        if (!_visualSearchRestored)
        {
            _visualSearchRestored = true;
            // 索引可能是上个会话建的：静态计数每次启动都是 0，不刷新就会误判成“没建索引”
            try { VisualSearchService.RefreshCounts(); } catch { }
            // 默认开启：只有用户手动关过才保持关闭。模型/索引没准备好时会自动退回关键字搜索，
            // 所以“默认开”不会把普通搜索弄坏，却能避免“索引建好了还是搜不了”。
            var visualSettings = AppServices.Settings.Current;
            _visualSearchEnabled = visualSettings.VisualSearchChosen
                ? visualSettings.VisualSearchEnabled
                : true;
        }
        _ = EnsureCollectionsLoadedAsync(CancellationToken.None);
        _ = EnsureMergeGroupsLoadedAsync(CancellationToken.None);
        RequestRefresh(immediate: true);
    }

    /// <summary>验收用：选中「云同步来源 → 本地文件」并立即刷新，检查筛选链路是否正常。</summary>
    public void DemoSelectOrigin()
    {
        try
        {
            _suppressRefresh = true;
            try
            {
                foreach (var o in OriginGroup.Options)
                    o.SetSelectedSilently(o.Id == "__unset__");
            }
            finally { _suppressRefresh = false; }
            Log.Info($"[demo] origin filter: options={OriginGroup.Options.Count} selected={string.Join(",", OriginGroup.SelectedIds)}");
            RequestRefresh(immediate: true);
        }
        catch (Exception ex) { Log.Warn("[demo] origin filter failed", ex); }
    }

    public void RequestRefresh(bool immediate = false)
    {
        _refreshVersion++;
        var version = _refreshVersion;

        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = new CancellationTokenSource();
        _ = RefreshAsync(version, _refreshCts.Token, immediate);
    }

    private async Task RefreshAsync(int version, CancellationToken ct, bool immediate)
    {
        try
        {
            ClearBulkSelection();
            if (!immediate) await Task.Delay(FilterDebounceMs, ct);
            if (ct.IsCancellationRequested || version != _refreshVersion) return;

            IsLoading = true;
            LoadingVisibility = Visibility.Visible;
            UpdateEmptyState();

            await ResolveVisualSearchAsync(ct);
            if (ct.IsCancellationRequested || version != _refreshVersion) return;

            var pageQuery = BuildQuery(0, PageSize);
            var facetQuery = BuildFacetQuery();

            var itemsTask = AppServices.Store.QueryAsync(pageQuery, ct);
            var countTask = AppServices.Store.CountAsync(pageQuery, ct);
            await EnsureCollectionsLoadedAsync(ct);
            await EnsureMergeGroupsLoadedAsync(ct);
            var facetsTask = AppServices.Store.GetFacetsAsync(facetQuery, ct);
            await Task.WhenAll(itemsTask, countTask, facetsTask);

            if (ct.IsCancellationRequested || version != _refreshVersion) return;

            var items = await itemsTask;
            if (_visualRank is { Count: > 0 })
            {
                // SQL 里是按 IN 列表取行，顺序不保证；这里按相似度重排，否则看起来像随便排的
                items = items
                    .OrderBy(a => _visualRank.TryGetValue(a.Id, out var rank) ? rank : int.MaxValue)
                    .ToList();
            }
            var filtered = await countTask;
            var facets = await facetsTask;

            ApplyFacets(facets);
            TotalCount = facets.Total;
            FilteredCount = filtered;
            IsLibraryEmpty = facets.Total == 0;

            _collapsedMergeGroups.Clear();
            _loadedRawCount = items.Count;
            var displayItems = await BuildDisplayItemsAsync(items, ct, _collapsedMergeGroups);
            Items.Clear();
            foreach (var card in displayItems) Items.Add(card);
            PrefetchThumbnailsAhead(items);

            HasMore = items.Count >= PageSize;
            LoadMoreVisibility = HasMore ? Visibility.Visible : Visibility.Collapsed;
            UpdateResultText();
            UpdateEmptyState();
            ClearSelectionInternal();
        }
        catch (OperationCanceledException)
        {
            // 被更新的筛选取消：静默丢弃。
        }
        catch (Exception ex)
        {
            Log.Warn("查询素材失败", ex);
            AppEvents.SetError($"查询素材失败：{ex.Message}");
        }
        finally
        {
            if (version == _refreshVersion)
            {
                IsLoading = false;
                LoadingVisibility = Visibility.Collapsed;
                UpdateEmptyState();
            }
        }
    }

    /// <summary>
    /// 预取"首屏之后"的一批缩略图：解码是 CPU/IO 大头（24MP JPEG ≈ 140ms/张），
    /// 提前在后台焐热磁盘缓存，滚动时直接命中（命中路径只有一次 File.Exists）。
    /// </summary>
    private static void PrefetchThumbnailsAhead(IReadOnlyList<MediaAsset> items)
    {
        try
        {
            if (items.Count <= 16) return;
            var assets = items.Skip(16).Take(180).ToList();
            if (assets.Count > 0) AppServices.Thumbs.Prefetch(assets, 360, maxCount: assets.Count);
        }
        catch (Exception ex) { Log.Warn("[thumb] prefetch failed", ex); }
    }

    /// <summary>加载下一页（滚动到底 / 点击"加载更多"）。</summary>
    public async Task LoadMoreAsync()
    {
        if (IsLoading || !HasMore) return;
        var version = _refreshVersion;
        try
        {
            IsLoading = true;
            var query = BuildQuery(_loadedRawCount, PageSize);
            var items = await AppServices.Store.QueryAsync(query);
            if (version != _refreshVersion) return;
            _loadedRawCount += items.Count;
            var displayItems = await BuildDisplayItemsAsync(items, CancellationToken.None, _collapsedMergeGroups);
            foreach (var card in displayItems) Items.Add(card);
            HasMore = items.Count >= PageSize;
            LoadMoreVisibility = HasMore ? Visibility.Visible : Visibility.Collapsed;
            AppEvents.SetStatus($"已加载 {Items.Count} / {FilteredCount} 张素材");
        }
        catch (Exception ex)
        {
            Log.Warn("加载下一页失败", ex);
        }
        finally
        {
            if (version == _refreshVersion) IsLoading = false;
        }
    }

    public void RefreshAfterExternalChange() => RequestRefresh(immediate: true);

    // ==================================================================================
    //  查询编译
    // ==================================================================================
    /// <summary>是否把组内副本（RAW 与 JPG 各算一项）也铺在网格里；默认折叠成一张照片一项。</summary>
    [ObservableProperty]
    private bool _showGroupCopies;

    // ==================================================================================
    //  画面搜索（本地 CLIP）
    // ==================================================================================
    /// <summary>开启后，搜索框里的文字不再按文件名/关键词匹配，而是走 CLIP 文本→图像检索。</summary>
    [ObservableProperty]
    private bool _visualSearchEnabled;

    [ObservableProperty]
    private bool _visualSearchBusy;

    /// <summary>当前搜索命中的素材 id 白名单；null 表示没开画面搜索或没有关键字。</summary>
    private List<string>? _visualIds;
    private Dictionary<string, int>? _visualRank;
    private string? _visualQuery;
    private bool _visualSearchHinted;

    partial void OnVisualSearchEnabledChanged(bool value)
    {
        _visualIds = null;
        _visualQuery = null;
        _visualSearchHinted = false;
        try
        {
            AppServices.Settings.Current.VisualSearchEnabled = value;
            AppServices.Settings.Current.VisualSearchChosen = true;
            _ = AppServices.Settings.SaveAsync();
        }
        catch (Exception ex) { Log.Warn("保存画面搜索开关失败", ex); }
        if (value)
        {
            try { VisualSearchService.RefreshCounts(); } catch { }
            if (!VisualSearchService.IsModelReady)
                AppEvents.SetStatus("画面搜索：还没有下载 CLIP 模型（设置 → 画面搜索模型）");
            else if (VisualSearchService.IndexedCount == 0)
                AppEvents.SetStatus("画面搜索：还没有建立索引（设置 → 画面搜索模型 → 建立索引）");
        }
        RequestRefresh(immediate: true);
    }

    /// <summary>把当前关键字解析成 id 白名单（带缓存，关键字不变就不重复推理）。</summary>
    private async Task ResolveVisualSearchAsync(CancellationToken ct)
    {
        var text = SearchText?.Trim() ?? "";
        if (!VisualSearchEnabled || text.Length == 0)
        {
            _visualIds = null;
            _visualRank = null;
            _visualQuery = null;
            VisualSearchBusy = false;
            return;
        }

        if (_visualQuery == text && _visualIds is not null) return;

        // 计数是静态的，重启后为 0；真正检索前先按数据库实际行数刷新，避免误判“没建索引”
        if (VisualSearchService.IsModelReady && VisualSearchService.IndexedCount == 0)
            try { VisualSearchService.RefreshCounts(); } catch { }

        if (!VisualSearchService.IsModelReady || VisualSearchService.IndexedCount == 0)
        {
            if (!_visualSearchHinted)
            {
                _visualSearchHinted = true;
                Log.Info($"画面搜索未就绪：模型={VisualSearchService.IsModelReady}，索引={VisualSearchService.IndexedCount}");
                // 模型下好了却还没建索引：明确告诉用户差最后一步；模型都没下过就静默走关键字搜索
                if (VisualSearchService.IsModelReady)
                    AppEvents.SetStatus("画面搜索：还没建立索引，已按关键字搜索（设置 → 画面搜索模型 → 建立索引）");
            }
            // 不管哪种情况都退回普通关键字搜索，绝不让用户看到一片空白
            _visualIds = null;
            _visualQuery = null;
            return;
        }

        _visualSearchHinted = false;
        VisualSearchBusy = true;
        try
        {
            AppEvents.SetStatus($"画面搜索：正在查找「{text}」…");
            // 只取最相似的 200 张（= 一页），网格里按相似度排序展示；再多也没有浏览意义
            var ids = await VisualSearchService.SearchAsync(text, 200, ct);
            _visualIds = ids.ToList();
            _visualRank = new Dictionary<string, int>(_visualIds.Count);
            for (var i = 0; i < _visualIds.Count; i++) _visualRank[_visualIds[i]] = i;
            _visualQuery = text;
            AppEvents.SetStatus(_visualIds.Count == 0
                ? $"画面搜索：没有匹配「{text}」的画面"
                : $"画面搜索「{text}」命中 {_visualIds.Count} 张（按相似度排序）");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn("画面搜索失败", ex);
            _visualIds = new List<string>();
            _visualQuery = text;
            AppEvents.SetStatus("画面搜索失败：" + ex.Message);
        }
        finally
        {
            VisualSearchBusy = false;
        }
    }

    private void ApplyTextAndVisualSearch(AssetQuery q)
    {
        if (_visualIds is not null)
        {
            // 命中白名单模式下不再叠加 LIKE 匹配，否则会混进文件名碰巧对上的素材
            q.Text = null;
            if (_visualIds.Count == 0) q.Ids.Add("__no_visual_hit__");
            else q.Ids.AddRange(_visualIds);
            return;
        }

        q.Text = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();
    }

    private string? _tempLibraryId;

    /// <summary>
    /// 当前标签页绑定的临时素材库根 id。非空时只看这个临时库；
    /// 为空时（主素材库视图）自动排除所有临时库根，避免导卡的临时素材混进正式素材库。
    /// </summary>
    public string? TempLibraryId
    {
        get => _tempLibraryId;
        set
        {
            if (string.Equals(_tempLibraryId, value, StringComparison.Ordinal)) return;
            _tempLibraryId = value;
            OnPropertyChanged(nameof(TempLibraryId));
        }
    }

    /// <summary>把临时素材库约束加到查询上：临时标签页正向取该库，主视图排除全部临时库。</summary>
    private void ApplyTempLibraryScope(AssetQuery query)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_tempLibraryId))
            {
                query.LibraryId = _tempLibraryId;
                return;
            }
            var excluded = AppServices.TempLibraries.ExcludedIds();
            if (excluded.Count > 0) query.ExcludeLibraryIds.AddRange(excluded);
        }
        catch (Exception ex)
        {
            Log.Warn("应用临时素材库过滤失败", ex);
        }
    }

    public AssetQuery BuildQuery(int offset, int limit)
    {
        var q = new AssetQuery
        {
            Offset = offset,
            Limit = limit,
            SortBy = SortKey,
            Descending = Descending,
            // 同一张照片的 JPG 与 RAW 在网格里合成一项（代表是 JPG，没有 JPG 才用 RAW），
            // 这样图库不会被 RAW 副本撑成两倍；要看全部文件勾「显示 RAW 副本」。
            CollapseGroups = !ShowGroupCopies,
       };

        ApplyTempLibraryScope(q);
        ApplyTextAndVisualSearch(q);

        if (Scope != LibraryScope.All)
        {
            // 分库模式：媒体类型由库本身决定，不再叠加「媒体类型」筛选
            LibraryScopeRules.Apply(q, Scope);
        }
        else
        {
            foreach (var id in KindGroup.SelectedIds)
                if (Enum.TryParse<MediaKind>(id, true, out var kind)) q.Kinds.Add(kind);
        }

        foreach (var id in FormatGroup.SelectedIds) q.Formats.Add(id);
        foreach (var id in DeviceGroup.SelectedIds) q.Devices.Add(id);
        foreach (var id in FrequentDeviceGroup.SelectedIds) q.Devices.Add(id);
        foreach (var id in CollectionGroup.SelectedIds) q.Collections.Add(id);
        foreach (var id in MergeGroupGroup.SelectedIds) q.MergeGroups.Add(id);
        if (CityGroup.PlaceCountry is { } placeCountry) q.Countries.Add(placeCountry);
        if (CityGroup.PlaceProvince is { } placeProvince) q.Provinces.Add(placeProvince);
        if (CityGroup.PlaceCity is { } placeCity) q.Cities.Add(placeCity);

        // 「来自 xx 云同步」：__unset__ = 本地文件（没有来源标记）
        foreach (var id in OriginGroup.SelectedIds) q.Origins.Add(id);
        foreach (var id in FolderGroup.SelectedIds) q.Folders.Add(id);
        foreach (var id in ThemeGroup.SelectedIds) q.Themes.Add(id);
        foreach (var group in Groups.Where(g => g.Kind == FilterGroupKind.Custom))
        {
            var ids = group.SelectedIds.ToList();
            if (ids.Count > 0) q.CustomFilters[group.Title] = ids;
        }
        foreach (var id in ToneGroup.SelectedIds) q.Tones.Add(id);

        var yearId = YearGroup.SelectedIds.FirstOrDefault();
        var monthId = MonthGroup.SelectedIds.FirstOrDefault();
        if (int.TryParse(yearId, out var year))
        {
            int month = int.TryParse(monthId, out var m) ? m : 0;
            if (month is >= 1 and <= 12)
            {
                q.CapturedFrom = new DateTimeOffset(year, month, 1, 0, 0, 0, LocalOffset);
                q.CapturedTo = q.CapturedFrom.Value.AddMonths(1).AddTicks(-1);
            }
            else
            {
                q.CapturedFrom = new DateTimeOffset(year, 1, 1, 0, 0, 0, LocalOffset);
                q.CapturedTo = new DateTimeOffset(year, 12, 31, 23, 59, 59, LocalOffset);
            }
        }

        var pp = PostProcessGroup.SelectedIds.FirstOrDefault();
        if (pp is not null) q.PostProcess = Vocabularies.ParsePostProcess(pp);

        var rawJpg = RawJpgGroup.SelectedIds.FirstOrDefault();
        if (rawJpg == "raw") q.IsRaw = true;
        else if (rawJpg == "jpg") q.IsRaw = false;

        var log = LogGroup.SelectedIds.FirstOrDefault();
        if (log == "log") q.IsLog = true;
        else if (log == "nonlog") q.IsLog = false;

        if (OnlyRaw) q.IsRaw = true;
        if (OnlyLog) q.IsLog = true;
        if (OnlyColored) q.Colored = true;
        if (OnlyUncolored) q.Colored = false;

        return q;
    }

    private static TimeSpan LocalOffset => TimeZoneInfo.Local.BaseUtcOffset;

    /// <summary>分面计数用：只保留文本，不叠加维度筛选，保证各维度计数稳定可比。</summary>
    private AssetQuery BuildFacetQuery()
    {
        var query = new AssetQuery();
        ApplyTempLibraryScope(query);
        ApplyTextAndVisualSearch(query);
        // 分库模式：分面计数也只统计当前库里的类型，避免照片库显示"视频 646"
        if (Scope != LibraryScope.All) LibraryScopeRules.Apply(query, Scope);
        return query;
    }

    // ==================================================================================
    //  分面 → 侧栏
    // ==================================================================================
    private void BuildInitialOptions()
    {
        foreach (var g in Groups)
        {
            if (g.Options.Count > 0) continue;
            switch (g.Kind)
            {
                case FilterGroupKind.Kind:
                    g.ResetOptions(new[]
                    {
                        ("Image", "图片", 0), ("Video", "视频", 0), ("Audio", "音频", 0),
                    });
                    break;
                case FilterGroupKind.PostProcess:
                    g.ResetOptions(new[]
                    {
                        ("processed", "已调色", 0), ("unprocessed", "未调色", 0), ("unknown", "未标记", 0),
                    });
                    break;
                case FilterGroupKind.RawJpg:
                    g.ResetOptions(new[] { ("raw", "仅 RAW", 0), ("jpg", "仅 JPG", 0) });
                    break;
                case FilterGroupKind.Log:
                    g.ResetOptions(new[] { ("log", "Log 素材", 0), ("nonlog", "非 Log", 0) });
                    break;
                case FilterGroupKind.Month:
                    g.ResetOptions(Enumerable.Range(1, 12).Select(m => ($"{m}", $"{m} 月", 0)));
                    foreach (var o in g.Options) o.IsEnabled = false;
                    break;
            }
        }
    }

    /// <summary>每个自定义类别维度生成一个筛选分组；维度消失（值全清空）时移除分组。</summary>
    private void SyncCustomGroups(IReadOnlyDictionary<string, Dictionary<string, int>> byCustom)
    {
        var existing = Groups.Where(g => g.Kind == FilterGroupKind.Custom).ToList();

        // 移除已经没有数据的维度
        foreach (var group in existing)
        {
            if (byCustom.ContainsKey(group.Title)) continue;
            Groups.Remove(group);
        }

        foreach (var (dimension, values) in byCustom.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var group = Groups.FirstOrDefault(g => g.Kind == FilterGroupKind.Custom && g.Title == dimension);
            if (group is null)
            {
                group = new FilterGroupViewModel(FilterGroupKind.Custom, dimension, true);
                group.SelectionChanged += OnGroupSelectionChanged;
                Groups.Add(group);
            }
            SyncOptions(group, values, static key => key);
        }
    }

    /// <summary>
    /// 按最新分面计数同步一个筛选组的可选值：集合变了就重建（保留已选状态），
    /// 只是计数变了就原地更新。空的组会由 <c>GroupVisibility</c> 隐藏。
    /// </summary>
    private static void SyncOptions(
        FilterGroupViewModel group,
        IReadOnlyDictionary<string, int> counts,
        Func<string, string> display,
        int unsetCount = 0,
        bool descendingKeys = false,
        string unsetDisplay = "未填写")
    {
        var ordered = counts.Where(kv => kv.Value > 0)
            .OrderByDescending(kv => kv.Value);
        if (descendingKeys) ordered = counts.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Key, StringComparer.Ordinal);

        var target = ordered
            .Select(kv => (Id: kv.Key, Display: display(kv.Key), Count: kv.Value))
            .ToList();

        if (unsetCount > 0)
            target.Add((Id: "__unset__", Display: unsetDisplay, Count: unsetCount));

        var currentIds = group.Options.Select(o => o.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        var targetIds = target.Select(t => t.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        bool sameSet = currentIds.SequenceEqual(targetIds, StringComparer.Ordinal);

        if (!sameSet)
            group.ResetOptions(target.Select(t => (t.Id, t.Display, t.Count)));
        else
            group.UpdateCounts(target.ToDictionary(t => t.Id, t => t.Count, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>打开某个影像合集（= 只选这个合集筛选）。</summary>
    public void OpenCollection(string collectionId)
    {
        if (string.IsNullOrWhiteSpace(collectionId)) return;
        _suppressRefresh = true;
        try
        {
            foreach (var o in CollectionGroup.Options)
                o.SetSelectedSilently(string.Equals(o.Id, collectionId, StringComparison.Ordinal));
        }
        finally { _suppressRefresh = false; }
        RequestRefresh(immediate: true);
    }

    /// <summary>打开某个合并组（= 选中该组合集筛选）。</summary>
    public void OpenMergeGroup(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId)) return;
        // 打开之前记住"上一步"；已经在看这个组就不重复压栈
        if (!MergeGroupGroup.SelectedIds.Contains(groupId)) PushViewState();
        _suppressRefresh = true;
        try
        {
            foreach (var o in MergeGroupGroup.Options)
                o.SetSelectedSilently(string.Equals(o.Id, groupId, StringComparison.Ordinal));
        }
        finally { _suppressRefresh = false; }
        RequestRefresh(immediate: true);
    }

    /// <summary>
    /// 网格折叠：合并组里的成员只出现一张卡片（封面 + 数量）。
    /// 正在按"合并组"筛选时不折叠，方便逐张查看/设封面。
    /// </summary>
    private async Task<List<AssetCardItem>> BuildDisplayItemsAsync(
        IReadOnlyList<MediaAsset> items, CancellationToken ct, HashSet<string>? collapsedGroups = null)
    {
        var cards = new List<AssetCardItem>(items.Count);
        if (items.Count == 0) return cards;

        var collapse = !MergeGroupGroup.HasSelection;
        if (!collapse || MergeGroups.Count == 0)
        {
            foreach (var a in items) cards.Add(new AssetCardItem(a));
            return cards;
        }

        IReadOnlyDictionary<string, string> membership;
        try
        {
            membership = await AppServices.Store.GetMergeMembershipAsync(items.Select(a => a.Id), ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn("读取合并组成员失败", ex);
            foreach (var a in items) cards.Add(new AssetCardItem(a));
            return cards;
        }

        if (membership.Count == 0)
        {
            foreach (var a in items) cards.Add(new AssetCardItem(a));
            return cards;
        }

        var groups = MergeGroups.ToDictionary(g => g.Id, g => g, StringComparer.Ordinal);
        var covers = new Dictionary<string, MediaAsset>(StringComparer.Ordinal);
        var coverIds = groups.Values
            .Where(g => !string.IsNullOrEmpty(g.CoverAssetId))
            .Select(g => g.CoverAssetId!)
            .Distinct()
            .ToList();
        if (coverIds.Count > 0)
        {
            try
            {
                foreach (var cover in await AppServices.Store.GetByIdsAsync(coverIds, ct))
                    covers[cover.Id] = cover;
            }
            catch (Exception ex) { Log.Warn("读取合并组封面失败", ex); }
        }

        var placed = collapsedGroups ?? new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in items)
        {
            if (!membership.TryGetValue(asset.Id, out var groupId) || !groups.TryGetValue(groupId, out var group))
            {
                cards.Add(new AssetCardItem(asset));
                continue;
            }
            if (!placed.Add(groupId)) continue;   // 同组只留一张

            // 组卡片显示封面素材（没有封面或封面不在当前页时用组内第一张）
            var coverAsset = group.CoverAssetId is { Length: > 0 } cid && covers.TryGetValue(cid, out var cov) ? cov : asset;
            var card = new AssetCardItem(coverAsset);
            card.ApplyMergeGroup(group);
            cards.Add(card);
        }
        return cards;
    }

    /// <summary>
    /// 媒体类型分组的可见性：分库模式下照片库/视频库已经限定了类型，这个分组就是多余的，整组隐藏；
    /// 不分库（单个素材库）时恢复图片/视频/音频三个选项。
    /// </summary>
    private void SyncKindGroupForScope(FacetCounts facets)
    {
        if (Scope == LibraryScope.All)
        {
            if (KindGroup.Options.Count == 0)
            {
                KindGroup.ResetOptions(new[]
                {
                    ("Image", "图片", 0), ("Video", "视频", 0), ("Audio", "音频", 0),
                });
            }
            KindGroup.UpdateCounts(facets.ByKind);
            return;
        }

        if (KindGroup.Options.Count > 0)
        {
            KindGroup.ClearSilently();
            KindGroup.IsExpanded = false;
            KindGroup.ResetOptions(Array.Empty<(string Id, string Display, int Count)>());
        }
    }

    private void ApplyFacets(FacetCounts facets)
    {
        _suppressRefresh = true;
        try
        {
            SyncKindGroupForScope(facets);

            // 关键：可选值不是"只建一次"，而是每次按最新计数同步 ——
            // 否则启动时库还是空的（或还没跑 AI 分类），之后新出现的主题/城市/设备
            // 永远不会进到筛选面板里（表现为"拍摄主题不能筛选"）。
            SyncOptions(FormatGroup, facets.ByFormat, static key => key);
            SyncOptions(DeviceGroup, facets.ByDevice, key => AppServices.DeviceAlias(key));
            var collectionNames = Collections.ToDictionary(c => c.Id, c => c.DisplayName, StringComparer.Ordinal);
            var collectionCounts = facets.ByCollection
                .Where(kv => collectionNames.ContainsKey(kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            Log.Info($"[collections] 合集 {Collections.Count} 个，分面 {facets.ByCollection.Count} 个，未加入 {facets.CollectionUnsetCount}");
            var mergeNames = MergeGroups.ToDictionary(g => g.Id, g => g.DisplayName, StringComparer.Ordinal);
            var mergeCounts = facets.ByMergeGroup
                .Where(kv => mergeNames.ContainsKey(kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            SyncOptions(MergeGroupGroup, mergeCounts, key => mergeNames[key]);
            RefreshCollectionBanner(facets);
            RefreshMergeGroupBanner(facets);
            SyncOptions(CollectionGroup, collectionCounts, key => collectionNames[key],
                unsetCount: facets.CollectionUnsetCount, unsetDisplay: "未加入合集");
            Log.Info($"[collections] group options={CollectionGroup.Options.Count}, vis={CollectionGroup.GroupVisibility}");
            var frequent = DeviceNames.Frequent(facets.ByDevice);
            SyncOptions(FrequentDeviceGroup, frequent.ToDictionary(kv => kv.Key, kv => kv.Value),
                key => AppServices.DeviceAlias(key));
            if (facets.ByPlace.Count > 0)
                CityGroup.SetPlaceFacets(facets.ByPlace);
            else
                SyncOptions(CityGroup, facets.ByCity, static key => key,
                    unsetCount: facets.CityUnsetCount, unsetDisplay: "未分类");
            SyncOptions(FolderGroup, facets.ByFolder, static key => key, descendingKeys: false);
            SyncOptions(YearGroup, facets.ByYear, static key => key, descendingKeys: true);
            SyncOptions(ThemeGroup, facets.ByTheme, key => Vocabularies.ThemeDisplay(key, "zh-CN"),
                unsetCount: facets.ThemeUnsetCount);
            SyncOptions(ToneGroup, facets.ByTone, key => Vocabularies.ToneDisplay(key, "zh-CN"),
                unsetCount: facets.ToneUnsetCount);

            // 只有库里真有"来自云同步"的素材时才显示这个筛选组（避免给纯本地用户塞一个空维度）
            if (facets.ByOrigin.Count > 0 || OriginGroup.Options.Count > 0 ||
                AppServices.Settings.Current.CloudTargets.Count > 0)
                SyncOptions(OriginGroup, facets.ByOrigin, static key => key,
                    unsetCount: facets.OriginUnsetCount, unsetDisplay: "本地文件");

            SyncCustomGroups(facets.ByCustom);

            PostProcessGroup.UpdateCounts(facets.ByPostProcess);

            int images = facets.ByKind.TryGetValue(nameof(MediaKind.Image), out var im) ? im : 0;
            RawJpgGroup.SetOptionCount("raw", facets.RawCount);
            RawJpgGroup.SetOptionCount("jpg", Math.Max(0, images - facets.RawCount));

            int videos = facets.ByKind.TryGetValue(nameof(MediaKind.Video), out var vd) ? vd : 0;
            LogGroup.SetOptionCount("log", facets.LogCount);
            LogGroup.SetOptionCount("nonlog", Math.Max(0, videos - facets.LogCount));

            // 月份只有在选了年份时才有意义，计数按当前年份现算。
            var yearId = YearGroup.SelectedIds.FirstOrDefault();
            MonthGroup.SetOptionsEnabled(yearId is not null);
            if (yearId is not null) _ = RefreshMonthCountsAsync(yearId);
        }
        finally
        {
            _suppressRefresh = false;
        }
    }

    private async Task RefreshMonthCountsAsync(string yearId)
    {
        if (!int.TryParse(yearId, out var year)) return;
        try
        {
            for (int m = 1; m <= 12; m++)
            {
                var q = BuildFacetQuery();
                q.CapturedFrom = new DateTimeOffset(year, m, 1, 0, 0, 0, LocalOffset);
                q.CapturedTo = q.CapturedFrom.Value.AddMonths(1).AddTicks(-1);
                var count = await AppServices.Store.CountAsync(q);
                MonthGroup.SetOptionCount($"{m}", count);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"计算月份计数失败：{ex.Message}");
        }
    }

    // ==================================================================================
    //  交互
    // ==================================================================================
    private void OnGroupSelectionChanged(object? sender, EventArgs e)
    {
        UpdateKindChipVisibility();
        if (_suppressRefresh) return;
        OnFilterChanged();
    }

    /// <summary>
    /// 媒体类型只选了"视频"时隐藏「只看 RAW」（并清掉已勾选的 RAW 条件），
    /// 只选了"图片"时隐藏「只看 Log」，避免出现必然 0 条的组合。
    /// </summary>
    private void UpdateKindChipVisibility()
    {
        var selected = KindGroup.SelectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool onlyVideo = selected.Count == 1 && selected.Contains(nameof(MediaKind.Video));
        bool onlyImage = selected.Count == 1 && selected.Contains(nameof(MediaKind.Image));

        RawChipVisibility = onlyVideo ? Visibility.Collapsed : Visibility.Visible;
        LogChipVisibility = onlyImage ? Visibility.Collapsed : Visibility.Visible;

        if (RawChipVisibility == Visibility.Collapsed && OnlyRaw) OnlyRaw = false;
        if (LogChipVisibility == Visibility.Collapsed && OnlyLog) OnlyLog = false;
    }

    private void OnFilterChanged()
    {
        // 年份被取消时，月份选择必须一并清掉，否则会带着"某年某月"的幽灵条件查询。
        if (!YearGroup.HasSelection) MonthGroup.ClearSilently();
        MonthGroup.SetOptionsEnabled(YearGroup.HasSelection);

        UpdateActiveFilterSummary();
        RequestRefresh();
    }

    public void ClearAllFilters()
    {
        _suppressRefresh = true;
        foreach (var g in Groups) g.Clear();
        _suppressRefresh = false;
        OnlyRaw = false;
        OnlyLog = false;
        SearchText = "";
        UpdateActiveFilterSummary();
        RequestRefresh(immediate: true);
    }

    public void SetSort(string sortKey, bool? descending = null)
    {
        if (SortKey == sortKey && (descending is null || Descending == descending.Value)) return;
        SortKey = sortKey;
        if (descending.HasValue) Descending = descending.Value;
        RequestRefresh(immediate: true);
    }

    public void ToggleSortDirection()
    {
        Descending = !Descending;
        RequestRefresh(immediate: true);
    }

    public void SetSearch(string? text)
    {
        var value = text ?? "";
        if (SearchText == value) return;
        SearchText = value;
        UpdateActiveFilterSummary();
        RequestRefresh();
    }

    partial void OnOnlyRawChanged(bool value) => OnQuickFilterChanged();
    partial void OnOnlyLogChanged(bool value) => OnQuickFilterChanged();

    partial void OnOnlyColoredChanged(bool value)
    {
        if (value && OnlyUncolored) OnlyUncolored = false;
        OnQuickFilterChanged();
    }

    partial void OnOnlyUncoloredChanged(bool value)
    {
        if (value && OnlyColored) OnlyColored = false;
        OnQuickFilterChanged();
    }

    private void OnQuickFilterChanged()
    {
        if (_suppressRefresh) return;
        UpdateActiveFilterSummary();
        RequestRefresh();
    }

    private void UpdateActiveFilterSummary()
    {
        var parts = new List<string>();
        foreach (var g in Groups)
            if (g.HasSelection) parts.Add($"{g.Title}: {g.SelectionText}");
        if (OnlyRaw) parts.Add("只看 RAW");
        if (OnlyLog) parts.Add("只看 Log");
        if (OnlyUncolored) parts.Add("只看未调色");
        if (OnlyColored) parts.Add("只看已调色");
        if (!string.IsNullOrWhiteSpace(SearchText)) parts.Add($"搜索: {SearchText}");

        ActiveFilterSummary = string.Join("   ·   ", parts);
        ActiveFilterSummaryVisibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateResultText()
    {
        var text = FilteredCount == TotalCount
            ? $"共 {TotalCount} 张素材"
            : $"筛选出 {FilteredCount} / {TotalCount} 张";
        ResultText = Scope == LibraryScope.All ? text : $"{ScopeTitle} · {text}";
    }

    private void UpdateEmptyState()
    {
        var show = Items.Count == 0;
        EmptyBusy = show && IsLoading;
        EmptyVisibility = show ? Visibility.Visible : Visibility.Collapsed;
        OnPropertyChanged(nameof(EmptyActionVisibility));
        OnPropertyChanged(nameof(EmptyClearVisibility));
        OnPropertyChanged(nameof(EmptyActionText));
        if (!show) return;

        if (EmptyBusy)
        {
            EmptyTitle = "正在加载素材…";
            EmptyCaption = "首次加载或刷新需要一点时间，请稍候。";
            return;
        }

        if (TotalCount == 0)
        {
            EmptyTitle = IsDemoMode ? "演示库为空" : "还没有素材";
            EmptyCaption = "选择一个媒体库文件夹，开始扫描并整理你的素材。";
        }
        else
        {
            EmptyTitle = "没有符合条件的素材";
            EmptyCaption = "试着减少筛选条件，或清空筛选看看全部素材。";
        }
    }

    // ==================================================================================
    //  选择
    // ==================================================================================
    public void SetSelection(IReadOnlyList<AssetCardItem> selected, bool keepBulk = false)
    {
        if (!keepBulk) ClearBulkSelection();
        SelectedItems = selected;
        // HashSet 匹配：框选每次移动都会调用，不能 List.Contains 做 O(n²)
        var set = new HashSet<AssetCardItem>(selected);
        foreach (var item in Items)
        {
            var isSelected = set.Contains(item);
            if (item.IsSelected != isSelected) item.IsSelected = isSelected;
        }

        SelectionCount = selected.Count;
        SelectionText = selected.Count > 0 ? $"已选 {selected.Count} 张" : "";
        SelectionVisibility = selected.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var primary = selected.Count > 0 ? selected[^1] : null;
        var asset = primary?.Asset;
        if (!ReferenceEquals(asset, PrimaryAsset))
        {
            PrimaryAsset = asset;
            PrimaryAssetChanged?.Invoke(this, asset);
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearSelectionInternal()
    {
        foreach (var item in Items) item.IsSelected = false;
        SelectionCount = 0;
        SelectionText = "";
        SelectionVisibility = Visibility.Collapsed;
        if (PrimaryAsset is not null)
        {
            PrimaryAsset = null;
            PrimaryAssetChanged?.Invoke(this, null);
        }
    }

    /// <summary>单条素材被就地修改（评分/色标/分类）后刷新卡片。</summary>
    public void UpdateAsset(MediaAsset asset)
    {
        foreach (var item in Items)
        {
            if (item.Id == asset.Id)
            {
                item.UpdateAsset(asset);
                break;
            }
        }
        if (PrimaryAsset?.Id == asset.Id)
        {
            PrimaryAsset = asset;
            PrimaryAssetChanged?.Invoke(this, asset);
        }
    }
}