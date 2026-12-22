using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using StjMediaViewer.App.Services;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Scanning;
using StjMediaViewer.Core.Util;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 素材库主页面：左侧筛选栏 + 中间虚拟化网格 + 右侧检视面板。
/// 状态全部放在 <see cref="LibraryViewModel.Shared"/> 里（换皮肤会重建页面），
/// 页面只负责把 UI 事件翻译成 ViewModel 调用。
/// </summary>
/// <summary>一个标签页：保存筛选/搜索快照，切换时整体恢复。</summary>
public sealed class MediaTabItem : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private string _title = "";
    private bool _isActive;
    private Microsoft.UI.Xaml.Media.Brush _background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);

    public string Title
    {
        get => _title;
        set { _title = value; PropertyChanged?.Invoke(this, new(nameof(Title))); }
    }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            PropertyChanged?.Invoke(this, new(nameof(IsActive)));
            PropertyChanged?.Invoke(this, new(nameof(ActiveVisibility)));
            PropertyChanged?.Invoke(this, new(nameof(ActiveBackground)));
            PropertyChanged?.Invoke(this, new(nameof(TabSurface)));
        }
    }

    public Microsoft.UI.Xaml.Visibility ActiveVisibility =>
        _isActive ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>选中态用强调色浅底，未选中用普通控件底色（标签栏与工具控件统一外观）。</summary>
    public Microsoft.UI.Xaml.Media.Brush ActiveBackground
    {
        get
        {
            try
            {
                var key = _isActive ? "AccentSubtleBrush" : "AppSurfaceAltBrush";
                if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Microsoft.UI.Xaml.Media.Brush brush)
                    return brush;
            }
            catch { }
            return new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    public Microsoft.UI.Xaml.Media.Brush Background
    {
        get => _background;
        private set { _background = value; PropertyChanged?.Invoke(this, new(nameof(Background))); }
    }

    public Guid Id { get; } = Guid.NewGuid();

    private double _width = double.NaN;   // NaN = 自适应内容宽度
    public double Width
    {
        get => _width;
        set { _width = double.IsNaN(value) ? double.NaN : Math.Clamp(value, 90, 520); PropertyChanged?.Invoke(this, new(nameof(Width))); }
    }

    private Microsoft.UI.Xaml.Visibility _closeVisibility = Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility CloseVisibility
    {
        get => _closeVisibility;
        set { _closeVisibility = value; PropertyChanged?.Invoke(this, new(nameof(CloseVisibility))); }
    }

    private string _fullTitle = "所有素材";
    public string FullTitle
    {
        get => _fullTitle;
        set { _fullTitle = value; PropertyChanged?.Invoke(this, new(nameof(FullTitle))); }
    }

    public LibraryViewModel.LibraryViewState State { get; set; } = null!;

    private string? _tempLibraryId;

    /// <summary>临时素材库根 id（非空 = 这张标签页是导卡临时库，用暖色区分）。</summary>
    public string? TempLibraryId
    {
        get => _tempLibraryId;
        set
        {
            _tempLibraryId = value;
            PropertyChanged?.Invoke(this, new(nameof(TempLibraryId)));
            PropertyChanged?.Invoke(this, new(nameof(IsTemp)));
            PropertyChanged?.Invoke(this, new(nameof(TempVisibility)));
            PropertyChanged?.Invoke(this, new(nameof(TabSurface)));
        }
    }

    public bool IsTemp => !string.IsNullOrWhiteSpace(_tempLibraryId);

    public Microsoft.UI.Xaml.Visibility TempVisibility =>
        IsTemp ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>标签页底色：临时库用暖橙色（选中更深），普通标签页沿用强调色浅底 / 控件底色。</summary>
    public Microsoft.UI.Xaml.Media.Brush TabSurface
    {
        get
        {
            if (IsTemp)
            {
                var alpha = _isActive ? (byte)0x4D : (byte)0x1F;
                return new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Windows.UI.Color.FromArgb(alpha, 0xFF, 0x9E, 0x2C));
            }
            return ActiveBackground;
        }
    }
}

public sealed partial class LibraryPage : Page
{
    private static string _density = "medium";
    private static bool _inspectorVisible = true;

    /// <summary>跨页请求：素材库页初始化时打开某个临时库标签页（ShellPage.OpenTempLibrary 设置）。</summary>
    internal static string? PendingTempLibraryId;
    internal static string? PendingTempLibraryTitle;

    private bool _eventsAttached;
    private bool _initializedOnce;
    private ScrollViewer? _listScrollViewer;
    private readonly List<ScrollViewer> _trackedScrollViewers = new();

    /// <summary>标签页集合（默认「所有素材」）。</summary>
    public ObservableCollection<MediaTabItem> Tabs { get; } = new();

    private MediaTabItem? _activeTab;

    public LibraryPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ApplyDemoFilterFocus();
        // 首屏加载完成后再预取：此时 Items 才是完整的一页
    }

    /// <summary>空格快速预览（类似 macOS Quick Look）：打开/关闭当前选中素材的预览层。</summary>
    public bool TryQuickLook()
    {
        var shell = ShellPage.Current;
        if (shell is null) return false;

        // 正在输入时不抢空格
        if (FocusManager.GetFocusedElement() is TextBox or PasswordBox or RichEditBox or ComboBox) return false;

        if (shell.IsPreviewOpen)
        {
            shell.ClosePreview();
            return true;
        }
        if (shell.IsQuickLookOpen)
        {
            shell.ToggleQuickLook(default!);
            return true;
        }

        if (AssetList.SelectedItem is not AssetCardItem item)
        {
            AppEvents.SetStatus("先用鼠标选中一个素材，再按空格快速预览");
            return false;
        }

        var list = ViewModel.Items.Select(i => i.Asset).ToList();
        if (list.Count == 0) return false;
        var index = Math.Max(0, list.FindIndex(a => a.Id == item.Asset.Id));
        shell.ToggleQuickLook(item.Asset);
        return true;
    }

    public void FocusGrid()
    {
        try { AssetList.Focus(FocusState.Programmatic); } catch { }
    }

    public LibraryViewModel ViewModel => LibraryViewModel.Shared;

    // ==================================================================================
    //  生命周期
    // ==================================================================================
    /// <summary>侧边栏切到照片库 / 视频库时调用：只改范围，不重建整页。</summary>
    public void ApplyNavScope(string viewId)
    {
        var scope = LibraryScopeRules.FromViewId(viewId);
        if (ViewModel.Scope == scope) return;
        ViewModel.SetScope(scope);
        // 换库时网格轻微淡入，避免列表"啪"地换成另一批素材
        PageLayout.FadeIn(AssetList, 180);
    }

    /// <summary>截图验收用：建一个空临时素材库并打开它的标签页。</summary>
    private async Task DemoTempTabAsync()
    {
        try
        {
            await Task.Delay(1500);
            var info = await AppServices.TempLibraries.CreateAsync();
            OpenTempLibraryTab(info.Id, info.Name);
            Log.Info($"[demo] temp tab opened {info.Id} items={ViewModel.Items.Count} visible={ImportTempButton.Visibility}");
            AppEvents.SetStatus($"临时库标签页：{info.Name}（{info.RootPath}）");
        }
        catch (Exception ex)
        {
            Log.Warn("[demo] temp tab failed", ex);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Environment.GetEnvironmentVariable("STJ_DEMO_ORIGIN_FILTER") == "1")
            _ = DemoOriginAsync();
        if (Environment.GetEnvironmentVariable("STJ_DEMO_TEMP_TAB") == "1")
            _ = DemoTempTabAsync();

        AttachEvents();
        InitializeTabsIfNeeded();
        ViewModel.PropertyChanged += OnViewModelPropertyChangedForTabs;
        _density = DensityFromSettings();
        AppEvents.DensityChanged += OnDensityChangedExternal;
        ApplyDensity(_density);
        SplitRawMenuItem.IsChecked = ViewModel.ShowGroupCopies;
        VisualSearchMenuItem.IsChecked = ViewModel.VisualSearchEnabled;
        // 首次布局后按当前窗口尺寸决定三栏开合（之前用固定 true，会在窄窗口把检视面板顶出来）
        ApplyResponsiveLayout(WindowWidth);

        // 验收用：STJ_DEMO_VISUAL_SEARCH=<词> 打开画面搜索并检索，把命中条数写日志
        var demoVisual = Environment.GetEnvironmentVariable("STJ_DEMO_VISUAL_SEARCH");
        if (!string.IsNullOrEmpty(demoVisual))
        {
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    await Task.Delay(2500);
                    Log.Info("演示：开始画面搜索验收");
                    ViewModel.VisualSearchEnabled = true;
                    await Task.Delay(600);
                    Log.Info($"演示：开关={ViewModel.VisualSearchEnabled} 模型就绪={VisualSearchService.IsModelReady} 索引={VisualSearchService.IndexedCount}");
                    ShellViewModel.Shared.SearchText = demoVisual;
                    Log.Info("演示：已写入搜索词，等待结果");
                    await Task.Delay(6000);
                    var names = string.Join(", ", ViewModel.Items.Take(5).Select(i => i.Asset.FileName));
                    Log.Info($"演示：画面搜索「{demoVisual}」→ {ViewModel.Items.Count} 条；前几条：{names}");
                }
                catch (Exception ex)
                {
                    Log.Warn("演示：画面搜索验收失败", ex);
                }
            });
        }

        // 截图用：STJ_DEMO_OPEN_VIEW_MENU=1 自动展开「显示」菜单，检查菜单项样式与新增开关
        if (Environment.GetEnvironmentVariable("STJ_DEMO_OPEN_VIEW_MENU") == "1")
        {
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(1500);
                try { ViewMenuButton.Flyout?.ShowAt(ViewMenuButton); }
                catch (Exception ex) { Log.Warn("演示：展开显示菜单失败", ex); }
            });
        }

        if (!_initializedOnce)
        {
            _initializedOnce = true;
            SortBox.SelectedIndex = 0;
            SortOrderText.Text = ViewModel.Descending ? "降序" : "升序";
            SortAscMenuItem.IsChecked = !ViewModel.Descending;
            SortDescMenuItem.IsChecked = ViewModel.Descending;
            // 按侧边栏进入的是照片库还是视频库，先锁定媒体类型范围
            ViewModel.SetScope(LibraryScopeRules.FromViewId(ShellViewModel.Shared.SelectedNavId));
            if (ViewModel.Items.Count == 0) ViewModel.Initialize();
        }

        InspectorViewModel.Shared.Show(ViewModel.PrimaryAsset);
        UpdateShellCounts();
        _ = CheckLibraryAvailabilityAsync();
        if (Environment.GetEnvironmentVariable("STJ_DEMO_ONLY_RAW") == "1")
            ViewModel.OnlyRaw = true;

        // 截图用：STJ_DEMO_MERGE_FILTER=1 展开「合并组」分组并滚到它
        if (Environment.GetEnvironmentVariable("STJ_DEMO_MERGE_FILTER") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2600);
                DispatcherQueue.TryEnqueue(() =>
                {
                    ViewModel.FrequentDeviceGroup.IsExpanded = false;
                    ViewModel.DeviceGroup.IsExpanded = false;
                    ViewModel.CollectionGroup.IsExpanded = false;
                    ViewModel.MergeGroupGroup.IsExpanded = true;
                    FilterScroll.ChangeView(null, 300, null, true);
                });
            });
        }

        // 截图用：STJ_DEMO_DELETE_REJECTS=1 点开「删除废片」确认框（不真的执行）
        if (Environment.GetEnvironmentVariable("STJ_DEMO_DELETE_REJECTS") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2500);
                DispatcherQueue.TryEnqueue(() => DeleteRejects_Click(this, new RoutedEventArgs()));
            });
        }

        // 截图用：STJ_DEMO_COLLECTION_OPEN=1 打开第一个影像合集（看合集横幅）
        //          =meta 打开后顺便看元数据；=batch 打开后进批量编辑
        var collectionDemo = Environment.GetEnvironmentVariable("STJ_DEMO_COLLECTION_OPEN");
        if (!string.IsNullOrEmpty(collectionDemo))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2600);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    await ViewModel.RefreshCollectionsAsync();
                    var first = ViewModel.Collections.FirstOrDefault();
                    if (first is null) return;
                    ViewModel.OpenCollection(first.Id);
                    await Task.Delay(1500);
                    if (collectionDemo == "meta") CollectionMetadata_Click(this, new RoutedEventArgs());
                    else if (collectionDemo == "batch") CollectionBatchEdit_Click(this, new RoutedEventArgs());
                });
            });
        }

        // 截图用：STJ_DEMO_COLLECTION_FILTER=1 展开「影像合集」分组并滚到它
        if (Environment.GetEnvironmentVariable("STJ_DEMO_COLLECTION_FILTER") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2600);
                DispatcherQueue.TryEnqueue(() =>
                {
                    ViewModel.FrequentDeviceGroup.IsExpanded = false;
                    ViewModel.DeviceGroup.IsExpanded = false;
                    ViewModel.CollectionGroup.IsExpanded = true;
                    FilterScroll.ChangeView(null, 300, null, true);
                });
            });
        }

        // 截图用：STJ_DEMO_MERGE_DIALOG=1 打开"合并为大文件夹"对话框（带 4 张选中素材）
        if (Environment.GetEnvironmentVariable("STJ_DEMO_MERGE_DIALOG") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2800);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    var pick = ViewModel.Items.Take(4).ToList();
                    if (pick.Count > 0) ViewModel.SetSelection(pick);
                    await ShowMergeGroupsDialogAsync(pick.Select(p => p.Asset).ToList());
                });
            });
        }

        // 截图用：STJ_DEMO_COLLECTIONS=1 打开影像合集对话框（带 3 张选中素材）
        if (Environment.GetEnvironmentVariable("STJ_DEMO_COLLECTIONS") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2800);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    var pick = ViewModel.Items.Take(3).ToList();
                    if (pick.Count > 0) ViewModel.SetSelection(pick);
                    await ShowCollectionsDialogAsync(pick.Select(p => p.Asset).ToList());
                });
            });
        }

        // 截图用：STJ_DEMO_FILTER_CITY=1 展开"拍摄地点"分组（看国家层级）；
        // STJ_DEMO_PLACE_STEP=1/2 依次自动点选第一个国家 / 第一个省份，验证逐级下钻。
        var demoPlaceStep = Environment.GetEnvironmentVariable("STJ_DEMO_PLACE_STEP");
        if (Environment.GetEnvironmentVariable("STJ_DEMO_FILTER_CITY") == "1" || !string.IsNullOrEmpty(demoPlaceStep))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2600);
                DispatcherQueue.TryEnqueue(() =>
                {
                    foreach (var g in ViewModel.Groups) if (g != ViewModel.CityGroup) g.IsExpanded = false;
                    ViewModel.CityGroup.IsExpanded = true;
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(600);
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            var sv = FindDescendant<ScrollViewer>(FilterHost);
                            sv?.ChangeView(null, sv.ScrollableHeight, null, true);
                            if (!string.IsNullOrEmpty(demoPlaceStep))
                            {
                                for (int step = 0; step < (demoPlaceStep == "2" ? 2 : 1); step++)
                                {
                                    var opt = ViewModel.CityGroup.Options.FirstOrDefault(o => o.Id != "__unset__") ?? ViewModel.CityGroup.Options.FirstOrDefault();
                                    if (opt is not null) ViewModel.CityGroup.ActivatePlaceOption(opt);
                                }
                                Core.Util.Log.Info($"[demo-place] country={ViewModel.CityGroup.PlaceCountry} province={ViewModel.CityGroup.PlaceProvince} city={ViewModel.CityGroup.PlaceCity} levelOptions={string.Join(",", ViewModel.CityGroup.Options.Select(o => o.Id + ":" + o.Count))}");
                            }
                        });
                    });
                });
            });
        }

        // 验收用：STJ_DEMO_SCROLL_STRESS=1 快速滚动网格，压测缩略图（复现一次性渲染几百张的崩溃场景）
        if (Environment.GetEnvironmentVariable("STJ_DEMO_SCROLL_STRESS") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3500);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    for (int i = 0; i < 40 && ViewModel.IsLoading; i++) await Task.Delay(250);
                    var scroller = FindDescendant<ScrollViewer>(AssetList);
                    if (scroller is null) { Core.Util.Log.Warn("[stress] 找不到滚动容器"); return; }
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < 60; i++)
                    {
                        var offset = i % 2 == 0 ? i * 900 : Math.Max(0, (59 - i) * 900);
                        scroller.ChangeView(null, offset, null, true);
                        await Task.Delay(90);
                    }
                    Core.Util.Log.Info($"[stress] scroll done elapsed={sw.ElapsedMilliseconds}ms items={ViewModel.Items.Count} " +
                                       $"thumbCache={AppServices.Thumbs.GetType().Name}");
                    EndMarquee();
                });
            });
        }

        // 验收用：STJ_DEMO_SELECTALL=1 点「全选」：全部页加载 + 全选，检查有没有漏
        if (Environment.GetEnvironmentVariable("STJ_DEMO_SELECTALL") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3200);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    for (int i = 0; i < 40 && ViewModel.IsLoading; i++) await Task.Delay(250);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var (count, loadedAll) = await ViewModel.SelectAllAsync();
                    sw.Stop();
                    var targets = await ViewModel.ResolveOperationTargetsAsync();
                    Core.Util.Log.Info($"[selectall] loaded={ViewModel.Items.Count} filtered={ViewModel.FilteredCount} " +
                                       $"selected={count} all={loadedAll} batchTargets={targets.Count} elapsed={sw.ElapsedMilliseconds}ms");
                });
            });
        }

        // 验收用：STJ_DEMO_MARQUEE_EDGE=1 模拟"按住鼠标拖到列表下边缘"连续滚动框选
        if (Environment.GetEnvironmentVariable("STJ_DEMO_MARQUEE_EDGE") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3200);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    for (int i = 0; i < 40 && ViewModel.IsLoading; i++) await Task.Delay(250);
                    _marqueeActive = true;
                    _marqueeAdditive = false;
                    _marqueeBase.Clear(); _marqueeBaseSet.Clear(); _marqueeHits.Clear();
                    _marqueeStart = new Windows.Foundation.Point(420, 20);
                    _marqueePending = new Windows.Foundation.Point(900, 1400);
                    _marqueePendingListPoint = new Windows.Foundation.Point(600, AssetList.ActualHeight - 6);
                    ShowMarquee(new Windows.Foundation.Rect(420, 20, 480, 1380));
                    StartMarqueeAutoScroll();

                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    await Task.Delay(2500);
                    sw.Stop();
                    var offset = FindDescendant<ScrollViewer>(AssetList)?.VerticalOffset ?? -1;
                    Core.Util.Log.Info($"[marquee-edge] after2.5s selected={ViewModel.SelectedItems.Count} " +
                                       $"offset={offset:0} elapsed={sw.ElapsedMilliseconds}ms");
                    StopMarqueeAutoScroll();
                    EndMarquee();
                    _marqueeActive = false;
                    Core.Util.Log.Info($"[marquee-edge] released selected={ViewModel.SelectedItems.Count} list={AssetList.SelectedItems.Count}");
                });
            });
        }

        // 验收用：STJ_DEMO_MARQUEE_PERF=1 连续 40 帧框选，量一下每帧耗时
        if (Environment.GetEnvironmentVariable("STJ_DEMO_MARQUEE_PERF") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3200);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    for (int i = 0; i < 40 && ViewModel.IsLoading; i++) await Task.Delay(250);
                    _marqueeActive = true;
                    _marqueeAdditive = false;
                    _marqueeBase.Clear(); _marqueeBaseSet.Clear(); _marqueeHits.Clear();
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var frames = 0;
                    for (double y = 180; y <= 900; y += 18, frames++)
                    {
                        _marqueeStart = new Windows.Foundation.Point(380, 180);
                        ApplyMarqueeSelection(new Windows.Foundation.Rect(380, 180, 900, y - 180));
                        await Task.Delay(16);
                    }
                    sw.Stop();
                    Core.Util.Log.Info($"[marquee-perf] frames={frames} total={sw.ElapsedMilliseconds}ms avg={sw.ElapsedMilliseconds / Math.Max(1, frames)}ms selected={ViewModel.SelectedItems.Count}");
                    EndMarquee();
                    _marqueeActive = false;
                });
            });
        }

        // 截图用：STJ_DEMO_GROUP_BATCH=1 选中合并组封面 → 批量填写（验证组员被展开）
        if (Environment.GetEnvironmentVariable("STJ_DEMO_GROUP_BATCH") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3200);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    for (int i = 0; i < 40 && ViewModel.IsLoading; i++) await Task.Delay(250);
                    await ViewModel.RefreshMergeGroupsAsync();
                    var groupCard = ViewModel.Items.FirstOrDefault(i => i.IsMergeGroupCard);
                    if (groupCard is null) return;
                    ViewModel.SetSelection(new[] { groupCard });
                    BatchEdit_Click(this, new RoutedEventArgs());
                });
            });
        }

        // 验收用：STJ_DEMO_BATCH_TARGETS=1 先验证"全选=全部筛选结果"，再验证"合并组封面展开成组员"
        if (Environment.GetEnvironmentVariable("STJ_DEMO_BATCH_TARGETS") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3200);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    for (int i = 0; i < 40 && ViewModel.IsLoading; i++) await Task.Delay(250);

                    var selectedAll = await ViewModel.SelectAllFilteredAsync();
                    var expandedAll = await ViewModel.ResolveOperationTargetsAsync();
                    Core.Util.Log.Info($"[batch-targets] selectAll={selectedAll} filtered={ViewModel.FilteredCount} " +
                                       $"expanded={expandedAll.Count}");

                    // 找一张合并组封面卡片，单独选中后看展开结果
                    await ViewModel.RefreshMergeGroupsAsync();
                    var groupCard = ViewModel.Items.FirstOrDefault(i => i.IsMergeGroupCard);
                    if (groupCard is null) return;
                    ViewModel.SetSelection(new[] { groupCard });
                    var targets = await ViewModel.ResolveOperationTargetsAsync();
                    Core.Util.Log.Info($"[batch-targets] groupCard cover={groupCard.Asset?.FileName} " +
                                       $"groupSize={groupCard.MergeGroup?.AssetCount} expandedTargets={targets.Count}");
                });
            });
        }

        // 验收用：STJ_DEMO_MERGE_LOADMORE=1 合并组跨页时"加载更多"是否仍然只保留封面
        if (Environment.GetEnvironmentVariable("STJ_DEMO_MERGE_LOADMORE") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3200);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    await ViewModel.RefreshMergeGroupsAsync();
                    var group = ViewModel.MergeGroups.OrderByDescending(g => g.AssetCount).FirstOrDefault();
                    if (group is null) return;
                    var memberIds = (await AppServices.Store.GetMergeGroupAssetIdsAsync(group.Id)).ToHashSet(StringComparer.Ordinal);

                    void LogState(string label)
                    {
                        var leaked = ViewModel.Items.Count(i => i.MergeGroup is null && memberIds.Contains(i.Id));
                        var groupCards = ViewModel.Items.Count(i => i.MergeGroup?.Id == group.Id);
                        Core.Util.Log.Info($"[merge-loadmore] {label} items={ViewModel.Items.Count} groupCards={groupCards} leakedMembers={leaked} " +
                                           $"hasMore={ViewModel.HasMore} loading={ViewModel.IsLoading} filtered={ViewModel.FilteredCount}");
                    }

                    // 等首屏刷新收尾（缩略图预热时 IsLoading 仍为 true，LoadMore 会被跳过）
                    for (int i = 0; i < 40 && ViewModel.IsLoading; i++) await Task.Delay(250);
                    LogState("page1");
                    await ViewModel.LoadMoreAsync();
                    await Task.Delay(900);
                    LogState("afterLoadMore");
                });
            });
        }

        // 验收用：STJ_DEMO_MERGE_OPEN=1 打开第一个合并组；=2 打开后立刻测「返回」
        var mergeDemo = Environment.GetEnvironmentVariable("STJ_DEMO_MERGE_OPEN");
        if (!string.IsNullOrEmpty(mergeDemo))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2800);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    await ViewModel.RefreshMergeGroupsAsync();
                    var group = ViewModel.MergeGroups.FirstOrDefault();
                    if (group is null) return;
                    var before = ViewModel.Items.Count;
                    OpenMergeGroupCard(group);

                    if (mergeDemo != "2") return;
                    await Task.Delay(1800);
                    var opened = ViewModel.Items.Count;
                    var banner = ViewModel.MergeGroupBannerVisibility;
                    MergeGroupBack_Click(this, new RoutedEventArgs());
                    await Task.Delay(1800);
                    Core.Util.Log.Info($"[merge-open] before={before} opened={opened} banner={banner} " +
                                       $"back={ViewModel.Items.Count} canGoBack={ViewModel.CanGoBack}");
                });
            });
        }

        // 验收用：STJ_DEMO_MARQUEE_SCROLL=1 框选 → 自动滚动 → 继续框选，检查上面的选中是否被清掉
        if (Environment.GetEnvironmentVariable("STJ_DEMO_MARQUEE_SCROLL") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2600);
                DispatcherQueue.TryEnqueue(() =>
                {
                    // 模拟一次"从空白处按下开始拖"
                    _marqueeActive = true;
                    _marqueeAdditive = false;
                    _marqueeBase.Clear();
                    _marqueeHits.Clear();
                    ApplyMarqueeSelection(new Windows.Foundation.Rect(380, 190, 700, 200));
                    Core.Util.Log.Info($"[marquee-scroll] top: vm={ViewModel.SelectedItems.Count}");
                });

                await Task.Delay(700);
                DispatcherQueue.TryEnqueue(() =>
                {
                    FindDescendant<ScrollViewer>(AssetList)?.ChangeView(null, 900, null, true);
                });

                await Task.Delay(900);
                DispatcherQueue.TryEnqueue(() =>
                {
                    ApplyMarqueeSelection(new Windows.Foundation.Rect(380, 400, 700, 200));
                    EndMarquee();
                    _marqueeActive = false;
                    Core.Util.Log.Info($"[marquee-scroll] after scroll+bottom: vm={ViewModel.SelectedItems.Count} " +
                                       $"list={AssetList.SelectedItems.Count} firstStill={ViewModel.Items.FirstOrDefault()?.IsSelected}");
                });
            });
        }

        // 验收用：STJ_DEMO_SELECT_SCROLL=1 选中第 1 张 → 滚到下面 → 再选中第 N 张，检查第 1 张是否还在
        if (Environment.GetEnvironmentVariable("STJ_DEMO_SELECT_SCROLL") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2600);
                DispatcherQueue.TryEnqueue(() =>
                {
                    var first = ViewModel.Items.FirstOrDefault();
                    if (first is null) return;
                    first.IsSelected = true;
                    AssetList.SelectedItems.Add(first);
                    Core.Util.Log.Info($"[select-scroll] after first: list={AssetList.SelectedItems.Count} vm={ViewModel.SelectedItems.Count}");

                    var scroller = FindDescendant<ScrollViewer>(AssetList);
                    scroller?.ChangeView(null, 1200, null, true);
                });

                await Task.Delay(1200);
                DispatcherQueue.TryEnqueue(() =>
                {
                    var visible = ViewModel.Items.FirstOrDefault(i => AssetList.ContainerFromItem(i) is not null && !i.IsSelected);
                    if (visible is null) return;
                    visible.IsSelected = true;
                    AssetList.SelectedItems.Add(visible);
                    Core.Util.Log.Info($"[select-scroll] after scroll+second: list={AssetList.SelectedItems.Count} vm={ViewModel.SelectedItems.Count} " +
                                       $"firstStillSelected={ViewModel.Items.FirstOrDefault()?.IsSelected}");
                });
            });
        }

        // 验收用：STJ_DEMO_SELECT_TEST=1 框选 2 张后再"Ctrl 单击"追加 1 张，检查旧选中是否保留
        if (Environment.GetEnvironmentVariable("STJ_DEMO_SELECT_TEST") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2600);
                DispatcherQueue.TryEnqueue(() =>
                {
                    var rect = new Windows.Foundation.Rect(456, 250, 760, 470);
                    _marqueeActive = true;
                    _marqueeBase.Clear(); _marqueeBaseSet.Clear(); _marqueeHits.Clear();
                    ShowMarquee(rect);
                    ApplyMarqueeSelection(rect);
                    EndMarquee();          // 模拟松手：这时候才同步进 ListView
                    _marqueeActive = false;
                });

                await Task.Delay(1200);
                DispatcherQueue.TryEnqueue(() =>
                {
                    var afterMarquee = ViewModel.SelectedItems.Count;
                    var extra = ViewModel.Items.FirstOrDefault(i => !i.IsSelected);
                    if (extra is null) return;
                    extra.IsSelected = true;                 // 模拟 Ctrl+单击追加
                    AssetList.SelectedItems.Add(extra);
                    var afterCtrl = ViewModel.SelectedItems.Count;
                    var listCount = AssetList.SelectedItems.Count;
                    Core.Util.Log.Info($"[select-test] marquee={afterMarquee} ctrl={afterCtrl} list={listCount} " +
                                       $"keep={afterCtrl > afterMarquee} sync={(listCount == afterCtrl)}");
                });
            });
        }

        // 截图用：STJ_DEMO_MARQUEE=1 模拟一次框选（画框 + 选中框内卡片）
        if (Environment.GetEnvironmentVariable("STJ_DEMO_MARQUEE") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2600);
                DispatcherQueue.TryEnqueue(() =>
                {
                    var rect = new Windows.Foundation.Rect(456, 250, 760, 470);
                    ShowMarquee(rect);
                    ApplyMarqueeSelection(rect);
                });
            });
        }

        // 截图用：STJ_DEMO_PREVIEW=<素材绝对路径> 直接打开全屏预览（验证视频代理等）
        if (Environment.GetEnvironmentVariable("STJ_DEMO_PREVIEW") is { Length: > 0 } demoPreviewPath)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2500);
                try
                {
                    var asset = await AppServices.Store.GetByPathAsync(demoPreviewPath);
                    if (asset is not null)
                    {
                        DispatcherQueue.TryEnqueue(() => ShellPage.Current?.ShowPreview(new[] { asset }, 0));

                        // 截图用：STJ_DEMO_PREVIEW_ROTATE=90 时打开预览后自动旋转，验证工具条和变换
                        if (int.TryParse(Environment.GetEnvironmentVariable("STJ_DEMO_PREVIEW_ROTATE"), out var rotate) && rotate != 0)
                        {
                            await Task.Delay(1500);
                            DispatcherQueue.TryEnqueue(() => _ = PreviewViewModel.Shared.RotateAsync(rotate));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("demo preview failed", ex);
                }
            });
        }

        // 截图用：等首屏加载完再打开检视面板，并优先选中一张多主题素材
        if (Environment.GetEnvironmentVariable("STJ_DEMO_INSPECTOR") == "1")
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2500);
                DispatcherQueue.TryEnqueue(() =>
                {
                    InspectorToggle.IsChecked = true;
                    ApplyInspectorVisibility(true);
                    var pick = ViewModel.Items.FirstOrDefault(i => i.Asset.Themes.Count > 1) ?? ViewModel.Items.FirstOrDefault();
                    if (pick is not null) ViewModel.SetSelection(new[] { pick });

                    // 滚到「手动分类」区域，让多主题 chips 进画面
                    DispatcherQueue.TryEnqueue(async () =>
                    {
                        await Task.Delay(900);
                        if (FindDescendant<ScrollViewer>(Inspector) is { } scroller)
                            scroller.ChangeView(null, 1500, null, true);
                    });
                });
            });
        }
        _ = ShellViewModel.Shared.RefreshCacheSizeAsync();
        TryHookScrollViewer();
    }

    private async Task DemoOriginAsync()
    {
        await Task.Delay(2500);
        ViewModel.DemoSelectOrigin();
    }

    private void OnDensityChangedExternal(object? sender, EventArgs e) => ApplyDensity(DensityFromSettings());

    /// <summary>设置里的密度 → 网格密度标签（兼容 macOS 交换文件里的 compact/comfortable/spacious）。</summary>
    private static string DensityFromSettings() =>
        AppServices.Settings.Current.Grid.Density?.Trim().ToLowerInvariant() switch
        {
            "compact" or "small" => "small",
            "spacious" or "large" => "large",
            "list" => "list",
            _ => "medium",
        };

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachEvents();

    private void AttachEvents()
    {
        if (_eventsAttached) return;
        _eventsAttached = true;

        ViewModel.PrimaryAssetChanged += OnPrimaryAssetChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        AppEvents.SearchChanged += OnSearchChanged;
        AppEvents.LibraryContentChanged += OnLibraryContentChanged;
        AppEvents.AssetUpdated += OnAssetUpdated;
        Inspector.PreviewRequested += OnInspectorPreviewRequested;
    }

    private void DetachEvents()
    {
        if (!_eventsAttached) return;
        _eventsAttached = false;

        ViewModel.PrimaryAssetChanged -= OnPrimaryAssetChanged;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        AppEvents.SearchChanged -= OnSearchChanged;
        AppEvents.LibraryContentChanged -= OnLibraryContentChanged;
        AppEvents.AssetUpdated -= OnAssetUpdated;
        Inspector.PreviewRequested -= OnInspectorPreviewRequested;

        foreach (var sv in _trackedScrollViewers) sv.ViewChanged -= OnListScrollViewChanged;
        _trackedScrollViewers.Clear();
        _listScrollViewer = null;
    }

    private void OnPrimaryAssetChanged(object? sender, MediaAsset? asset)
    {
        // 框选拖动期间主选中项每帧都在变，检视面板跟不上也没意义，松手后统一刷新
        if (!_marqueeActive) InspectorViewModel.Shared.Show(asset);
        UpdateShellCounts();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LibraryViewModel.TotalCount):
            case nameof(LibraryViewModel.FilteredCount):
            case nameof(LibraryViewModel.SelectionCount):
            case null:
            case "":
                UpdateShellCounts();
                break;
        }
    }

    /// <summary>
    /// 媒体库目录被删除 / 移动后（例如删掉旧版软件文件夹再装新版），
    /// 网格里会只剩空白占位：这里明确提示，并给一个直达修复入口。
    /// </summary>
    private async Task CheckLibraryAvailabilityAsync()
    {
        try
        {
            var libraries = await AppServices.Library.GetLibrariesAsync();
            var missing = libraries.Where(l => !string.IsNullOrWhiteSpace(l.Path) && !Directory.Exists(l.Path)).ToList();
            if (missing.Count == 0)
            {
                LibraryIssueBar.IsOpen = false;
                return;
            }

            LibraryIssueBar.Message = missing.Count == 1
                ? $"找不到「{missing[0].Name}」的目录：{missing[0].Path}。缩略图不会生成；如果文件夹被移动/改名，用「重新定位」修复。"
                : $"有 {missing.Count} 个媒体库目录不存在，缩略图不会生成：{string.Join("；", missing.Select(l => l.Name))}。";
            LibraryIssueBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            Log.Warn("检查媒体库目录可用性失败", ex);
        }
    }

    private void FixMissingLibrary_Click(object sender, RoutedEventArgs e)
        => ShellPage.Current?.NavigateToView("settings");

    private void UpdateShellCounts()
    {
        var shell = ShellViewModel.Shared;
        shell.UpdateLibrarySummary(ViewModel.TotalCount, ViewModel.FilteredCount);
        shell.UpdateSelectionSummary(ViewModel.SelectionCount);
    }

    private string? _visualSearchPromptText;

    private void OnSearchChanged(object? sender, string text)
    {
        ViewModel.SetSearch(text);
        _ = PromptVisualSearchIfEmptyAsync(text);
    }

    /// <summary>文字搜索 0 结果时，引导用户去设置下载画面搜索模型。</summary>
    private async System.Threading.Tasks.Task PromptVisualSearchIfEmptyAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        await System.Threading.Tasks.Task.Delay(900);
        if (!string.Equals(ShellViewModel.Shared.SearchText, text, StringComparison.Ordinal)) return;
        if (ViewModel.Items.Count > 0) return;
        if (Services.VisualSearchModelService.IsReady) return;
        if (_visualSearchPromptText == text) return;
        _visualSearchPromptText = text;

        var ok = await AppServices.Dialogs.ConfirmAsync(
            "没有搜到结果",
            "无法搜索到结果，尝试画面搜索功能？（需要联网下载）",
            "去设置", "取消");
        if (ok) ShellPage.Current?.NavigateToView("settings");
    }

    private void OnLibraryContentChanged(object? sender, EventArgs e) => ViewModel.RefreshAfterExternalChange();

    private void OnAssetUpdated(object? sender, MediaAsset asset) => ViewModel.UpdateAsset(asset);

    private void OnInspectorPreviewRequested(object? sender, MediaAsset asset)
    {
        var list = ViewModel.Items.Select(i => i.Asset).ToList();
        var index = list.FindIndex(a => a.Id == asset.Id);
        if (index < 0)
        {
            // 检视面板里的素材可能已被筛掉：直接以单张列表打开，避免预览出"别人"。
            ShellPage.Current?.ShowPreview(new[] { asset }, 0);
            return;
        }
        ShellPage.Current?.ShowPreview(list, index);
    }

    // ==================================================================================
    //  工具条
    // ==================================================================================
    // ===================== 标签页 =====================
    /// <summary>只有一个标签时隐藏关闭按钮。</summary>
    private void RefreshCloseButtons()
    {
        var visibility = Tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var t in Tabs) t.CloseVisibility = visibility;
    }

    private void InitializeTabsIfNeeded()
    {
        if (Tabs.Count > 0) return;
        var tab = new MediaTabItem { Title = "所有素材", FullTitle = "所有素材" };
        tab.State = ViewModel.CaptureViewState();
        Tabs.Add(tab);
        tab.IsActive = true;
        _activeTab = tab;
        RefreshCloseButtons();

        var pendingId = PendingTempLibraryId;
        var pendingTitle = PendingTempLibraryTitle;
        PendingTempLibraryId = null;
        PendingTempLibraryTitle = null;
        if (!string.IsNullOrWhiteSpace(pendingId))
            OpenTempLibraryTab(pendingId!, string.IsNullOrWhiteSpace(pendingTitle) ? "临时库" : pendingTitle!);
    }

    /// <summary>打开（或激活）一个临时素材库标签页。</summary>
    public void OpenTempLibraryTab(string tempLibraryId, string title)
    {
        var existing = Tabs.FirstOrDefault(t =>
            string.Equals(t.TempLibraryId, tempLibraryId, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActivateTab(existing);
            return;
        }

        CaptureActiveTab();
        var tab = new MediaTabItem
        {
            Title = UniqueTabTitle(title),
            FullTitle = title,
            TempLibraryId = tempLibraryId,
            State = CloneState(ViewModel.CaptureViewState())
        };
        Tabs.Add(tab);
        RefreshCloseButtons();
        ActivateTab(tab);
        AppEvents.SetStatus($"已打开「{title}」：素材还在临时目录，关闭标签页时会问是否合并到素材库");
    }

    /// <summary>临时库标签页才显示「导入到素材库」按钮。</summary>
    private void UpdateTempLibraryUi()
    {
        try
        {
            if (ImportTempButton is not null)
                ImportTempButton.Visibility = _activeTab?.IsTemp == true
                    ? Microsoft.UI.Xaml.Visibility.Visible
                    : Microsoft.UI.Xaml.Visibility.Collapsed;
        }
        catch
        {
            // 控件还没加载：忽略
        }
    }

    private async void ImportTempToLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.TempLibraryId is not { Length: > 0 } id) return;
        var info = AppServices.TempLibraries.Find(id);
        if (info is null) return;
        await MergeTempLibraryAsync(info);
    }

    private bool _tempMerging;

    /// <summary>把临时库的文件移动到素材库目录并重新入库；成功后解除临时库标记。</summary>
    private async Task<bool> MergeTempLibraryAsync(TempLibraryInfo info)
    {
        if (_tempMerging) return false;
        _tempMerging = true;
        try
        {
            AppEvents.SetStatus("正在合并临时素材库到素材库…");
            var report = await Task.Run(() => AppServices.TempLibraries.MergeAsync(info));
            if (report.Error is { Length: > 0 } error)
            {
                AppEvents.SetError(error);
                return false;
            }

            ViewModel.TempLibraryId = null;
            AppEvents.SetStatus($"临时素材库已合并：移动 {report.Moved} 个文件 → {report.TargetFolder}");
            AppEvents.RaiseLibraryContentChanged();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("[temp-lib] 合并临时库失败", ex);
            AppEvents.SetError($"合并失败：{ex.Message}");
            return false;
        }
        finally
        {
            _tempMerging = false;
        }
    }

    /// <summary>关闭临时库标签页前询问：合并 / 保留 / 取消。</summary>
    private async Task<bool> ConfirmTempTabCloseAsync(MediaTabItem tab)
    {
        var info = AppServices.TempLibraries.Find(tab.TempLibraryId);
        if (info is null) return true;

        var dialog = new ContentDialog
        {
            Title = "关闭临时素材库标签页？",
            Content = $"「{info.Name}」的素材目前在临时目录：\n{info.RootPath}\n\n" +
                      "合并会把文件移动到素材库目录并重新入库；保留则继续留在临时目录（之后还能再合并）。",
            PrimaryButtonText = "合并到素材库",
            SecondaryButtonText = "保留临时库",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.None) return false;
        if (result == ContentDialogResult.Secondary)
        {
            await AppServices.TempLibraries.KeepAsync(info);
            return true;
        }
        return await MergeTempLibraryAsync(info);
    }

    private string CurrentTabTitle()
    {
        var summary = ViewModel.ActiveFilterSummary;
        if (string.IsNullOrWhiteSpace(summary)) return "所有素材";
        // 「常用设备: Sony Zv-e10m2 · JPG / RAW: 仅 JPG」→「Sony Zv-e10m2 · 仅 JPG」
        var parts = summary.Split('·', StringSplitOptions.RemoveEmptyEntries)
            .Select(part =>
            {
                var colon = part.LastIndexOf(':');
                return colon >= 0 ? part[(colon + 1)..].Trim() : part.Trim();
            })
            .Where(p => p.Length > 0)
            .ToList();
        return parts.Count == 0 ? summary : string.Join(" · ", parts);
    }

    private string UniqueTabTitle(string title)
    {
        if (Tabs.All(t => !string.Equals(t.Title, title, StringComparison.Ordinal))) return title;
        var i = 2;
        while (Tabs.Any(t => string.Equals(t.Title, $"{title} ({i})", StringComparison.Ordinal))) i++;
        return $"{title} ({i})";
    }

    private void CaptureActiveTab()
    {
        if (_activeTab is null) return;
        _activeTab.State = ViewModel.CaptureViewState();
        _activeTab.Title = CurrentTabTitle();
        _activeTab.FullTitle = string.IsNullOrWhiteSpace(ViewModel.ActiveFilterSummary) ? "所有素材" : ViewModel.ActiveFilterSummary;
    }

    private void ActivateTab(MediaTabItem tab)
    {
        foreach (var t in Tabs) t.IsActive = ReferenceEquals(t, tab);
        _activeTab = tab;
        // 临时库标签页：查出查询要绑定的库根；主标签页为 null（自动排除临时库根）
        ViewModel.TempLibraryId = tab.TempLibraryId;
        UpdateTempLibraryUi();
        if (tab.State is not null)
        {
            ViewModel.ApplyViewState(tab.State);
            var snapshot = tab.State;
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(180);
                if (!ReferenceEquals(_activeTab, tab)) return;
                ViewModel.ApplyFilterSelectionOnly(snapshot);
            });
        }
    }

    private void OnViewModelPropertyChangedForTabs(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LibraryViewModel.ActiveFilterSummary) || _activeTab is null) return;
        _activeTab.Title = CurrentTabTitle();
        _activeTab.FullTitle = string.IsNullOrWhiteSpace(ViewModel.ActiveFilterSummary) ? "所有素材" : ViewModel.ActiveFilterSummary;
    }

    private void Tab_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MediaTabItem tab || ReferenceEquals(tab, _activeTab)) return;
        CaptureActiveTab();
        ActivateTab(tab);
    }

    private async void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MediaTabItem tab) return;
        if (tab.IsTemp && !await ConfirmTempTabCloseAsync(tab)) return;
        CaptureActiveTab();
        Tabs.Remove(tab);
        RefreshCloseButtons();
        UpdateTempLibraryUi();
        if (Tabs.Count == 0)
        {
            var fresh = new MediaTabItem { Title = "所有素材" };
            fresh.State = ViewModel.CaptureViewState();
            Tabs.Add(fresh);
            ActivateTab(fresh);
            return;
        }
        if (ReferenceEquals(tab, _activeTab)) ActivateTab(Tabs[^1]);
    }

    private void TabAdd_Click(object sender, RoutedEventArgs e)
    {
        CaptureActiveTab();
        var tab = new MediaTabItem { Title = UniqueTabTitle(CurrentTabTitle()) };
        tab.State = CloneState(ViewModel.CaptureViewState());
        Tabs.Add(tab);
        RefreshCloseButtons();
        ActivateTab(tab);
    }

    private void NextTab_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Tabs.Count < 2) return;
        var index = _activeTab is null ? 0 : Math.Max(0, Tabs.IndexOf(_activeTab));
        CaptureActiveTab();
        ActivateTab(Tabs[(index + 1) % Tabs.Count]);
        args.Handled = true;
    }

    private Windows.Foundation.Point? _filterDragStart;
    private FilterOptionViewModel? _filterDragOption;

    private void FilterOption_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FilterOptionViewModel option) return;
        _filterDragOption = option;
        try { _filterDragStart = e.GetCurrentPoint((UIElement)sender).Position; } catch { _filterDragStart = null; }
    }

    private async void FilterOption_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_filterDragOption is null || _filterDragStart is not { } start) return;
        var point = e.GetCurrentPoint((UIElement)sender);
        if (!point.Properties.IsLeftButtonPressed) { _filterDragOption = null; _filterDragStart = null; return; }
        var dx = point.Position.X - start.X;
        var dy = point.Position.Y - start.Y;
        if (Math.Abs(dx) < 12 && Math.Abs(dy) < 12) return;

        _filterDragOption = null;
        _filterDragStart = null;
        try { await ((UIElement)sender).StartDragAsync(point); } catch { }
    }

    private void FilterOption_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        FilterOption_Click(sender, new RoutedEventArgs());
        e.Handled = true;
    }

    private void FilterOption_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is not FilterOptionViewModel option) return;
        args.Data.SetText($"{option.Owner.Kind}|{option.Id}|{option.Display}");
        args.Data.RequestedOperation = DataPackageOperation.Copy;
    }

    private void TabDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is not MediaTabItem tab) return;
        args.Data.SetText("tab|" + tab.Id);
        args.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private MediaTabItem? _resizingTab;
    private double _resizeStartX;
    private double _resizeStartWidth;

    private void TabResizeStart(object sender, PointerRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not MediaTabItem tab) return;
        _resizingTab = tab;
        _resizeStartX = e.GetCurrentPoint(this).Position.X;
        _resizeStartWidth = double.IsNaN(tab.Width)
            ? (((sender as FrameworkElement)?.ActualWidth) ?? 90)
            : tab.Width;
        ((UIElement)sender).CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void TabResizeMove(object sender, PointerRoutedEventArgs e)
    {
        if (_resizingTab is null) return;
        var dx = e.GetCurrentPoint(this).Position.X - _resizeStartX;
        _resizingTab.Width = _resizeStartWidth + dx;
        e.Handled = true;
    }

    private void TabResizeEnd(object sender, PointerRoutedEventArgs e)
    {
        _resizingTab = null;
        try { ((UIElement)sender).ReleasePointerCapture(e.Pointer); } catch { }
        e.Handled = true;
    }

    private void TabBlank_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.Handled = true;
    }

    private async void TabBlank_Drop(object sender, DragEventArgs e)
    {
        var payload = await TryReadDragAsync(e);
        if (payload is null) return;
        var (kind, id, display) = payload.Value;
        CaptureActiveTab();
        var tab = new MediaTabItem { Title = UniqueTabTitle(display), FullTitle = display };
        var state = CloneState(ViewModel.CaptureViewState());
        AddOptionToState(state, kind, id);
        tab.State = state;
        Tabs.Add(tab);
        ActivateTab(tab);
        e.Handled = true;
    }

    private void Tab_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.Handled = true;
    }

    private void TabStrip_DragOver(object sender, DragEventArgs e) => Tab_DragOver(sender, e);

    private async void Tab_Drop(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MediaTabItem tab) return;

        // 拖的是另一个标签 → 重排
        try
        {
            var raw = await e.DataView.GetTextAsync();
            if (raw.StartsWith("tab|", StringComparison.Ordinal) &&
                Guid.TryParse(raw["tab|".Length..], out var draggedId))
            {
                var dragged = Tabs.FirstOrDefault(t => t.Id == draggedId);
                if (dragged is not null && !ReferenceEquals(dragged, tab))
                {
                    CaptureActiveTab();
                    Tabs.Remove(dragged);
                    Tabs.Insert(Math.Max(0, Tabs.IndexOf(tab)), dragged);
                }
                e.Handled = true;
                return;
            }
        }
        catch { }

        var payload = await TryReadDragAsync(e);
        if (payload is null) return;
        var (kind, id, display) = payload.Value;
        CaptureActiveTab();
        var state = CloneState(tab.State ?? ViewModel.CaptureViewState());
        AddOptionToState(state, kind, id);
        tab.State = state;
        tab.Title = display;
        if (ReferenceEquals(tab, _activeTab)) ViewModel.ApplyViewState(state);
        else ActivateTab(tab);
        e.Handled = true;
    }

    private async void TabStrip_Drop(object sender, DragEventArgs e)
    {
        var payload = await TryReadDragAsync(e);
        if (payload is null) return;
        var (kind, id, display) = payload.Value;
        CaptureActiveTab();
        var tab = new MediaTabItem { Title = display };
        var state = CloneState(ViewModel.CaptureViewState());
        AddOptionToState(state, kind, id);
        tab.State = state;
        Tabs.Add(tab);
        ActivateTab(tab);
        e.Handled = true;
    }

    private static async Task<(FilterGroupKind Kind, string Id, string Display)?> TryReadDragAsync(DragEventArgs e)
    {
        try
        {
            var text = await e.DataView.GetTextAsync();
            var parts = text.Split('|');
            if (parts.Length < 3) return null;
            if (!Enum.TryParse<FilterGroupKind>(parts[0], out var kind)) return null;
            return (kind, parts[1], parts[2]);
        }
        catch { return null; }
    }

    private static LibraryViewModel.LibraryViewState CloneState(LibraryViewModel.LibraryViewState source)
    {
        var groups = new Dictionary<FilterGroupKind, LibraryViewModel.HashableStringSet>();
        foreach (var pair in source.Groups)
        {
            var set = new LibraryViewModel.HashableStringSet();
            foreach (var v in pair.Value) set.Add(v);
            groups[pair.Key] = set;
        }
        return new LibraryViewModel.LibraryViewState(groups, source.Scope, source.OnlyRaw, source.OnlyLog,
            source.OnlyColored, source.OnlyUncolored, source.SearchText,
            source.PlaceCountry, source.PlaceProvince, source.PlaceCity);
    }

    private static void AddOptionToState(LibraryViewModel.LibraryViewState state, FilterGroupKind kind, string id)
    {
        if (!state.Groups.TryGetValue(kind, out var set))
        {
            set = new LibraryViewModel.HashableStringSet();
            state.Groups[kind] = set;
        }
        set.Add(id);
    }

    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        // 清空筛选同时清掉顶栏搜索框（两处状态必须同步，否则用户会看到"残留搜索词"）。
        ShellViewModel.Shared.SearchText = "";
        ViewModel.ClearAllFilters();
    }

    /// <summary>卡片进入视野时预热 StorageFile，拖出时不至于卡住。</summary>
    private void AssetList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not AssetCardItem card) return;
        try
        {
            DragFileCache.Preload(new[] { card.Asset.FullPath }.Concat(card.Asset.CompanionPaths));
        }
        catch { /* 预热失败不影响展示 */ }
    }

    /// <summary>
    /// 把素材拖到 Photoshop / Lightroom 等外部软件：DataPackage 里放真实磁盘文件
    /// （JPG/RAW 配对的两个文件一起给），目标程序直接按路径打开。
    /// </summary>
    private void AssetList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        try
        {
            var assets = e.Items.OfType<AssetCardItem>().Select(i => i.Asset).ToList();
            if (assets.Count == 0) assets = ViewModel.SelectedItems.Select(i => i.Asset).ToList();
            if (assets.Count == 0) { e.Cancel = true; return; }

            // 拖拽内容由设置决定：全部（RAW+JPEG）/ 仅 RAW / 仅 JPEG / 仅主文件
            var dragMode = AppServices.Settings.Current.DragFileMode ?? "all";
            var files = new List<Windows.Storage.StorageFile>();
            foreach (var asset in assets)
            {
                foreach (var path in new[] { asset.FullPath }.Concat(asset.CompanionPaths))
                {
                    if (!IncludeForDrag(path, asset.FullPath, dragMode)) continue;
                    var file = DragFileCache.Take(path);
                    if (file is not null) files.Add(file);
                }
            }

            if (files.Count == 0) { e.Cancel = true; return; }

            e.Data.SetStorageItems(files);
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            e.Data.Properties.Description = files.Count == 1
                ? Path.GetFileName(files[0].Path)
                : $"{files.Count} 个文件";

            Log.Info("[drag] 拖出 " + files.Count + " 个文件：" +
                     string.Join(", ", files.Take(4).Select(f => Path.GetFileName(f.Path))));
            AppEvents.SetStatus(files.Count == 1
                ? $"拖出 1 个文件：{Path.GetFileName(files[0].Path)}"
                : $"拖出 {files.Count} 个文件");
        }
        catch (Exception ex)
        {
            Log.Warn("拖拽素材失败", ex);
            e.Cancel = true;
        }
    }

    private void EmptyState_ActionInvoked(object? sender, EventArgs e)
    {
        if (ViewModel.TotalCount == 0)
        {
            _ = PickAndScanLibraryAsync();
        }
        else
        {
            ShellViewModel.Shared.SearchText = "";
            ViewModel.ClearAllFilters();
        }
    }

    private void SortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SortBox.SelectedItem is ComboBoxItem { Tag: string tag }) ViewModel.SetSort(tag);
    }

    private void SortField_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: string tag } || !int.TryParse(tag, out var index)) return;
        if (index >= 0 && index < SortBox.Items.Count) SortBox.SelectedIndex = index;
    }

    private void SortDirection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleMenuFlyoutItem item) return;
        var desc = string.Equals(item.Tag as string, "desc", StringComparison.Ordinal);
        SortAscMenuItem.IsChecked = !desc;
        SortDescMenuItem.IsChecked = desc;
        if (ViewModel.Descending != desc) ViewModel.ToggleSortDirection();
        SortOrderText.Text = desc ? "降序" : "升序";
        AppEvents.SetStatus(desc ? "已切换为降序" : "已切换为升序");
    }

    private void SortOrder_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleSortDirection();
        SortOrderText.Text = ViewModel.Descending ? "降序" : "升序";
    }

    /// <summary>「显示」菜单：文件视图切换 + 显示密度。</summary>
    private void ViewMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: string tag }) return;
        if (tag.StartsWith("density:", StringComparison.Ordinal))
        {
            ApplyDensity(tag["density:".Length..]);
            return;
        }
        switch (tag)
        {
            case "gallery":
                Frame.Navigate(typeof(GalleryPage));
                break;
            case "timeline":
                Frame.Navigate(typeof(TimelinePage));
                break;
            case "map":
                Frame.Navigate(typeof(MapPage));
                break;
            case "grid":
                // 当前就在网格视图：什么也不做，保持筛选状态
                break;
        }
    }

    private void Density_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag }) ApplyDensity(tag);
    }

    /// <summary>RAW 副本开关：关 = 按 JPG+RAW 分组折叠（默认），开 = 每个文件各成一项。</summary>
    private void SplitRawMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var split = SplitRawMenuItem.IsChecked;
        ViewModel.ShowGroupCopies = split;
        ViewModel.RequestRefresh(immediate: true);
    }

    private void VisualSearchMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var enabled = VisualSearchMenuItem.IsChecked;
        ViewModel.VisualSearchEnabled = enabled;
        VisualSearchMenuItem.IsChecked = ViewModel.VisualSearchEnabled;
        if (enabled && Services.VisualSearchService.IsReady)
            AppEvents.SetStatus($"画面搜索已开启（已索引 {Services.VisualSearchService.IndexedCount} 张）：在搜索框输入画面描述后回车");
    }

    private void ApplyDensity(string tag)
    {
        _density = tag;

        // 密度也写回设置：跨平台交换文件导出/导入时保持"用户看到的密度"
        var stored = AppServices.Settings.Current.Grid.Density;
        if (!string.Equals(stored, tag, StringComparison.OrdinalIgnoreCase))
        {
            AppServices.Settings.Current.Grid.Density = tag;
            _ = AppServices.Settings.SaveAsync();
        }

        var isList = tag == "list";
        AssetList.ItemsPanel = (ItemsPanelTemplate)Resources[tag switch
        {
            "small" => "PanelSmall",
            "large" => "PanelLarge",
            "list" => "PanelList",
            _ => "PanelMedium",
        }];
        AssetList.ItemTemplate = (DataTemplate)Resources[isList ? "RowTemplate" : "CardTemplate"];
        TryHookScrollViewer();
    }

    /// <summary>截图/验收用：STJ_DEMO_FOCUS_FILTERS=theme 时只展开主题/影调两组。</summary>
    private void ApplyDemoFilterFocus()
    {
        var focus = Environment.GetEnvironmentVariable("STJ_DEMO_FOCUS_FILTERS");
        if (string.IsNullOrEmpty(focus)) return;

        // 等分面数据把分组建好（自定义类别是动态生成的），再统一展开 + 滚到底
        DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(1800);

            foreach (var group in ViewModel.Groups)
            {
                bool want = focus.Contains("custom", StringComparison.OrdinalIgnoreCase)
                    ? group.Kind == FilterGroupKind.Custom
                    : focus.Contains("theme", StringComparison.OrdinalIgnoreCase) &&
                      group.Kind is FilterGroupKind.Theme or FilterGroupKind.Tone;
                group.IsExpanded = want;
            }

            await Task.Delay(300);
            try { FilterScroll.ChangeView(null, FilterScroll.ScrollableHeight, null); } catch { }
        });
    }

    private void Gallery_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(GalleryPage));

    private void Duplicates_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(DuplicatesPage));

    // ==================================================================================
    //  影像合集：合集级编辑入口（批量编辑 / 查看元数据 / 重命名 / 删除 / 全选）
    // ==================================================================================
    private async void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        // 全选"全部筛选结果"：先把所有分页真正加载进网格，再全选
        try
        {
            if (ViewModel.FilteredCount > 20000)
            {
                var bulk = await ViewModel.SelectAllFilteredAsync();
                AppEvents.SetStatus(bulk > 0 ? $"已全选 {bulk} 张（超大数据集，批量操作仍覆盖全部）" : "当前清单为空");
                return;
            }
            AppEvents.SetStatus($"正在加载全部 {ViewModel.FilteredCount} 张…");
            var (count, loadedAll) = await ViewModel.SelectAllAsync(new Progress<int>(n =>
                DispatcherQueue.TryEnqueue(() => AppEvents.SetStatus($"正在加载全部素材… 已加载 {n} / {ViewModel.FilteredCount}"))));
            AppEvents.SetStatus(count > 0
                ? (loadedAll ? $"已全选 {count} 张（已全部加载）" : $"已全选 {count} 张")
                : "当前清单为空");
        }
        catch (Exception ex)
        {
            Log.Warn("全选失败", ex);
            AppEvents.SetError("全选失败：" + ex.Message);
        }
    }

    private async void CollectionSelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveCollectionId is not { } id) return;
        var assets = await ViewModel.LoadCollectionAssetsAsync(id);
        if (assets.Count == 0) { AppEvents.SetStatus("这个合集里还没有素材"); return; }

        // 只选中当前网格里已经加载到的那些（不在页内的用临时卡片补齐，供批量填写使用）
        var ids = assets.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var cards = ViewModel.Items.Where(i => ids.Contains(i.Id)).ToList();
        ViewModel.SetSelection(cards);
        AppEvents.SetStatus($"已选中合集内 {cards.Count} / {assets.Count} 张");
    }

    private async void CollectionBatchEdit_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveCollectionId is not { } id) return;
        var assets = await ViewModel.LoadCollectionAssetsAsync(id);
        if (assets.Count == 0) { AppEvents.SetStatus("这个合集里还没有素材"); return; }
        BatchEditViewModel.PendingAssets = assets;
        Frame.Navigate(typeof(BatchEditPage));
    }

    private async void CollectionMetadata_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveCollectionId is not { } id) return;
        var assets = await ViewModel.LoadCollectionAssetsAsync(id);
        if (assets.Count == 0) { AppEvents.SetStatus("这个合集里还没有素材"); return; }

        var ids = assets.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var cards = ViewModel.Items.Where(i => ids.Contains(i.Id)).ToList();
        if (cards.Count > 0)
        {
            ViewModel.SetSelection(cards);
            InspectorToggle.IsChecked = true;
            InspectorViewModel.Shared.Show(cards[0].Asset);
            ApplyInspectorVisibility(true);
            AppEvents.SetStatus($"检视面板：{cards[0].Asset.FileName}（合集共 {assets.Count} 张）");
        }
        else
        {
            AppEvents.SetStatus("合集素材不在当前清单里：先清空筛选或切到对应素材库");
        }
    }

    private async void CollectionRename_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveCollectionId is not { } id) return;
        var current = ViewModel.Collections.FirstOrDefault(c => c.Id == id);
        var box = new TextBox { Text = current?.DisplayName ?? "", PlaceholderText = "合集名称", MinWidth = 320 };
        var dialog = new ContentDialog
        {
            Title = "重命名影像合集",
            Content = box,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await AppServices.Store.RenameCollectionAsync(id, box.Text);
        AppEvents.SetStatus($"合集已重命名为「{box.Text}」");
        await ViewModel.RefreshCollectionsAsync();
    }

    private async void CollectionDelete_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveCollectionId is not { } id) return;
        var current = ViewModel.Collections.FirstOrDefault(c => c.Id == id);
        var confirm = new ContentDialog
        {
            Title = "删除影像合集",
            Content = $"确定删除「{current?.DisplayName ?? "这个合集"}」吗？\n只删合集归类，不会删除素材文件。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        await AppServices.Store.DeleteCollectionAsync(id);
        ViewModel.CollectionGroup.Clear();
        AppEvents.SetStatus("合集已删除（素材都还在）");
        await ViewModel.RefreshCollectionsAsync();
    }

    // ==================================================================================
    //  删除废片：先移入系统回收站，再从索引库移除
    // ==================================================================================
    private async void DeleteRejects_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var rejects = await ViewModel.LoadRejectedAsync();
            if (rejects.Count == 0)
            {
                AppEvents.SetStatus("当前没有标记为「废片」的素材");
                return;
            }

            var bytes = rejects.Sum(a => a.SizeBytes);
            var ok = await AppServices.Dialogs.ConfirmAsync(
                "删除废片",
                $"把 {rejects.Count} 个标记为「废片」的素材移入系统回收站（约 {Formatting.FileSize(bytes)}），并从索引库移除。\n\n" +
                "回收站里的文件可以还原；索引记录删除后需要重新扫描才能恢复。",
                "移入回收站", "取消");
            if (!ok) return;

            await DeleteAssetsToRecycleBinAsync(rejects, "废片");
        }
        catch (Exception ex)
        {
            Log.Warn("删除废片失败", ex);
            AppEvents.SetError($"删除废片失败：{ex.Message}");
        }
    }

    /// <summary>把一批素材移到回收站，然后清理索引并刷新清单。</summary>
    private async Task DeleteAssetsToRecycleBinAsync(IReadOnlyList<MediaAsset> assets, string label)
    {
        if (assets.Count == 0) return;

        var deleted = await AppServices.Operations.DeleteToRecycleBinAsync(assets);
        // 不管文件是否全部成功，索引里已经不在磁盘上的记录都要清掉，避免幽灵条目
        try
        {
            var gone = assets.Where(a => !File.Exists(a.FullPath)).Select(a => a.Id).ToList();
            if (gone.Count > 0) await AppServices.Store.DeleteAsync(gone);
        }
        catch (Exception ex)
        {
            Log.Warn("清理已删除素材的索引失败", ex);
        }

        // 删掉 JPG 后，原本只作为"配对伴随文件"存在的 RAW 需要重新独立入库，
        // 否则索引里没有它 → 界面只剩删不掉的空目录视图。
        var restored = await RestoreOrphanCompanionsAsync(assets);

        AppEvents.RaiseLibraryContentChanged();
        ViewModel.RequestRefresh(immediate: true);
        await ViewModel.RefreshCollectionsAsync();
        await ViewModel.RefreshMergeGroupsAsync();

        var suffix = restored > 0 ? $"，并把 {restored} 个 RAW/配对文件独立入库" : "";
        AppEvents.SetStatus(deleted >= assets.Count
            ? $"已把 {deleted} 个{label}移入回收站{suffix}"
            : $"已移入回收站 {deleted} / {assets.Count} 个{label}（其余可能已被占用或已删除）{suffix}");
    }

    /// <summary>
    /// 删除 JPG 后，把仍然存在的配对文件（RAW / 其它副本）重新建成独立素材。
    /// 扫描器原本把它们放在 CompanionPaths 里不单独入库，删掉封面后就"消失"了。
    /// </summary>
    private async Task<int> RestoreOrphanCompanionsAsync(IReadOnlyList<MediaAsset> deleted)
    {
        var added = 0;
        var libraries = AppServices.Settings.Current.Libraries;
        foreach (var asset in deleted)
        {
            if (asset.CompanionPaths.Count == 0) continue;
            var coverPromoted = false;
            foreach (var companion in asset.CompanionPaths)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(companion) || !File.Exists(companion)) continue;

                    // 已经入库的配对文件：如果被删的是这一组的封面，把封面上移，否则分组折叠会把它藏起来
                    if (await AppServices.Store.GetByPathAsync(companion) is { } existing)
                    {
                        if (asset.IsGroupCover && !coverPromoted && !existing.IsGroupCover)
                        {
                            existing.IsGroupCover = true;
                            existing.GroupId = asset.GroupId;
                            existing.GroupHasRaw = asset.GroupHasRaw;
                            existing.GroupHasJpeg = asset.GroupHasJpeg;
                            await AppServices.Store.UpsertAsync(existing);
                            coverPromoted = true;
                            Log.Info($"[delete] 合并/配对组封面已上移到：{existing.FileName}");
                        }
                        continue;
                    }

                    var info = new FileInfo(companion);
                    var meta = AppServices.Metadata.Read(companion);
                    var root = libraries
                        .Where(r => !string.IsNullOrWhiteSpace(r.Path) &&
                                    companion.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(r => r.Path.Length)
                        .FirstOrDefault();

                    var promoted = new MediaAsset
                    {
                        Id = LibraryScanner.MakeId(companion),
                        LibraryId = root?.Id ?? asset.LibraryId,
                        FullPath = companion,
                        FileName = info.Name,
                        RelativePath = root is null ? info.Name : Path.GetRelativePath(root.Path, companion),
                        SizeBytes = info.Length,
                        FileModified = info.LastWriteTimeUtc,
                        FileCreated = info.CreationTimeUtc,
                        Kind = meta.Kind,
                        FormatCode = meta.FormatCode,
                        MimeType = meta.MimeType,
                        ImageFlavor = meta.ImageFlavor,
                        RawFormat = meta.RawFormat,
                        IndexedAt = DateTimeOffset.Now,
                    };
                    meta.ApplyTo(promoted);
                    // 继承分组信息：删的是封面时，第一个仍存在的配对文件接任封面
                    promoted.GroupId = asset.GroupId;
                    promoted.GroupHasRaw = asset.GroupHasRaw;
                    promoted.GroupHasJpeg = asset.GroupHasJpeg;
                    if (asset.IsGroupCover && !coverPromoted)
                    {
                        promoted.IsGroupCover = true;
                        coverPromoted = true;
                    }
                    await AppServices.Store.UpsertAsync(promoted);
                    added++;
                    Log.Info($"[delete] 配对文件重新入库：{info.Name}");
                }
                catch (Exception ex)
                {
                    Log.Warn($"重新入库配对文件失败：{companion}", ex);
                }
            }
        }
        return added;
    }

    private async void BatchEdit_Click(object sender, RoutedEventArgs e)
    {
        var targets = await ViewModel.ResolveOperationTargetsAsync();
        if (targets.Count == 0)
        {
            AppEvents.SetError("先在图库里选中素材，再批量填写信息");
            return;
        }
        BatchEditViewModel.PendingAssets = targets;
        Frame.Navigate(typeof(BatchEditPage));
    }

    // ==================================================================================
    //  自适应布局：窗口尺寸变化时实时重排（不依赖页面切换/重启）
    // ==================================================================================
    private bool _filterVisible = true;
    private bool _filterAutoHidden;
    private bool _inspectorAutoHidden;

    /// <summary>宽度断点：< 1000 收起筛选栏，< 1280 收起检视面板；变宽后恢复用户自己的选择。</summary>
    private void Page_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout(WindowWidth);

    /// <summary>窗口内容宽度（DIP）。页面被三栏分割后 ActualWidth 会骗人，所以用 XamlRoot。</summary>
    private double WindowWidth => XamlRoot?.Size.Width ?? ActualWidth;

    private void ApplyResponsiveLayout(double width)
    {
        // 只改"当前渲染状态"，不动用户偏好（否则自动收起会把偏好也改掉，变宽后回不来）。
        bool wantFilterHidden = width < 1000;
        if (wantFilterHidden != _filterAutoHidden)
        {
            _filterAutoHidden = wantFilterHidden;
            RenderFilterVisibility(wantFilterHidden ? false : _filterVisible);
        }

        bool wantInspectorHidden = width < 1280;
        if (wantInspectorHidden != _inspectorAutoHidden)
        {
            _inspectorAutoHidden = wantInspectorHidden;
            RenderInspectorVisibility(wantInspectorHidden ? false : _inspectorVisible);
        }
    }

    private void FilterToggle_Click(object sender, RoutedEventArgs e)
    {
        _filterVisible = FilterToggle.IsChecked == true;
        ApplyFilterVisibility(_filterVisible);
    }

    private void ApplyFilterVisibility(bool visible)
    {
        _filterVisible = visible;
        RenderFilterVisibility(visible);
    }

    private void RenderFilterVisibility(bool visible)
    {
        FilterToggle.IsChecked = visible;
        FilterHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        FilterColumn.Width = visible ? new GridLength(248) : new GridLength(0);
    }

    private void InspectorToggle_Click(object sender, RoutedEventArgs e) =>
        ApplyInspectorVisibility(InspectorToggle.IsChecked == true);

    private void ApplyInspectorVisibility(bool visible)
    {
        _inspectorVisible = visible;
        RenderInspectorVisibility(visible);
    }

    private void RenderInspectorVisibility(bool visible)
    {
        InspectorToggle.IsChecked = visible;
        InspectorGlyph.Glyph = visible ? "\uE8A0" : "\uE89F";
        ToolTipService.SetToolTip(InspectorToggle, visible ? "关闭检视面板" : "展开检视面板");
        InspectorHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        InspectorColumn.Width = visible ? new GridLength(348) : new GridLength(0);
    }

    private async void LoadMore_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadMoreAsync();

    // ==================================================================================
    //  筛选栏
    // ==================================================================================
    private void FilterOption_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FilterOptionViewModel option }) return;
        if (!option.IsEnabled) return;
        if (option.Owner.Kind == FilterGroupKind.City)
        {
            option.Owner.ActivatePlaceOption(option);
            return;
        }
        option.IsSelected = !option.IsSelected;
    }

    private void PlaceBack_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FilterGroupViewModel group && group.Kind == FilterGroupKind.City)
            group.PlaceGoUp();
    }

    // ==================================================================================
    //  网格交互
    // ==================================================================================
    // ==================================================================================
    //  框选（像资源管理器那样：在空白处按下 → 拖出选择框 → 框到的卡片全选中）
    // ==================================================================================

    private bool _marqueeActive;
    private bool _marqueeAdditive;
    private Windows.Foundation.Point _marqueeStart;
    private readonly List<AssetCardItem> _marqueeBase = new();
    private readonly HashSet<AssetCardItem> _marqueeBaseSet = new();
    /// <summary>框选结束时需要把结果同步进 ListView（拖动过程中不动，避免每帧刷容器）。</summary>
    private bool _marqueeNeedsListSync;
    /// <summary>本次框选累计命中的卡片：列表往下滚动时，上面的容器会被回收，不能只按当前视口算。</summary>
    private readonly HashSet<AssetCardItem> _marqueeHits = new();
    /// <summary>指针移动合并到一帧一次（高频拖动时不再每个 PointerMoved 都全量算）。</summary>
    private bool _marqueeTickQueued;
    private Windows.Foundation.Point _marqueePending;
    private Windows.Foundation.Point _marqueePendingListPoint;
    private long _lastAutoScrollTicks;
    private ScrollViewer? _assetListScroller;

    private void AssetList_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            var point = e.GetCurrentPoint(AssetList);
            if (!point.Properties.IsLeftButtonPressed) return;
            if (IsOnScrollBar(e.OriginalSource as DependencyObject)) return;
            var pointInCanvas = e.GetCurrentPoint(MarqueeCanvas).Position;

            // 卡片之间的空隙（container 的外边距）也算"空白处"，从那里按下就拖框；
            // 卡面本身仍是普通点选。注意不要用 Alt：Alt+拖动是 Windows 的"移动窗口"手势。
            if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject) is { } pressedItem)
            {
                const double cardMargin = 6;   // CardTemplate 里卡片的 Margin
                var bounds = pressedItem.TransformToVisual(MarqueeCanvas)
                    .TransformBounds(new Windows.Foundation.Rect(0, 0, pressedItem.ActualWidth, pressedItem.ActualHeight));
                var inCard = pointInCanvas.X >= bounds.X + cardMargin &&
                             pointInCanvas.X <= bounds.X + bounds.Width - cardMargin &&
                             pointInCanvas.Y >= bounds.Y + cardMargin &&
                             pointInCanvas.Y <= bounds.Y + bounds.Height - cardMargin;
                if (inCard) return;
            }

            _marqueeActive = true;
            _marqueeAdditive = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);
            _marqueeStart = e.GetCurrentPoint(MarqueeCanvas).Position;

            _marqueeBase.Clear();
            _marqueeBaseSet.Clear();
            _marqueeHits.Clear();
            if (_marqueeAdditive)
            {
                _marqueeBase.AddRange(ViewModel.SelectedItems);
                foreach (var baseItem in _marqueeBase) _marqueeBaseSet.Add(baseItem);
            }

            ShowMarquee(new Windows.Foundation.Rect(_marqueeStart, _marqueeStart));
            AssetList.CapturePointer(e.Pointer);
            StartMarqueeAutoScroll();
            // 拖动期间暂停缩略图解码，减少和 UI 抢线程
            (AppServices.Thumbs as Services.ThumbnailLoader)?.Pause();
            e.Handled = true;
        }
        catch (Exception ex)
        {
            Log.Warn("框选按下失败", ex);
        }
    }

    private void AssetList_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_marqueeActive) return;
        // 高频指针事件 → 每帧只算一次，避免拖动时一卡一卡
        _marqueePending = e.GetCurrentPoint(MarqueeCanvas).Position;
        _marqueePendingListPoint = e.GetCurrentPoint(AssetList).Position;
        e.Handled = true;
        if (_marqueeTickQueued) return;
        _marqueeTickQueued = true;
        DispatcherQueue.TryEnqueue(MarqueeTick);
    }

    private void MarqueeTick()
    {
        _marqueeTickQueued = false;
        if (!_marqueeActive) return;
        try
        {
            var pos = _marqueePending;
            var rect = NormalizeRect(_marqueeStart, pos);
            MarqueeRect.Width = rect.Width;
            MarqueeRect.Height = rect.Height;
            Canvas.SetLeft(MarqueeRect, rect.X);
            Canvas.SetTop(MarqueeRect, rect.Y);

            ApplyMarqueeSelection(rect);
        }
        catch (Exception ex)
        {
            Log.Warn("框选移动失败", ex);
        }
    }

    private void AssetList_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_marqueeActive) return;
        _marqueeActive = false;
        try
        {
            EndMarquee();
            AssetList.ReleasePointerCapture(e.Pointer);
        }
        catch { /* 指针已释放 */ }
        e.Handled = true;
    }

    private void AssetList_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_marqueeActive) return;
        _marqueeActive = false;
        EndMarquee();
    }

    private void EndMarquee()
    {
        StopMarqueeAutoScroll();
        (AppServices.Thumbs as Services.ThumbnailLoader)?.Resume();
        if (_marqueeNeedsListSync)
        {
            _marqueeNeedsListSync = false;
            SyncListViewSelection(ViewModel.SelectedItems);
        }
        InspectorViewModel.Shared.Show(ViewModel.PrimaryAsset);
        MarqueeRect.Visibility = Visibility.Collapsed;
        MarqueeRect.Width = 0;
        MarqueeRect.Height = 0;
    }

    private void ShowMarquee(Windows.Foundation.Rect rect)
    {
        MarqueeRect.Visibility = Visibility.Visible;
        MarqueeRect.Width = Math.Max(1, rect.Width);
        MarqueeRect.Height = Math.Max(1, rect.Height);
        Canvas.SetLeft(MarqueeRect, rect.X);
        Canvas.SetTop(MarqueeRect, rect.Y);
    }

    private static Windows.Foundation.Rect NormalizeRect(Windows.Foundation.Point a, Windows.Foundation.Point b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new Windows.Foundation.Rect(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    }

    /// <summary>把与框选矩形相交的（已实现出来的）卡片选上。</summary>
    private void ApplyMarqueeSelection(Windows.Foundation.Rect rect)
    {
        // 只遍历"已经实现出来的"容器（视口内 30 个左右），不再对全部 Index 逐个找容器
        var panel = AssetList.ItemsPanelRoot;
        if (panel is null) return;

        var newHits = false;
        foreach (var child in panel.Children)
        {
            if (child is not ListViewItem container) continue;
            if (container.ActualWidth <= 0 || container.ActualHeight <= 0) continue;

            Windows.Foundation.Rect bounds;
            try
            {
                bounds = container.TransformToVisual(MarqueeCanvas)
                    .TransformBounds(new Windows.Foundation.Rect(0, 0, container.ActualWidth, container.ActualHeight));
            }
            catch
            {
                continue;
            }

            var intersects = rect.X < bounds.X + bounds.Width && rect.X + rect.Width > bounds.X &&
                             rect.Y < bounds.Y + bounds.Height && rect.Y + rect.Height > bounds.Y;
            if (!intersects) continue;
            if (AssetList.ItemFromContainer(container) is AssetCardItem item && _marqueeHits.Add(item))
                newHits = true;
        }

        // 选中集只增不减（累计命中），没有新增命中就不必重算/刷 UI
        if (!newHits && _marqueeHits.Count == ViewModel.SelectedItems.Count) return;

        var selected = new List<AssetCardItem>(_marqueeBase.Count + _marqueeHits.Count);
        foreach (var item in _marqueeBase) selected.Add(item);
        foreach (var item in _marqueeHits) selected.Add(item);

        var ordered = new List<AssetCardItem>(selected.Count);
        foreach (var item in ViewModel.Items)
            if (_marqueeBaseSet.Contains(item) || _marqueeHits.Contains(item))
                ordered.Add(item);

        if (ordered.Count == ViewModel.SelectedItems.Count &&
            new HashSet<AssetCardItem>(ordered).SetEquals(ViewModel.SelectedItems))
            return;
        selected = ordered;

        ViewModel.SetSelection(selected);
        _marqueeNeedsListSync = true;
    }

    /// <summary>
    /// 把选中集同步进 ListView。
    /// 关键：框选只写了 ViewModel 的选中集，ListView 自己还是空的；
    /// 之后按 Ctrl 单击时 ListView 会用"自己的"选中集去追加，于是把框选结果全丢掉。
    /// </summary>
    private void SyncListViewSelection(IReadOnlyList<AssetCardItem> selected)
    {
        if (_syncingListSelection) return;
        _syncingListSelection = true;
        try
        {
            var wanted = selected.ToHashSet();
            foreach (var item in AssetList.SelectedItems.OfType<AssetCardItem>().ToList())
                if (!wanted.Contains(item)) AssetList.SelectedItems.Remove(item);

            var present = AssetList.SelectedItems.OfType<AssetCardItem>().ToHashSet();
            foreach (var item in selected)
                if (!present.Contains(item)) AssetList.SelectedItems.Add(item);
        }
        catch (Exception ex)
        {
            Log.Warn("同步列表选中失败", ex);
        }
        finally
        {
            _syncingListSelection = false;
        }
    }

    private bool _syncingListSelection;

    private void StartMarqueeAutoScroll()
    {
        if (_marqueeScrollTimer is null)
        {
            _marqueeScrollTimer = DispatcherQueue.CreateTimer();
            _marqueeScrollTimer.Interval = TimeSpan.FromMilliseconds(16);
            _marqueeScrollTimer.IsRepeating = true;
            _marqueeScrollTimer.Tick += (_, _) => MarqueeAutoScrollTick();
        }
        _marqueeScrollTimer.Start();
    }

    private void StopMarqueeAutoScroll() => _marqueeScrollTimer?.Stop();

    /// <summary>按住拖动到边缘时连续滚动：越靠边越快（2–20px/帧），并重新计算框选。</summary>
    private void MarqueeAutoScrollTick()
    {
        if (!_marqueeActive) { StopMarqueeAutoScroll(); return; }
        _assetListScroller ??= FindDescendant<ScrollViewer>(AssetList);
        if (_assetListScroller is null) return;

        var height = AssetList.ActualHeight;
        if (height <= 0) return;
        const double edge = 64;
        var y = _marqueePendingListPoint.Y;
        double delta = 0;
        if (y < edge) delta = -(2 + (edge - Math.Max(0, y)) / edge * 18);
        else if (y > height - edge) delta = 2 + (Math.Min(height, y) - (height - edge)) / edge * 18;
        if (Math.Abs(delta) < 0.5) return;

        var max = _assetListScroller.ScrollableHeight;
        var target = Math.Clamp(_assetListScroller.VerticalOffset + delta, 0, max);
        if (Math.Abs(target - _assetListScroller.VerticalOffset) < 0.5) return;

        _assetListScroller.ChangeView(null, target, null, true);
        ApplyMarqueeSelection(NormalizeRect(_marqueeStart, _marqueePending));
    }

    /// <summary>拖到列表上下边缘时自动滚动（保留旧入口，点击测试用）。</summary>
    private void AutoScrollOnEdge(Windows.Foundation.Point positionInList)
    {
        _assetListScroller ??= FindDescendant<ScrollViewer>(AssetList);
        if (_assetListScroller is null) return;

        const double edge = 28;
        const double step = 24;
        // 滚动也节流：每个指针事件都 ChangeView 会打断虚拟化，反而更卡
        var now = Environment.TickCount64;
        if (now - _lastAutoScrollTicks < 70) return;
        _lastAutoScrollTicks = now;
        if (positionInList.Y < edge)
            _assetListScroller.ChangeView(null, Math.Max(0, _assetListScroller.VerticalOffset - step), null, true);
        else if (positionInList.Y > AssetList.ActualHeight - edge)
            _assetListScroller.ChangeView(null, _assetListScroller.VerticalOffset + step, null, true);
    }

    private static bool IsOnScrollBar(DependencyObject? source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollBar) return true;
            if (node is ListView) return false;
        }
        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match) return match;
        }
        return null;
    }

    private void AssetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingListSelection) return;
        var selected = AssetList.SelectedItems.OfType<AssetCardItem>().ToList();
        ViewModel.SetSelection(selected);
    }

    private void AssetList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var item = FindItemAt(e.OriginalSource);
        if (item is null) return;
        if (item.IsMergeGroupCard && item.MergeGroup is { } group)
        {
            OpenMergeGroupCard(group);
            return;
        }
        if (TryOpenWithSystemDefault(item.Asset)) return;
        OpenPreview(item);
    }

    /// <summary>
    /// 素材双击打开：设置 DoubleClickOpenMode=system（默认）时交给系统默认应用，
    /// builtin 时仍走内置预览层。Quick Look / 空格 / 卡片预览按钮不受影响。
    /// </summary>
    internal static bool TryOpenWithSystemDefault(MediaAsset asset)
    {
        if (!string.Equals(AppServices.Settings.Current.DoubleClickOpenMode, "system", StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = asset.FullPath,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warn("用系统默认应用打开失败", ex);
            AppEvents.SetError("用系统默认应用打开失败：" + ex.Message);
        }
        return true;
    }

    private async void ShareUrls_Click(object sender, RoutedEventArgs e)
    {
        var assets = ViewModel.SelectedItems.Select(i => i.Asset).ToList();
        if (assets.Count == 0)
        {
            AppEvents.SetError("请先选择要分享的素材");
            return;
        }
        var share = await AppServices.LocalSend.StartShareAsync(assets);
        if (share is null) return;
        if (share.Port <= 0)
        {
            AppEvents.SetError("启动分享失败：" + (share.LastError ?? "端口不可用"));
            return;
        }

        var url = share.PageUrl;
        var count = share.Entries.Count;
        var xmpCount = share.Entries.Count(x => x.FileName.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase));
        var urlBox = new TextBox { Text = url, IsReadOnly = true, TextWrapping = TextWrapping.Wrap };
        var info = new TextBlock
        {
            Text = $"共 {count} 个文件（其中 XMP 边车 {xmpCount} 个）。同一局域网内用浏览器打开上面的网址即可下载；关闭应用或点「停止分享」后失效。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            FontSize = 12,
        };
        var stopButton = new Button { Content = "停止分享" };
        var content = new StackPanel { Spacing = 10, MinWidth = 420 };
        content.Children.Add(urlBox);
        content.Children.Add(info);
        content.Children.Add(stopButton);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "素材分享网址",
            Content = content,
            PrimaryButtonText = "复制链接",
            SecondaryButtonText = "在浏览器打开",
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                Log.Warn("打开分享网址失败", ex);
            }
        };
        stopButton.Click += (_, _) =>
        {
            AppServices.LocalSend.StopShare();
            dialog.Hide();
            AppEvents.SetStatus("已停止分享");
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            try
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(url);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                AppEvents.SetStatus("分享网址已复制到剪贴板");
            }
            catch (Exception ex) { Log.Warn("复制分享网址失败", ex); }
        }
    }

    /// <summary>打开合并组：切到"合并组"筛选，只显示组内成员（此时不折叠，可逐张操作）。</summary>
    private double _mergeGroupBackScroll;
    /// <summary>框选边缘自动滚动定时器（按住鼠标拖到上下边缘时连续滚动）。</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _marqueeScrollTimer;

    private void OpenMergeGroupCard(MergeGroup group)
    {
        _mergeGroupBackScroll = FindDescendant<ScrollViewer>(AssetList)?.VerticalOffset ?? 0;
        ViewModel.OpenMergeGroup(group.Id);
        AppEvents.SetStatus($"已打开合并组「{group.DisplayName}」（{group.AssetCount} 张）");
    }

    /// <summary>「返回」：回到打开合并组之前的视图（筛选 + 滚动位置）。</summary>
    private void MergeGroupBack_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.PopViewState();
        AppEvents.SetStatus("已返回上一步视图");
        _ = DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(400);   // 等清单按恢复后的筛选刷新完
            try
            {
                FindDescendant<ScrollViewer>(AssetList)?.ChangeView(null, _mergeGroupBackScroll, null, true);
            }
            catch { }
        });
    }

    private void AssetList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.A when IsCtrlDown():
                SelectAll_Click(sender, e);
                e.Handled = true;
                break;
            case VirtualKey.Space:
            case VirtualKey.Enter:
                var item = AssetList.SelectedItem as AssetCardItem
                           ?? AssetList.SelectedItems.OfType<AssetCardItem>().LastOrDefault();
                if (item is not null)
                {
                    OpenPreview(item);
                    e.Handled = true;
                }
                break;
            case VirtualKey.Escape:
                AssetList.SelectedItems.Clear();
                e.Handled = true;
                break;
        }
    }

    private static bool IsCtrlDown()
    {
        try
        {
            var state = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
            return state.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        }
        catch { return false; }
    }

    private void OpenPreview(AssetCardItem item)
    {
        var list = ViewModel.Items.Select(i => i.Asset).ToList();
        var index = ViewModel.Items.IndexOf(item);
        ShellPage.Current?.ShowPreview(list, Math.Max(0, index));
    }

    private void AssetList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var item = FindItemAt(e.OriginalSource);
        if (item is null) return;
        if (!AssetList.SelectedItems.Contains(item)) AssetList.SelectedItem = item;
        ShowContextMenu(item, e.GetPosition(AssetList));
    }

    private static AssetCardItem? FindItemAt(object? source)
    {
        var element = source as DependencyObject;
        while (element is not null)
        {
            if (element is ListViewItem { Content: AssetCardItem card }) return card;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    // ==================================================================================
    //  悬停快速操作（卡片内）
    // ==================================================================================
    private void CardHover_Entered(object sender, PointerRoutedEventArgs e) => SetHoverOpacity(sender, 1.0);

    private void CardHover_Moved(object sender, PointerRoutedEventArgs e) => SetHoverOpacity(sender, 1.0);

    private void CardHover_Exited(object sender, PointerRoutedEventArgs e) => SetHoverOpacity(sender, 0.0);

    private static void SetHoverOpacity(object sender, double opacity)
    {
        if (sender is UIElement element) element.Opacity = opacity;
    }

    private void CardPreview_Click(object sender, RoutedEventArgs e)
    {
        if (FindItemFromSender(sender) is { } item) OpenPreview(item);
    }

    private async void CardAi_Click(object sender, RoutedEventArgs e)
    {
        if (FindItemFromSender(sender) is { } item) await AnalyzeAssetsAsync(new[] { item.Asset });
    }

    private void CardMore_Click(object sender, RoutedEventArgs e)
    {
        if (FindItemFromSender(sender) is not { } item) return;
        if (!AssetList.SelectedItems.Contains(item)) AssetList.SelectedItem = item;
        ShowContextMenu(item, new Windows.Foundation.Point(0, 0));
    }

    private static AssetCardItem? FindItemFromSender(object sender) =>
        (sender as FrameworkElement)?.DataContext as AssetCardItem;

    // ==================================================================================
    //  右键菜单
    // ==================================================================================
    // ==================================================================================
    //  合并组：把多重曝光 / 星轨 / 演示视频等合并成一个大文件夹（封面可自定义）
    // ==================================================================================
    private async void MergeGroups_Click(object sender, RoutedEventArgs e)
        => await ShowMergeGroupsDialogAsync(ViewModel.SelectedItems.Select(i => i.Asset).ToList());

    private async Task DissolveMergeGroupAsync(MergeGroup group)
    {
        await AppServices.Store.DeleteMergeGroupAsync(group.Id);
        AppEvents.SetStatus($"已解散合并组「{group.DisplayName}」（素材都还在）");
        await ViewModel.RefreshMergeGroupsAsync();
    }

    /// <summary>把当前素材所在合并组的封面设为它。</summary>
    private async Task SetMergeCoverAsync(MediaAsset asset)
    {
        var membership = await AppServices.Store.GetMergeMembershipAsync(new[] { asset.Id });
        if (!membership.TryGetValue(asset.Id, out var groupId))
        {
            AppEvents.SetStatus("这张素材不在任何合并组里");
            return;
        }
        await AppServices.Store.SetMergeGroupCoverAsync(groupId, asset.Id);
        var group = (await AppServices.Store.GetMergeGroupsAsync()).FirstOrDefault(g => g.Id == groupId);
        AppEvents.SetStatus($"已把「{asset.FileName}」设为「{group?.DisplayName ?? "合并组"}」的封面");
        await ViewModel.RefreshMergeGroupsAsync();
    }

    private async Task LeaveMergeGroupAsync(MediaAsset asset)
    {
        var membership = await AppServices.Store.GetMergeMembershipAsync(new[] { asset.Id });
        if (!membership.TryGetValue(asset.Id, out var groupId))
        {
            AppEvents.SetStatus("这张素材不在任何合并组里");
            return;
        }
        await AppServices.Store.RemoveFromMergeGroupAsync(groupId, new[] { asset.Id });
        AppEvents.SetStatus($"已把「{asset.FileName}」移出合并组");
        await ViewModel.RefreshMergeGroupsAsync();
    }

    private async Task ShowMergeGroupsDialogAsync(IReadOnlyList<MediaAsset> targets)
    {
        try
        {
            var groups = (await AppServices.Store.GetMergeGroupsAsync()).ToList();
            var panel = new StackPanel { Spacing = 10, MinWidth = 470 };

            panel.Children.Add(new TextBlock
            {
                Text = targets.Count >= 2
                    ? $"把选中的 {targets.Count} 张合并成一个大文件夹；封面默认第一张，之后可右键任意成员「设为合并组封面」。"
                    : "选中 2 张以上素材才能合并；封面默认第一张，之后可右键任意成员「设为合并组封面」。",
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["AppCaptionTextStyle"],
            });

            // —— 新建 ——
            var createRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var nameBox = new TextBox { PlaceholderText = "合并组名称，例如「多重曝光 1109」", Width = 280 };
            var createButton = new Button { Content = "合并所选", IsEnabled = targets.Count >= 2 };
            createRow.Children.Add(nameBox);
            createRow.Children.Add(createButton);
            panel.Children.Add(createRow);

            var listPanel = new StackPanel { Spacing = 6 };
            panel.Children.Add(listPanel);

            void BuildRow(MergeGroup group)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var box = new TextBox { Text = group.DisplayName, MinHeight = 30 };
                Grid.SetColumn(box, 0);
                row.Children.Add(box);

                var countText = new TextBlock
                {
                    Text = $"{group.AssetCount} 张",
                    Style = (Style)Application.Current.Resources["AppMicroTextStyle"],
                    Foreground = (Brush)Application.Current.Resources["TextTertiaryBrush"],
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 52,
                };
                Grid.SetColumn(countText, 1);
                row.Children.Add(countText);

                var openButton = new Button { Content = "打开", MinHeight = 28 };
                openButton.Click += (_, _) => OpenMergeGroupCard(group);
                Grid.SetColumn(openButton, 2);
                row.Children.Add(openButton);

                var defaultCoverButton = new Button { Content = "默认封面", MinHeight = 28 };
                defaultCoverButton.Click += async (_, _) =>
                {
                    await AppServices.Store.SetMergeGroupCoverAsync(group.Id, null);
                    AppEvents.SetStatus($"「{group.DisplayName}」的封面已恢复为第一张");
                    await ViewModel.RefreshMergeGroupsAsync();
                };
                Grid.SetColumn(defaultCoverButton, 3);
                row.Children.Add(defaultCoverButton);

                var deleteButton = new Button { Content = "解散", MinHeight = 28 };
                deleteButton.Click += async (_, _) =>
                {
                    await AppServices.Store.DeleteMergeGroupAsync(group.Id);
                    AppEvents.SetStatus($"已解散合并组「{group.DisplayName}」（素材都还在）");
                    listPanel.Children.Remove(row);
                    await ViewModel.RefreshMergeGroupsAsync();
                };
                Grid.SetColumn(deleteButton, 6);
                row.Children.Add(deleteButton);

                listPanel.Children.Add(row);
                row.Tag = group;
            }

            foreach (var g in groups) BuildRow(g);

            createButton.Click += async (_, _) =>
            {
                if (targets.Count < 2) return;
                var created = await AppServices.Store.CreateMergeGroupAsync(nameBox.Text, targets.Select(t => t.Id));
                nameBox.Text = "";
                AppEvents.SetStatus($"已合并 {created.AssetCount} 张为「{created.Name}」");
                BuildRow(created);
                await ViewModel.RefreshMergeGroupsAsync();
            };

            var dialog = new ContentDialog
            {
                Title = "合并为大文件夹",
                Content = new ScrollViewer
                {
                    Content = panel,
                    MaxHeight = 460,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                },
                PrimaryButtonText = "保存名称",
                CloseButtonText = "关闭",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                foreach (var child in listPanel.Children)
                {
                    if (child is not Grid row || row.Tag is not MergeGroup group) continue;
                    if (row.Children[0] is not TextBox box) continue;
                    if (!string.Equals(group.DisplayName, box.Text, StringComparison.Ordinal))
                        await AppServices.Store.RenameMergeGroupAsync(group.Id, box.Text);
                }
                AppEvents.SetStatus("合并组名称已保存");
            }

            await ViewModel.RefreshMergeGroupsAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("合并组对话框失败", ex);
            AppEvents.SetError($"合并组操作失败：{ex.Message}");
        }
    }

    // ==================================================================================
    //  影像合集：创建 / 重命名 / 删除 / 加入 / 移出
    // ==================================================================================
    /// <summary>筛选栏的「+」：直接打开合集弹窗（新建 / 管理）。</summary>
    private async void NewCollection_Click(object sender, RoutedEventArgs e)
        => await ShowCollectionsDialogAsync(ViewModel.SelectedItems.Select(i => i.Asset).ToList());

    private async void Collections_Click(object sender, RoutedEventArgs e)
        => await ShowCollectionsDialogAsync(ViewModel.SelectedItems.Select(i => i.Asset).ToList());

    private async Task ShowCollectionsDialogAsync(IReadOnlyList<MediaAsset> targets)
    {
        try
        {
            IReadOnlyList<Collection> collections = await AppServices.Store.GetCollectionsAsync();
            var panel = new StackPanel { Spacing = 10, MinWidth = 460 };

            // —— 新建合集 ——
            var createRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var nameBox = new TextBox { PlaceholderText = "新合集名称，例如「2026 婚礼精选」", Width = 280 };
            var createButton = new Button { Content = "创建合集" };
            createRow.Children.Add(nameBox);
            createRow.Children.Add(createButton);
            panel.Children.Add(new TextBlock
            {
                Text = targets.Count > 0
                    ? $"管理影像合集；当前选中 {targets.Count} 张素材，可直接加入。"
                    : "管理影像合集：新建 / 重命名 / 删除；在素材库选中素材后可一键加入。",
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["AppCaptionTextStyle"],
            });
            panel.Children.Add(createRow);

            var listPanel = new StackPanel { Spacing = 6 };
            panel.Children.Add(listPanel);

            void BuildRow(Collection collection)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var box = new TextBox { Text = collection.Name, Tag = collection.Id, MinHeight = 30 };
                Grid.SetColumn(box, 0);
                row.Children.Add(box);

                var countText = new TextBlock
                {
                    Text = $"{collection.AssetCount} 张",
                    Style = (Style)Application.Current.Resources["AppMicroTextStyle"],
                    Foreground = (Brush)Application.Current.Resources["TextTertiaryBrush"],
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 56,
                };
                Grid.SetColumn(countText, 1);
                row.Children.Add(countText);

                var openButton = new Button { Content = "打开", MinHeight = 28 };
                openButton.Click += (_, _) =>
                {
                    ViewModel.OpenCollection(collection.Id);
                    AppEvents.SetStatus($"已打开影像合集「{collection.DisplayName}」");
                };
                Grid.SetColumn(openButton, 2);
                row.Children.Add(openButton);

                var batchButton = new Button { Content = "批量编辑", MinHeight = 28 };
                batchButton.Click += async (_, _) =>
                {
                    var assets = await ViewModel.LoadCollectionAssetsAsync(collection.Id);
                    if (assets.Count == 0) { AppEvents.SetStatus("这个合集里还没有素材"); return; }
                    BatchEditViewModel.PendingAssets = assets;
                    Frame.Navigate(typeof(BatchEditPage));
                };
                Grid.SetColumn(batchButton, 3);
                row.Children.Add(batchButton);

                var addButton = new Button { Content = "加入所选", IsEnabled = targets.Count > 0, MinHeight = 28 };
                addButton.Click += async (_, _) =>
                {
                    var added = await AppServices.Store.AddToCollectionAsync(collection.Id, targets.Select(t => t.Id));
                    AppEvents.SetStatus($"已把 {added} 张素材加入「{collection.Name}」");
                    await ViewModel.RefreshCollectionsAsync();
                    collection.AssetCount += added;
                    countText.Text = $"{collection.AssetCount} 张";
                };
                Grid.SetColumn(addButton, 4);
                row.Children.Add(addButton);

                var removeButton = new Button { Content = "移出所选", IsEnabled = targets.Count > 0, MinHeight = 28 };
                removeButton.Click += async (_, _) =>
                {
                    var removed = await AppServices.Store.RemoveFromCollectionAsync(collection.Id, targets.Select(t => t.Id));
                    AppEvents.SetStatus($"已从「{collection.Name}」移出 {removed} 张素材");
                    await ViewModel.RefreshCollectionsAsync();
                    collection.AssetCount = Math.Max(0, collection.AssetCount - removed);
                    countText.Text = $"{collection.AssetCount} 张";
                };
                Grid.SetColumn(removeButton, 5);
                row.Children.Add(removeButton);

                var deleteButton = new Button { Content = "删除", MinHeight = 28 };
                deleteButton.Click += async (_, _) =>
                {
                    var confirm = new ContentDialog
                    {
                        Title = "删除合集",
                        Content = $"确定删除「{collection.Name}」吗？\n只删合集归类，不会删除素材文件。",
                        PrimaryButtonText = "删除",
                        CloseButtonText = "取消",
                        DefaultButton = ContentDialogButton.Close,
                        XamlRoot = XamlRoot,
                    };
                    if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                    await AppServices.Store.DeleteCollectionAsync(collection.Id);
                    AppEvents.SetStatus($"已删除合集「{collection.Name}」");
                    await ViewModel.RefreshCollectionsAsync();
                    listPanel.Children.Remove(row);
                };
                Grid.SetColumn(deleteButton, 4);
                row.Children.Add(deleteButton);

                listPanel.Children.Add(row);
            }

            foreach (var collection in collections) BuildRow(collection);

            createButton.Click += async (_, _) =>
            {
                var created = await AppServices.Store.CreateCollectionAsync(nameBox.Text);
                nameBox.Text = "";
                AppEvents.SetStatus($"已创建合集「{created.Name}」");
                created.AssetCount = 0;
                BuildRow(created);
                await ViewModel.RefreshCollectionsAsync();
            };

            var dialog = new ContentDialog
            {
                Title = "影像合集",
                Content = new ScrollViewer { Content = panel, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "保存名称",
                CloseButtonText = "关闭",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                foreach (var child in listPanel.Children)
                {
                    if (child is not Grid row || row.Children.Count == 0) continue;
                    if (row.Children[0] is not TextBox box || box.Tag is not string id) continue;
                    var original = collections.FirstOrDefault(c => c.Id == id);
                    if (original is not null && !string.Equals(original.Name, box.Text, StringComparison.Ordinal))
                        await AppServices.Store.RenameCollectionAsync(id, box.Text);
                }
                AppEvents.SetStatus("合集名称已保存");
            }

            await ViewModel.RefreshCollectionsAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("影像合集对话框失败", ex);
            AppEvents.SetError($"影像合集操作失败：{ex.Message}");
        }
    }

    private void ShowContextMenu(AssetCardItem item, Windows.Foundation.Point position)
    {
        var flyout = new MenuFlyout();

        var ratingMenu = new MenuFlyoutSubItem { Text = "评分" };
        for (int r = 0; r <= 5; r++)
        {
            var value = r;
            var mi = new MenuFlyoutItem { Text = r == 0 ? "无评分" : new string('\u2605', r) };
            mi.Click += async (_, _) => await ApplyToTargetsAsync(item,
                a => { a.Rating = value; a.Provenance[ClassDimension.Rating] = FieldProvenance.Of(ClassSource.Manual); },
                $"已评分 {value} 星");
            ratingMenu.Items.Add(mi);
        }
        flyout.Items.Add(ratingMenu);

        var labelMenu = new MenuFlyoutSubItem { Text = "颜色标签" };
        foreach (var label in Vocabularies.ColorLabels)
        {
            var id = label.Id.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : label.Id;
            var mi = new MenuFlyoutItem { Text = label.Zh };
            mi.Click += async (_, _) => await ApplyToTargetsAsync(item,
                a => a.ColorLabel = id, $"已标记为{label.Zh}");
            labelMenu.Items.Add(mi);
        }
        flyout.Items.Add(labelMenu);

        var pickMenu = new MenuFlyoutSubItem { Text = "选用 / 废片" };
        var pickItem = new MenuFlyoutItem { Text = "选用" };
        pickItem.Click += async (_, _) => await ApplyToTargetsAsync(item, a => a.IsPick = true, "已标记为选用");
        var rejectItem = new MenuFlyoutItem { Text = "废片" };
        rejectItem.Click += async (_, _) => await ApplyToTargetsAsync(item, a => a.IsPick = false, "已标记为废片");
        var clearPickItem = new MenuFlyoutItem { Text = "清除标记" };
        clearPickItem.Click += async (_, _) => await ApplyToTargetsAsync(item, a => a.IsPick = null, "已清除选用标记");
        pickMenu.Items.Add(pickItem);
        pickMenu.Items.Add(rejectItem);
        pickMenu.Items.Add(clearPickItem);
        flyout.Items.Add(pickMenu);

        if (item.IsMergeGroupCard && item.MergeGroup is { } mergeGroup)
        {
            var openGroup = new MenuFlyoutItem { Text = $"打开合并组「{mergeGroup.DisplayName}」" };
            openGroup.Click += (_, _) => OpenMergeGroupCard(mergeGroup);
            flyout.Items.Add(openGroup);

            var dissolve = new MenuFlyoutItem { Text = "解散合并组（不删素材）" };
            dissolve.Click += async (_, _) => await DissolveMergeGroupAsync(mergeGroup);
            flyout.Items.Add(dissolve);
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        // 多选时才出现：手动把"文件名不同、自动配对没配上的" RAW 与 JPG 配成一组
        var multiSelected = TargetAssets(item);
        if (multiSelected.Count > 1 &&
            multiSelected.Any(a => a.IsRaw) &&
            multiSelected.Any(a => !a.IsRaw && a.Kind == MediaKind.Image))
        {
            var pairItem = new MenuFlyoutItem { Text = "配对 RAW 和 JPG（所选）…" };
            pairItem.Click += async (_, _) => await PairRawJpgAsync(multiSelected);
            flyout.Items.Add(pairItem);
        }

        var mergeSelected = new MenuFlyoutItem { Text = "合并所选为一个大文件夹…" };
        mergeSelected.Click += async (_, _) => await ShowMergeGroupsDialogAsync(TargetAssets(item));
        flyout.Items.Add(mergeSelected);

        // 只有正在查看某个合并组时，才提供"设为封面 / 移出合并组"
        if (!item.IsMergeGroupCard && ViewModel.MergeGroupGroup.SelectedIds.Any())
        {
            var coverItem = new MenuFlyoutItem { Text = "设为合并组封面" };
            coverItem.Click += async (_, _) => await SetMergeCoverAsync(item.Asset);
            flyout.Items.Add(coverItem);

            var leaveGroup = new MenuFlyoutItem { Text = "移出合并组" };
            leaveGroup.Click += async (_, _) => await LeaveMergeGroupAsync(item.Asset);
            flyout.Items.Add(leaveGroup);
        }

        var deleteItem = new MenuFlyoutItem { Text = "删除到回收站（所选）" };
        deleteItem.Click += async (_, _) =>
        {
            // 关键：先把选中项展开成完整素材（RAW+JPG 配对/合并组），
            // 否则折叠视图里只选中了 JPG 封面，删完 RAW 还留在磁盘上。
            var targets = await ExpandTargetsAsync(TargetAssets(item));
            if (targets.Count == 0) return;
            var bytes = targets.Sum(a => a.SizeBytes);
            var ok = await AppServices.Dialogs.ConfirmAsync(
                "删除到回收站",
                $"把 {targets.Count} 个文件移入系统回收站（约 {Formatting.FileSize(bytes)}），并从索引库移除。\n\n回收站里可以还原。",
                "移入回收站", "取消");
            if (!ok) return;
            await DeleteAssetsToRecycleBinAsync(targets, "文件");
        };
        flyout.Items.Add(deleteItem);

        var deleteJpegItem = new MenuFlyoutItem { Text = "仅删除 JPEG（保留 RAW）" };
        deleteJpegItem.Click += async (_, _) =>
        {
            try
            {
                var targets = await ExpandTargetsAsync(TargetAssets(item));
                var jpegs = targets.Where(IsJpegMember).ToList();
                if (jpegs.Count == 0)
                {
                    AppEvents.SetStatus("所选里没有可删除的 JPEG（RAW 会保留）");
                    return;
                }
                var kept = targets.Count - jpegs.Count;
                var ok = await AppServices.Dialogs.ConfirmAsync(
                    "仅删除 JPEG",
                    $"把 {jpegs.Count} 个 JPEG 移入系统回收站，保留其余 {kept} 个文件（RAW 不动）。\n\n" +
                    "适合「删废片只删预览、留底片」的场景；回收站里可以还原。",
                    "仅删除 JPEG", "取消");
                if (!ok) return;
                await DeleteAssetsToRecycleBinAsync(jpegs, "JPEG");
            }
            catch (Exception ex)
            {
                Log.Warn("仅删除 JPEG 失败", ex);
                AppEvents.SetError($"仅删除 JPEG 失败：{ex.Message}");
            }
        };
        flyout.Items.Add(deleteJpegItem);

        var convertItem = new MenuFlyoutItem { Text = "转换格式…" };
        convertItem.Click += async (_, _) =>
        {
            try
            {
                var targets = await ExpandTargetsAsync(TargetAssets(item));
                if (targets.Count == 0) return;
                var dialog = new FormatConvertDialog(targets) { XamlRoot = XamlRoot };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                var format = dialog.ChosenFormat;
                if (string.IsNullOrWhiteSpace(format)) return;
                var list = dialog.FilterAssets(targets);
                if (list.Count == 0) return;

                AppEvents.SetStatus($"正在转换 {list.Count} 个文件…");
                var progress = new Progress<(int Done, int Total, string Current)>(p =>
                    AppEvents.SetStatus($"转换 {p.Done}/{p.Total}：{p.Current}"));
                var result = await MediaConvertService.ConvertAsync(list, format!, dialog.ChosenFolder, progress);
                AppEvents.SetStatus($"转换完成：成功 {result.Ok}，失败 {result.Failed}"
                    + (result.Errors.Count > 0 ? " · " + result.Errors[0] : ""));
                AppEvents.RaiseLibraryContentChanged();
                ViewModel.RequestRefresh(immediate: true);
            }
            catch (Exception ex)
            {
                Log.Warn("格式转换失败", ex);
                AppEvents.SetError($"格式转换失败：{ex.Message}");
            }
        };
        flyout.Items.Add(convertItem);

        var collectionItem = new MenuFlyoutItem { Text = "加入影像合集…" };
        collectionItem.Click += async (_, _) => await ShowCollectionsDialogAsync(TargetAssets(item));
        flyout.Items.Add(collectionItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var aiItem = new MenuFlyoutItem { Text = "AI 分类此条" };
        aiItem.Click += async (_, _) => await AnalyzeAssetsAsync(TargetAssets(item));
        flyout.Items.Add(aiItem);

        var explorerItem = new MenuFlyoutItem { Text = "在资源管理器中打开" };
        explorerItem.Click += (_, _) => OpenInExplorer(item.Asset);
        flyout.Items.Add(explorerItem);

        var copyItem = new MenuFlyoutItem { Text = "复制路径" };
        copyItem.Click += (_, _) => CopyPaths(TargetAssets(item));
        flyout.Items.Add(copyItem);

        flyout.ShowAt(AssetList, position);
    }

    private static readonly string[] DragRawExtensions =
    {
        ".arw", ".srf", ".sr2", ".cr2", ".cr3", ".nef", ".nrw", ".raf", ".orf",
        ".rw2", ".pef", ".srw", ".x3f", ".dng", ".iiq", ".mos", ".gpr", ".3fr",
    };

    /// <summary>拖拽时某个路径是否要放进 DataPackage。</summary>
    private static bool IncludeForDrag(string path, string primaryPath, string mode)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var isPrimary = string.Equals(path, primaryPath, StringComparison.OrdinalIgnoreCase);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return mode switch
        {
            "raw" => DragRawExtensions.Contains(ext),
            "jpeg" => ext is ".jpg" or ".jpeg",
            "main" => isPrimary,
            _ => true, // all：保持原有行为（RAW+JPEG 配对/边车一起）
        };
    }

    /// <summary>把合并组封面展开成组内成员（删除/批量操作前用）。</summary>
    private async Task<IReadOnlyList<MediaAsset>> ExpandTargetsAsync(IReadOnlyList<MediaAsset> assets)
    {
        IReadOnlyList<MediaAsset> expanded = assets;
        try
        {
            expanded = await SelectionExpander.ExpandMergeGroupsAsync(AppServices.Store, assets);
        }
        catch (Exception ex)
        {
            Log.Warn("展开合并组失败", ex);
        }

        // 再展开扫描期的 RAW+JPG 配对：折叠/单独显示时只勾中其中一张，另一张也要一起删。
        var map = new Dictionary<string, MediaAsset>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in expanded)
            if (!string.IsNullOrWhiteSpace(a.FullPath)) map[a.FullPath] = a;

        foreach (var asset in expanded.ToList())
        {
            foreach (var companion in asset.CompanionPaths)
            {
                if (string.IsNullOrWhiteSpace(companion) || map.ContainsKey(companion)) continue;
                if (!File.Exists(companion)) continue;
                var info = new FileInfo(companion);
                var raw = StjMediaViewer.Core.Models.RawFormat.None;
                var ext = Path.GetExtension(companion).ToLowerInvariant();
                var isRaw = ext is ".arw" or ".srf" or ".sr2" or ".cr2" or ".cr3" or ".nef" or ".nrw"
                    or ".raf" or ".orf" or ".rw2" or ".pef" or ".srw" or ".x3f" or ".dng" or ".iiq"
                    or ".mos" or ".gpr" or ".3fr";
                map[companion] = new MediaAsset
                {
                    Id = StjMediaViewer.Core.Scanning.LibraryScanner.MakeId(companion),
                    FullPath = companion,
                    FileName = info.Name,
                    SizeBytes = info.Length,
                    FileModified = info.LastWriteTimeUtc,
                    Kind = isRaw ? MediaKind.Image : MediaKind.Image,
                    FormatCode = ext.TrimStart('.').ToUpperInvariant(),
                    RawFormat = raw,
                    GroupId = asset.GroupId,
                };
            }
        }
        return map.Values.ToList();
    }

    /// <summary>是否是 JPEG 成员（非 RAW，格式 JPEG/JPG 或扩展名 .jpg/.jpeg）。</summary>
    private static bool IsJpegMember(MediaAsset asset)
    {
        if (asset.IsRaw) return false;
        if (asset.FormatCode.Equals("JPEG", StringComparison.OrdinalIgnoreCase) ||
            asset.FormatCode.Equals("JPG", StringComparison.OrdinalIgnoreCase)) return true;
        var ext = Path.GetExtension(asset.FullPath).ToLowerInvariant();
        return ext is ".jpg" or ".jpeg";
    }

    private IReadOnlyList<MediaAsset> TargetAssets(AssetCardItem fallback)
    {
        var selected = AssetList.SelectedItems.OfType<AssetCardItem>().Select(i => i.Asset).ToList();
        if (selected.Count == 0) selected.Add(fallback.Asset);
        return selected;
    }

    /// <summary>手动配对 RAW 与 JPG：把 RAW 直接改名成 JPG 的主文件名（同目录），扫描后按同名自然配对（不使用合并组）。</summary>
    private async Task PairRawJpgAsync(IReadOnlyList<MediaAsset> selected)
    {
        var jpeg = selected.FirstOrDefault(a => !a.IsRaw && a.Kind == MediaKind.Image);
        if (jpeg is null)
        {
            AppEvents.SetStatus("配对需要选一个 JPG/普通图片作为主文件");
            return;
        }

        var jpegDir = Path.GetDirectoryName(jpeg.FullPath);
        var stem = Path.GetFileNameWithoutExtension(jpeg.FileName);
        if (string.IsNullOrWhiteSpace(jpegDir) || string.IsNullOrWhiteSpace(stem)) return;

        var renamed = 0;
        try
        {
            foreach (var raw in selected.Where(a => a.IsRaw))
            {
                var ext = Path.GetExtension(raw.FullPath);
                var target = Path.Combine(jpegDir, stem + ext);
                var n = 1;
                while (File.Exists(target) && !string.Equals(target, raw.FullPath, StringComparison.OrdinalIgnoreCase))
                    target = Path.Combine(jpegDir, $"{stem} ({n++}){ext}");
                if (string.Equals(target, raw.FullPath, StringComparison.OrdinalIgnoreCase)) continue;

                var oldName = Path.GetFileName(raw.FullPath);
                var oldStem = Path.GetFileNameWithoutExtension(oldName);
                var newSidecars = new List<string>();
                void MoveSidecar(string path)
                {
                    if (!File.Exists(path)) return;
                    var name = Path.GetFileName(path);
                    string newName;
                    if (name.StartsWith(oldName, StringComparison.OrdinalIgnoreCase)) newName = Path.GetFileName(target) + name[oldName.Length..];
                    else if (name.StartsWith(oldStem, StringComparison.OrdinalIgnoreCase)) newName = stem + name[oldStem.Length..];
                    else newName = name;
                    var newPath = Path.Combine(jpegDir, newName);
                    try
                    {
                        if (!string.Equals(path, newPath, StringComparison.OrdinalIgnoreCase) && !File.Exists(newPath))
                        {
                            File.Move(path, newPath);
                            newSidecars.Add(newPath);
                        }
                    }
                    catch (Exception ex) { Log.Warn($"改名边车失败 {path}", ex); }
                }
                foreach (var sidecar in raw.Sidecars.ToList()) MoveSidecar(sidecar);
                foreach (var suffix in new[] { ".xmp", ".XMP", ".acr", ".dop", ".pp3", ".xmp.bak" })
                {
                    MoveSidecar(Path.Combine(jpegDir, oldName + suffix));
                    MoveSidecar(Path.Combine(jpegDir, oldStem + suffix));
                }

                File.Move(raw.FullPath, target);
                var relative = string.IsNullOrWhiteSpace(jpeg.RelativePath)
                    ? null
                    : Path.Combine(Path.GetDirectoryName(jpeg.RelativePath) ?? "", Path.GetFileName(target));
                await AppServices.Store.UpdateAssetPathAsync(raw.Id, target, relative, newSidecars);
                renamed++;
            }

            AppEvents.SetStatus(renamed > 0
                ? $"已按「{stem}」重命名 {renamed} 个 RAW 文件，正在重新扫描配对…"
                : "没有可重命名的 RAW（可能已经同名配对）");

            var libraries = await AppServices.Library.GetLibrariesAsync();
            var root = libraries.FirstOrDefault(l => l.Id == jpeg.LibraryId);
            if (root is not null && renamed > 0)
            {
                await AppServices.Library.ScanLibraryAsync(root, AppServices.NewScanOptions());
                AppEvents.SetStatus($"已配对：{stem}（JPG + {renamed} 个 RAW）");
            }
            ViewModel.RequestRefresh(immediate: true);
        }
        catch (Exception ex)
        {
            Log.Warn("配对 RAW 和 JPG 失败", ex);
            AppEvents.SetError("配对失败：" + ex.Message);
        }
    }

    private async Task ApplyToTargetsAsync(AssetCardItem fallback, Action<MediaAsset> mutate, string status)
    {
        var targets = TargetAssets(fallback);
        try
        {
            foreach (var asset in targets)
            {
                mutate(asset);
                await AppServices.Store.UpsertAsync(asset);
                AppEvents.RaiseAssetUpdated(asset);
            }
            if (ViewModel.PrimaryAsset is { } primary) InspectorViewModel.Shared.Show(primary);
            AppEvents.SetStatus($"{status}（{targets.Count} 张）");
        }
        catch (Exception ex)
        {
            Log.Warn("批量修改失败", ex);
            AppEvents.SetError($"修改失败：{ex.Message}");
        }
    }

    private async Task AnalyzeAssetsAsync(IReadOnlyList<MediaAsset> targets)
    {
        if (targets.Count == 0) return;
        AppEvents.SetStatus($"AI 正在分析 {targets.Count} 张素材…");
        var done = 0;
        foreach (var asset in targets)
        {
            try
            {
                var suggestion = await AppServices.Ai.AnalyzeAssetAsync(asset);
                if (!suggestion.Success)
                {
                    AppEvents.SetError($"AI 分类不可用：{suggestion.Error}");
                    return;
                }
                InspectorViewModel.ApplySuggestion(asset, suggestion);
                await AppServices.Store.UpsertAsync(asset);
                AppEvents.RaiseAssetUpdated(asset);
                done++;
            }
            catch (Exception ex)
            {
                Log.Warn($"AI 分类失败 {asset.FileName}", ex);
                AppEvents.SetError($"AI 分类失败：{ex.Message}");
                return;
            }
        }
        if (ViewModel.PrimaryAsset is { } primary) InspectorViewModel.Shared.Show(primary);
        AppEvents.SetStatus($"AI 分类完成：{done} 张素材已更新");
    }

    private static void OpenInExplorer(MediaAsset asset)
    {
        try
        {
            var path = asset.FullPath;
            var args = File.Exists(path)
                ? $"/select,\"{path}\""
                : $"\"{Path.GetDirectoryName(path) ?? path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开资源管理器失败", ex);
            AppEvents.SetError("无法打开资源管理器");
        }
    }

    private static void CopyPaths(IReadOnlyList<MediaAsset> assets)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(string.Join(Environment.NewLine, assets.Select(a => a.FullPath)));
            Clipboard.SetContent(package);
            AppEvents.SetStatus($"已复制 {assets.Count} 条路径");
        }
        catch (Exception ex)
        {
            Log.Warn("复制路径失败", ex);
        }
    }

    // ==================================================================================
    //  空状态：选择媒体库 + 扫描
    // ==================================================================================
    private async void PickLibrary_Click(object sender, RoutedEventArgs e) => await PickAndScanLibraryAsync();

    private async Task PickAndScanLibraryAsync()
    {
        try
        {
            var picker = new FolderPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;

            AppEvents.ReportScan(new ScanStatus
            {
                IsActive = true,
                IsIndeterminate = true,
                Text = $"正在扫描 {folder.Path} …",
            });

            var root = await AppServices.Library.AddLibraryAsync(folder.Path);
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
        }
        catch (Exception ex)
        {
            Log.Warn("扫描媒体库失败", ex);
            AppEvents.ReportScan(new ScanStatus { IsActive = false });
            AppEvents.SetError($"扫描失败：{ex.Message}");
        }
    }

    // ==================================================================================
    //  滚动到底自动加载
    // ==================================================================================
    private void TryHookScrollViewer()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var viewer = FindDescendant<ScrollViewer>(AssetList);
            if (viewer is null || ReferenceEquals(viewer, _listScrollViewer)) return;
            if (_listScrollViewer is not null) _listScrollViewer.ViewChanged -= OnListScrollViewChanged;
            _listScrollViewer = viewer;
            viewer.ViewChanged += OnListScrollViewChanged;
            _trackedScrollViewers.Clear();
            _trackedScrollViewers.Add(viewer);
        });
    }

    private void OnListScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        var viewer = sender as ScrollViewer;
        if (viewer is null || ViewModel.IsLoading || !ViewModel.HasMore) return;
        var remaining = viewer.ScrollableHeight - viewer.VerticalOffset;
        if (remaining <= 480) _ = ViewModel.LoadMoreAsync();
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }
}