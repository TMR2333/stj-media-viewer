using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using StjMediaViewer.App.Services;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using Windows.System;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 应用外壳。页面本身只做"路由 + 命令转发"，状态都在 <see cref="ShellViewModel.Shared"/>。
/// 设计语言切换时 ui-shell 会重新 Navigate MainWindow.RootFrame，本页会被重建，
/// 因此这里不保存任何必须跨切换存活的状态。
/// </summary>
public sealed partial class ShellPage : Page
{
    private bool _initialized;
    private bool _syncingSearch;

    public ShellPage()
    {
        InitializeComponent();
        // 自定义字体：给 ShellPage 与内容 Frame 设置字体，未显式指定 FontFamily 的文本全部继承
        var bodyFont = new Microsoft.UI.Xaml.Media.FontFamily(AppServices.Font.CurrentBodyFamily);
        FontFamily = bodyFont;
        if (ContentFrame is not null)
        {
            ContentFrame.FontFamily = bodyFont;
            ContentFrame.Navigated += (_, args) =>
            {
                if (args.Content is Control page) page.FontFamily = bodyFont;
                // 全局生效：把自定义字体逐个套到页面里的每个控件（图标字体跳过）
                AppServices.Font.ApplyToTree(args.Content as DependencyObject);
            };
        }
        // 字体设置变化时立刻套到整窗（含弹出层），不用重启或重新导航。
        try { AppServices.Font.Changed += OnFontChanged; }
        catch (Exception ex) { Log.Warn("订阅字体变更失败", ex); }
        Current = this;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        // 背景光场里有负 margin 的椭圆，必须裁剪到窗口范围，否则会溢出窗口边界
        // （既影响观感，也会让应用内截图导出比窗口更大的画布）。
        RootGrid.SizeChanged += OnRootSizeChanged;
        // GridView/ListView 会用空格做选择并把事件标记 Handled，所以这里用 handledEventsToo 兜住，
        // 保证"空格快速预览"在所有素材库页面都能触发。
        RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(RootGrid_KeyDown), true);
    }

    private void OnFontChanged()
    {
        try
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                var body = new Microsoft.UI.Xaml.Media.FontFamily(AppServices.Font.CurrentBodyFamily);
                FontFamily = body;
                if (ContentFrame is not null)
                {
                    ContentFrame.FontFamily = body;
                    if (ContentFrame.Content is Control page) page.FontFamily = body;
                }
                AppServices.Font.ApplyToTree(RootGrid);
                AppServices.Font.ApplyToOpenPopups();
            });
        }
        catch (Exception ex)
        {
            Log.Warn("刷新窗口字体失败", ex);
        }
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RootGrid.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height),
        };
    }

    // ==================================================================================
    //  窗口背板透明化：云母/亚克力要在内容之下才能透出来
    // ==================================================================================
    private Microsoft.UI.Xaml.Media.Brush? _opaqueRootBrush;
    private Microsoft.UI.Xaml.Media.Brush? _opaqueBaseBrush;
    private Microsoft.UI.Xaml.Media.Brush? _opaqueTopBarBrush;
    private Microsoft.UI.Xaml.Media.Brush? _opaqueStatusBarBrush;
    private Microsoft.UI.Xaml.Media.Brush? _opaqueNavBrush;

    /// <summary>
    /// 由 WindowChromeService 在设置背板后调用。
    /// translucent=true 时把窗口底色换成半透明（云母/亚克力透出来），false 时换回纯色（旧系统兜底）。
    /// </summary>
    public void SetBackdropTranslucency(bool translucent)
    {
        try
        {
            _opaqueRootBrush ??= RootGrid.Background;
            _opaqueBaseBrush ??= BaseBackdropBorder.Background;
            _opaqueTopBarBrush ??= TopBarHost.Background;
            _opaqueStatusBarBrush ??= StatusBarHost.Background;
            _opaqueNavBrush ??= NavView.Background;

            if (!translucent)
            {
                RootGrid.Background = _opaqueRootBrush;
                BaseBackdropBorder.Background = _opaqueBaseBrush;
                TopBarHost.Background = _opaqueTopBarBrush;
                StatusBarHost.Background = _opaqueStatusBarBrush;
                NavView.Background = _opaqueNavBrush;
                return;
            }

            var dark = RootGrid.ActualTheme == ElementTheme.Dark;

            // 注意：多层半透明叠加会抵消模糊效果（0xB4 × 0xD8 ≈ 95% 不透明，云母根本看不见）。
            // 所以底层两层直接全透明；顶栏/导航/状态栏只留 60~70%，既能压住滚动内容又不挡住模糊。
            var barColor = dark
                ? Windows.UI.Color.FromArgb(0xB8, 0x1B, 0x1F, 0x25)
                : Windows.UI.Color.FromArgb(0xB8, 0xFB, 0xFB, 0xFB);
            var navColor = dark
                ? Windows.UI.Color.FromArgb(0x8C, 0x17, 0x1A, 0x20)
                : Windows.UI.Color.FromArgb(0x8C, 0xF3, 0xF3, 0xF3);
            var transparent = Microsoft.UI.Colors.Transparent;

            RootGrid.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(transparent);
            BaseBackdropBorder.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(transparent);
            TopBarHost.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(barColor);
            StatusBarHost.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(barColor);
            NavView.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(navColor);
        }
        catch (Exception ex)
        {
            Log.Warn("应用窗口背板透明度失败", ex);
        }
    }

    /// <summary>供其它页面调用（打开全屏预览、切换导航）。</summary>
    public static ShellPage? Current { get; private set; }

    public ShellViewModel ViewModel => ShellViewModel.Shared;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;

        ApplySavedTheme();
        AppServices.Design.Changed += OnDesignChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;

        // 页面重建（切换明暗主题）后把搜索词恢复回搜索框。
        if (!string.IsNullOrEmpty(ViewModel.SearchText) && SearchBox.Text != ViewModel.SearchText)
        {
            _syncingSearch = true;
            try { SearchBox.Text = ViewModel.SearchText; }
            finally { _syncingSearch = false; }
        }

        ApplyLibraryNavMode();


        // 恢复上次的导航项（换皮肤重建后不跳回默认页；启动时用设置里持久化的 LastViewId）。
        var initialView = AppServices.Settings.Current.LastViewId;
        // 旧版本可能存的是 "library"，而当前是分库模式：落到照片库上
        if (AppServices.Settings.Current.SplitMediaKindLibraries && initialView == "library")
            initialView = Core.Models.LibraryScopeRules.ToViewId(Core.Models.LibraryScope.Photos);
        if (string.IsNullOrWhiteSpace(initialView)) initialView = ViewModel.SelectedNavId;
        ViewModel.SelectedNavId = initialView!;
        NavigateTo(initialView!);
        SyncNavSelection(initialView!);

        // 截图/验收用：STJ_DEMO_VIEW=settings|about|... 启动后直接跳到指定视图
        var demoView = Environment.GetEnvironmentVariable("STJ_DEMO_VIEW");
        if (!string.IsNullOrWhiteSpace(demoView)) NavigateTo(demoView!);

        // 验收用：STJ_EGG=1 启动后自动打开「贷款彩蛋」窗口（截图用，不参与正式流程）
        if (Environment.GetEnvironmentVariable("STJ_EGG") == "1")
        {
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(1200);
                try { new LoanEggWindow(Environment.GetEnvironmentVariable("STJ_EGG_STEP")).Activate(); }
                catch (Exception ex) { Log.Warn("彩蛋窗口打开失败", ex); }
            });
        }

        // 首次启动：进新用户引导（可跳过；设置页可重新播放）
        if (!AppServices.Settings.Current.OnboardingCompleted)
            ShowOnboarding();

        // 调试用：STJ_DEMO_SWITCH_VIEW=library-video 自动切到指定侧边栏项（截图验收用）
        var demoSwitch = Environment.GetEnvironmentVariable("STJ_DEMO_SWITCH_VIEW");
        if (!string.IsNullOrEmpty(demoSwitch))
        {
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(2500);
                SyncNavSelection(demoSwitch);
            });
        }

        // 调试用：STJ_DEMO_MERGE_LIB=1 关闭分库模式并刷新导航（验证「拆分→合并」后素材库不再只剩照片）
        if (Environment.GetEnvironmentVariable("STJ_DEMO_MERGE_LIB") == "1")
        {
            AppServices.Settings.Current.SplitMediaKindLibraries = false;
            RefreshLibraryNavMode();
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(3500);
                var page = ContentFrame.Content as Views.LibraryPage;
                Log.Info($"[demo] merged nav={ViewModel.SelectedNavId} scope={page?.ViewModel.Scope} count={page?.ViewModel.FilteredCount}");
            });
        }

        // 调试用：STJ_DEMO_SEARCH=<词> 预设搜索词 / STJ_DEMO_SORT=<sortKey> 预设排序（截图验收用）
        var demoSearch = Environment.GetEnvironmentVariable("STJ_DEMO_SEARCH");
        if (!string.IsNullOrEmpty(demoSearch))
        {
            ViewModels.LibraryViewModel.Shared.SearchText = demoSearch;
        }
        var demoSort = Environment.GetEnvironmentVariable("STJ_DEMO_SORT");
        if (!string.IsNullOrEmpty(demoSort))
        {
            // 等 LibraryPage 初始化完再改排序，否则会被 Initialize 覆盖
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(1200);
                ViewModels.LibraryViewModel.Shared.SetSort(demoSort, descending: false);
            });
        }

        // 调试用：STJ_DEMO_FILTER=<optionText> 预选一个分面筛选项（截图验收用）
        var demoFilter = Environment.GetEnvironmentVariable("STJ_DEMO_FILTER");
        if (!string.IsNullOrEmpty(demoFilter))
        {
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(1500);
                var vm = ViewModels.LibraryViewModel.Shared;
                var option = vm.Groups.SelectMany(g => g.Options)
                    .FirstOrDefault(o => o.Display.Contains(demoFilter, StringComparison.OrdinalIgnoreCase));
                if (option is null) return;
                option.IsSelected = true;
            });
        }

        // 调试用：STJ_DEMO_DIALOG=transcode 时自动对第一条视频打开转码对话框（截图验收）
        if (Environment.GetEnvironmentVariable("STJ_DEMO_DIALOG") == "transcode")
        {
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    var videos = await AppServices.Store.QueryAsync(new Core.Models.AssetQuery
                    {
                        Kinds = { Core.Models.MediaKind.Video },
                        Limit = 1,
                    });
                    if (videos.Count == 0) return;
                    var dialog = new TranscodeDialog(videos[0]) { XamlRoot = Content.XamlRoot };
                    await dialog.ShowAsync();
                }
                catch (Exception ex) { Core.Util.Log.Warn("演示转码对话框失败", ex); }
            });
        }

        AppEvents.SetStatus(AppServices.IsDemoMode
            ? "演示模式：正在使用内置样本素材（72 条），可直接体验筛选 / 检视 / 预览"
            : "就绪");
        _ = ViewModel.RefreshCacheSizeAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        AppServices.Design.Changed -= OnDesignChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ShellViewModel.SearchText) or null or "")) return;
        if (_syncingSearch) return;
        if (SearchBox.Text == ViewModel.SearchText) return;
        _syncingSearch = true;
        try { SearchBox.Text = ViewModel.SearchText; }
        finally { _syncingSearch = false; }
    }

    // ==================================================================================
    //  主题 / 设计语言
    // ==================================================================================
    private void ApplySavedTheme()
    {
        try
        {
            RootGrid.RequestedTheme = AppServices.Design.ResolveTheme();
        }
        catch (Exception ex)
        {
            Log.Warn("应用主题失败", ex);
        }
        var isDark = RootGrid.RequestedTheme == ElementTheme.Dark ||
                     (RootGrid.RequestedTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
        ViewModel.ToggleThemeVisual(isDark);
    }

    private async void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        var goDark = !ViewModel.IsDarkMode;
        RootGrid.RequestedTheme = goDark ? ElementTheme.Dark : ElementTheme.Light;
        ViewModel.ToggleThemeVisual(goDark);
        try
        {
            await AppServices.Design.SetThemeModeAsync(goDark ? "dark" : "light");
            AppEvents.SetStatus(goDark ? "已切换到深色主题" : "已切换到明亮主题");
        }
        catch (Exception ex)
        {
            Log.Warn("保存主题设置失败", ex);
        }
    }

    private void OnDesignChanged(object? sender, EventArgs e)
    {
        // 设计语言已收敛为单一 Fluent；这里只需要同步明暗模式。
        ApplyThemeFromSettings();
    }

    /// <summary>设置页改完明暗模式后调用，让 Shell 根元素立即按新主题重解析 token。</summary>
    public void ApplyThemeFromSettings() => ApplySavedTheme();

    // ==================================================================================
    //  搜索
    // ==================================================================================
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingSearch) return;
        // ViewModel 内部做 250ms 防抖，然后通过 AppEvents.SearchChanged 通知素材库页面。
        ViewModel.SearchText = SearchBox.Text;
        SearchRequested?.Invoke(this, SearchBox.Text);
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        ViewModel.CommitSearch();
        e.Handled = true;
    }

    public static event EventHandler<string>? SearchRequested;

    // ==================================================================================
    //  导航
    // ==================================================================================
    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: string viewId }) return;
        ViewModel.SelectedNavId = viewId;
        PersistNavId(viewId);
        NavigateTo(viewId);
    }

    /// <summary>把当前视图 id 落到设置里：进程重启 / 换皮肤重建后都能回到同一页。</summary>
    private static void PersistNavId(string viewId)
    {
        try
        {
            if (AppServices.Settings.Current.LastViewId == viewId) return;
            AppServices.Settings.Current.LastViewId = viewId;
            _ = AppServices.Settings.SaveAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("保存最后视图失败", ex);
        }
    }

    private void NavigateTo(string viewId)
    {
        Core.Util.Log.Info($"[nav] → {viewId}");
        var pageType = ResolvePageType(viewId);
        if (pageType is not null)
        {
            PlaceholderHost.Visibility = Visibility.Collapsed;
            if (ContentFrame.CurrentSourcePageType != pageType)
            {
                ContentFrame.Navigate(pageType, viewId,
                    new Microsoft.UI.Xaml.Media.Animation.EntranceNavigationTransitionInfo());
            }
            else if (ContentFrame.Content is LibraryPage libraryPage &&
                     viewId is "library" or "library-photo" or "library-video")
            {
                // 照片库 ↔ 视频库 是同一个页面类型：不重建页面，只换媒体类型范围
                libraryPage.ApplyNavScope(viewId);
            }
            return;
        }

        // 还没接入的视图（例如地图，由另一位负责）：显示占位而不是抛异常。
        if (ViewFactories.TryGetValue(viewId, out var factory))
        {
            PlaceholderHost.Visibility = Visibility.Collapsed;
            ContentFrame.Content = factory();
            return;
        }

        ContentFrame.Content = null;
        PlaceholderHost.Visibility = Visibility.Visible;
        Placeholder.Text = $"「{ViewText(viewId)}」视图尚未接入";
    }

    /// <summary>视图 id → Page 类型。名字必须与任务约定一致（TimelinePage / DuplicatesPage / AiQueuePage / SettingsPage）。</summary>
    private static Type? ResolvePageType(string viewId) => viewId switch
    {
        "library" => typeof(LibraryPage),
        "sound" => typeof(SoundLibraryPage),
        "library-photo" => typeof(LibraryPage),
        "library-video" => typeof(LibraryPage),
        "gallery" => typeof(GalleryPage),
        "import" => typeof(ImportPage),
        "timeline" => typeof(TimelinePage),
        "lut" => typeof(LutPage),
        "batch" => typeof(BatchEditPage),
        "duplicates" => typeof(DuplicatesPage),
        "cloud" => typeof(CloudPage),
        "map" => typeof(MapPage),
        "aiqueue" => typeof(AiQueuePage),
        "watermark" => typeof(WatermarkPage),
        "organize" => typeof(OrganizePage),
        "settings" => typeof(SettingsPage),
        "about" => typeof(AboutPage),
        _ => null,
    };

    private NavigationViewItem? _videoNavItem;

    /// <summary>
    /// 按设置铺「素材库」导航：开启分库 → 照片库 + 视频库两个入口（不同图标）；
    /// 关闭 → 一个「素材库」。可在设置里随时切换。
    /// </summary>
    private void ApplyLibraryNavMode()
    {
        bool split = AppServices.Settings.Current.SplitMediaKindLibraries;

        // 先摘掉动态插入的视频库项（切回来时可能已存在）
        if (_videoNavItem is not null)
        {
            NavView.MenuItems.Remove(_videoNavItem);
            _videoNavItem = null;
        }

        if (split)
        {
            LibraryNavItem.Content = "照片库";
            LibraryNavItem.Tag = "library-photo";
            LibraryNavItem.Icon = new FontIcon { Glyph = "\uE91B" };   // 相机/照片
            ToolTipService.SetToolTip(LibraryNavItem, "照片库：只显示照片（图片）");

            if (_videoNavItem is null)
            {
                _videoNavItem = new NavigationViewItem
                {
                    Content = "视频库",
                    Tag = "library-video",
                    Icon = new FontIcon { Glyph = "\uE714" },             // 影片
                };
                ToolTipService.SetToolTip(_videoNavItem, "视频库：只显示视频 / 音频");
            }
            var index = NavView.MenuItems.IndexOf(LibraryNavItem);
            if (index >= 0 && !NavView.MenuItems.Contains(_videoNavItem))
                NavView.MenuItems.Insert(index + 1, _videoNavItem);
        }
        else
        {
            LibraryNavItem.Content = "素材库";
            LibraryNavItem.Tag = "library";
            LibraryNavItem.Icon = new SymbolIcon(Symbol.Pictures);
            ToolTipService.SetToolTip(LibraryNavItem, "素材库：照片和视频放在一起");
        }
    }

    /// <summary>设置页切换「照片 / 视频分成两个库」后调用。</summary>
    public void RefreshLibraryNavMode()
    {
        ApplyLibraryNavMode();
        var current = ViewModel.SelectedNavId;
        string? target = null;
        if (Core.Models.LibraryScopeRules.FromViewId(current) != Core.Models.LibraryScope.All &&
            !AppServices.Settings.Current.SplitMediaKindLibraries)
        {
            target = "library";
        }
        else if (current is "library" && AppServices.Settings.Current.SplitMediaKindLibraries)
        {
            target = Core.Models.LibraryScopeRules.ToViewId(Core.Models.LibraryScope.Photos);
        }

        if (target is null) return;

        // 关键：分库切换时导航项的 Tag 是就地改写的（同一个 NavigationViewItem 对象被重新打 tag），
        // 直接把 SelectedItem 指回"已经选中的同一项"不会触发 SelectionChanged，
        // 于是 LibraryPage.ApplyNavScope 永远不会被调用 —— 这就是"切成合并显示后素材库只剩照片库"的原因。
        // 所以这里必须显式走一遍导航：更新选中项 + 落到设置 + 通知页面换范围。
        ViewModel.SelectedNavId = target;
        PersistNavId(target);
        SyncNavSelection(target);
        NavigateTo(target);
    }

    private void SyncNavSelection(string viewId)
    {
        foreach (var menuItem in NavView.MenuItems.Concat(NavView.FooterMenuItems))
        {
            if (menuItem is NavigationViewItem { Tag: string tag } item && tag == viewId)
            {
                if (!ReferenceEquals(NavView.SelectedItem, item)) NavView.SelectedItem = item;
                return;
            }
        }
    }

    /// <summary>跳到照片库 / 视频库（导卡完成后按素材类型自动切换）。</summary>
    public void OpenLibraryScope(Core.Models.LibraryScope scope)
    {
        var viewId = Core.Models.LibraryScopeRules.ToViewId(scope);
        // 关闭分库模式时统一回"素材库"
        if (!AppServices.Settings.Current.SplitMediaKindLibraries) viewId = "library";

        // 防抖：导入完成后的自动切库延迟 1.2s 生效；期间用户若自己点了别的库，就不覆盖。
        var requestedFrom = ViewModel.SelectedNavId;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(1200);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!string.Equals(ViewModel.SelectedNavId, requestedFrom, StringComparison.Ordinal)) return;
            ViewModel.SelectedNavId = viewId;
            PersistNavId(viewId);
            NavigateTo(viewId);
            SyncNavSelection(viewId);
        };
        timer.Start();
    }

    /// <summary>
    /// 导卡完成后打开临时素材库标签页：不切库范围，标签页自己按 library_id 过滤，
    /// 关闭时会询问是否把临时库合并进主素材库。
    /// </summary>
    public void OpenTempLibrary(Core.Models.TempLibraryInfo info)
    {
        Views.LibraryPage.PendingTempLibraryId = info.Id;
        Views.LibraryPage.PendingTempLibraryTitle = info.Name;
        ViewModel.SelectedNavId = "library";
        PersistNavId("library");
        SyncNavSelection("library");
        NavigateTo("library");
    }

    private void BackToLibrary_Click(object sender, RoutedEventArgs e) => SyncNavSelection("library");

    /// <summary>
    /// 引导期间关掉 Mica：Mica 跟随系统深色，导航栏与状态栏透过深色背板发黑，
    /// 和浅色引导页割裂。切成纯色背板（用 RootGrid 的浅色主题底），结束后再恢复。
    /// </summary>
    private static void UseSolidBackdropForOnboarding(bool solid)
    {
        try
        {
            if (App.MainWindow is null) return;
            if (solid) App.MainWindow.SystemBackdrop = null;
            else _ = AppServices.WindowChrome.RestoreBackdropAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("切换引导页背板失败", ex);
        }
    }

    /// <summary>供子页面跳转（例如 AI 队列 → 设置）。</summary>
    public void NavigateToView(string viewId) => SyncNavSelection(viewId);

    /// <summary>引导结束：回到素材库（选中项没变也要强制导航一次）。</summary>
    public void LeaveOnboarding()
    {
        try
        {
            UseSolidBackdropForOnboarding(false);
            PersistNavId("library");
            SyncNavSelection("library");
            NavigateTo("library");
        }
        catch (Exception ex)
        {
            Log.Warn("引导结束后返回素材库失败", ex);
        }
    }

    /// <summary>打开新用户引导（首次启动 / 设置里重新播放）。</summary>
    /// <param name="replay">true = 用户主动重播（结束后恢复原主题）；false = 首次引导（结束切深色）。</param>
    public void ShowOnboarding(bool replay = false)
    {
        try
        {
            OnboardingPage.EnterReplay = replay;

            // 引导期间固定浅色：演示动画是浅色扁平风，右侧面板也跟着浅色才不割裂。
            // persist:false —— 不覆盖用户已保存的主题，结束后再决定。
            _ = AppServices.Design.SetThemeModeAsync("light", persist: false);

            UseSolidBackdropForOnboarding(true);
            Log.Info($"[onboarding] 打开引导页（{(replay ? "重播" : "首次启动")}）");
            if (ContentFrame.CurrentSourcePageType != typeof(OnboardingPage))
                ContentFrame.Navigate(typeof(OnboardingPage), null,
                    new Microsoft.UI.Xaml.Media.Animation.EntranceNavigationTransitionInfo());
        }
        catch (Exception ex)
        {
            Log.Warn("打开新用户引导失败", ex);
        }
    }

    private static readonly Dictionary<string, Func<UIElement>> ViewFactories = new();

    /// <summary>视图注册：还没做成 Page 的视图可以挂到这里。</summary>
    public static void RegisterView(string viewId, Func<UIElement> factory) => ViewFactories[viewId] = factory;

    private static string ViewText(string viewId) => viewId switch
    {
        "timeline" => "时间线",
        "map" => "地图",
        "duplicates" => "重复项",
        "aiqueue" => "AI 队列",
        "settings" => "设置",
        _ => viewId,
    };

    // ==================================================================================
    //  扫描 / AI 队列
    // ==================================================================================
    private async void ScanButton_Click(object sender, RoutedEventArgs e) => await PickAndScanLibraryAsync();

    /// <summary>刷新：对所有已添加的媒体库做一次增量扫描（不弹目录选择）。</summary>
    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        var libraries = AppServices.Settings.Current.Libraries;
        if (libraries.Count == 0)
        {
            AppEvents.SetStatus("还没有媒体库，先点「扫描」选择一个文件夹");
            return;
        }
        try
        {
            int added = 0, found = 0;
            foreach (var library in libraries)
            {
                AppEvents.ReportScan(new ScanStatus
                {
                    IsActive = true,
                    IsIndeterminate = true,
                    Text = $"正在刷新 {library.Name} …",
                });
                var progress = new Progress<ScanProgress>(p => AppEvents.ReportScan(new ScanStatus
                {
                    IsActive = true,
                    IsIndeterminate = p.Total <= 0,
                    Percent = p.Percent,
                    Text = $"{library.Name} · {p.Phase} · {p.Processed}/{p.Total}",
                }));
                var result = await AppServices.Library.ScanLibraryAsync(library, AppServices.NewScanOptions(), progress);
                added += result.Added;
                found += result.MediaFound;
            }
            AppEvents.ReportScan(new ScanStatus
            {
                IsActive = false,
                Text = $"刷新完成：{found} 个媒体文件（新增 {added}）",
            });
            AppEvents.RaiseLibraryContentChanged();
            _ = ViewModel.RefreshCacheSizeAsync();
            if (added == 0) AppEvents.SetStatus("没有发现新文件（已是最新索引）");
        }
        catch (Exception ex)
        {
            Log.Warn("刷新媒体库失败", ex);
            AppEvents.ReportScan(new ScanStatus { IsActive = false });
            AppEvents.SetError($"刷新失败：{ex.Message}");
        }
    }

    private async Task PickAndScanLibraryAsync()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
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
            _ = ViewModel.RefreshCacheSizeAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("扫描媒体库失败", ex);
            AppEvents.ReportScan(new ScanStatus { IsActive = false });
            AppEvents.SetError($"扫描失败：{ex.Message}");
        }
    }

    private void AiButton_Click(object sender, RoutedEventArgs e) => SyncNavSelection("aiqueue");

    // ==================================================================================
    //  全屏预览
    // ==================================================================================
    /// <summary>由素材库 / 检视面板调用：用当前列表打开全屏预览。</summary>
    private QuickLookWindow? _quickLook;

    public void ShowPreview(IReadOnlyList<MediaAsset> assets, int index)
    {
        if (assets.Count == 0) return;
        _lastFocusBeforePreview = FocusManager.GetFocusedElement();
        Preview.Show(assets, index);
    }

    private object? _lastFocusBeforePreview;

    public bool IsQuickLookOpen => _quickLook is not null;

    /// <summary>空格快速预览：独立的小窗口（类 macOS Quick Look），不占用全屏预览层。</summary>
    public void ToggleQuickLook(MediaAsset asset)
    {
        if (_quickLook is not null)
        {
            _quickLook.Close();
            _quickLook = null;
            return;
        }
        _quickLook = new QuickLookWindow();
        _quickLook.Closed += (_, _) =>
        {
            _quickLook = null;
            if (ContentFrame.Content is LibraryPage lp) lp.FocusGrid();
        };
        _quickLook.Show(asset);
    }

    public void ClosePreview()
    {
        Preview.Close();
        var focus = _lastFocusBeforePreview;
        _lastFocusBeforePreview = null;
        if (focus is Microsoft.UI.Xaml.Controls.Control control && control.FocusState != FocusState.Unfocused)
            return;
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (ContentFrame.Content is LibraryPage lp) lp.FocusGrid();
        });
    }

    public bool IsPreviewOpen => Preview.ViewModel.IsOpen;

    /// <summary>
    /// 预览层键盘兜底：正常情况下按键在 PreviewOverlay 内部处理（会标记 Handled）；
    /// 一旦焦点跑到 ScrollViewer 之类的元素上丢了上下文，这里补一次 Esc / ← / →。
    /// </summary>
    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Preview.ViewModel.IsOpen)
        {
            switch (e.Key)
            {
                case VirtualKey.Escape:
                case VirtualKey.Space:
                    Preview.Close();
                    e.Handled = true;
                    break;
                case VirtualKey.Left:
                    Preview.ViewModel.Previous();
                    e.Handled = true;
                    break;
                case VirtualKey.Right:
                    Preview.ViewModel.Next();
                    e.Handled = true;
                    break;
            }
            return;
        }

        if (e.Key != VirtualKey.Space) return;
        if (FocusManager.GetFocusedElement() is TextBox or PasswordBox or RichEditBox or ComboBox) return;
        if (ContentFrame.Content is LibraryPage library && library.TryQuickLook())
        {
            e.Handled = true;
        }
        else if (ContentFrame.Content is SoundLibraryPage sound && sound.TryTogglePlayback())
        {
            e.Handled = true;
        }
    }
}