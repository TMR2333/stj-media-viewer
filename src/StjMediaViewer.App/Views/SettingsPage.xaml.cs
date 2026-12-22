using System.Diagnostics;
using StjMediaViewer.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Util;
using Windows.Storage.Pickers;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 设置页：AI 接入（核心）/ 设计语言 / 媒体库 / 工具链 / 关于。
/// 所有输入即时写回 <see cref="SettingsViewModel"/> 并防抖保存；页面不做业务判断。
/// </summary>
/// <summary>设置左侧导航项（分类标题 + 图标）。</summary>
public sealed record SettingsNavEntry(string Title, string Glyph);

public sealed partial class SettingsPage : Page
{
    private bool _loadedOnce;
    private bool _suppressUiEvents;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyDemoScroll();
        Loaded += (_, _) => RunExchangeDemoIfRequested();
        Loaded += OnLoaded;
        Loaded += (_, _) => DispatcherQueue.TryEnqueue(BuildSettingsNav);
        Loaded += (_, _) => ViewModel.RefreshVisualSearchIndexText();
        Loaded += (_, _) => RunVisualSearchDemoIfRequested();
    }

    public SettingsViewModel ViewModel => SettingsViewModel.Shared;

    public Services.VideoProxyBatchService Proxy => AppServices.VideoProxyBatch;

    private readonly System.Collections.Generic.List<Microsoft.UI.Xaml.Controls.Control> _settingsSections = new();

    private void BuildSettingsNav()
    {
        try
        {
            _settingsSections.Clear();
            Collect(PageContent);
            SettingsNav.ItemsSource = _settingsSections
                .OfType<Controls.SectionCard>()
                .Select(c => new SettingsNavEntry(c.Header, CardGlyphOf(c)))
                .ToList();
            if (SettingsNav.Items.Count > 0) SettingsNav.SelectedIndex = 0;

            void Collect(DependencyObject node)
            {
                var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                {
                    var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i);
                    if (child is Controls.SectionCard card) _settingsSections.Add(card);
                    else Collect(child);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("构建设置导航失败", ex);
        }
    }

    /// <summary>优先用 SectionCard 自带的图标，保证左侧导航与卡片标题图标一致。</summary>
    private static string CardGlyphOf(Controls.SectionCard card)
    {
        var glyph = card.Glyph;
        return string.IsNullOrWhiteSpace(glyph) ? GlyphFor(card.Header) : glyph;
    }

    private static string GlyphFor(string header)
    {
        var h = header ?? "";
        if (h.Contains("LUT", StringComparison.OrdinalIgnoreCase)) return "\uE790";
        if (h.Contains("设备")) return "\uE7F8";
        if (h.Contains("工具") || h.Contains("缓存")) return "\uE90F";
        if (h.Contains("迁移") || h.Contains("备份")) return "\uE8F1";
        if (h.Contains("声音") || h.Contains("音频")) return "\uE8D6";
        if (h.Contains("AI", StringComparison.OrdinalIgnoreCase)) return "\uE9D2";
        if (h.Contains("字体") || h.Contains("外观") || h.Contains("界面")) return "\uE8D2";
        if (h.Contains("地图") || h.Contains("定位")) return "\uE707";
        if (h.Contains("画面") || h.Contains("搜索")) return "\uE8B6";
        if (h.Contains("更新")) return "\uE895";
        if (h.Contains("迁移") || h.Contains("数据") || h.Contains("导入")) return "\uE8F1";
        if (h.Contains("云")) return "\uE753";
        if (h.Contains("关于") || h.Contains("版本")) return "\uE946";
        return "\uE8A5";
    }

    private void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        try
        {
            var query = SettingsSearch.Text?.Trim() ?? "";
            if (_settingsSections.Count == 0) return;

            if (query.Length == 0)
            {
                SettingsNav.ItemsSource = _settingsSections
                    .OfType<Controls.SectionCard>()
                    .Select(c => new SettingsNavEntry(c.Header, CardGlyphOf(c)))
                    .ToList();
                foreach (var c in _settingsSections)
                {
                    c.Visibility = Visibility.Visible;
                    c.Opacity = 1;
                }
                return;
            }

            var matched = _settingsSections
                .Where(c => c is Controls.SectionCard card &&
                            (card.Header?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                             card.Subtitle?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
                .Select(c => (Controls.SectionCard)c)
                .ToList();

            SettingsNav.ItemsSource = matched.Select(c => new SettingsNavEntry(c.Header, CardGlyphOf(c))).ToList();
            // 搜索时保留全部卡片在滚动流里（未命中的淡出），有结果就平滑滚到第一个命中项。
            var matchedSet = new System.Collections.Generic.HashSet<object>(matched.Cast<object>());
            foreach (var c in _settingsSections)
                c.Opacity = matched.Count == 0 || matchedSet.Contains(c) ? 1 : 0.28;
            if (matched.Count > 0) ScrollToCard(matched[0]);
        }
        catch (Exception ex)
        {
            Log.Warn("搜索设置失败", ex);
        }
    }

    private void SettingsNav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = SettingsNav.SelectedIndex;
        if (index < 0) return;
        var visible = _settingsSections.Where(c => c.Visibility != Visibility.Collapsed || true).ToList();
        if (index >= visible.Count) return;
        var card = visible[index];

        // 连续滚动：所有分区常驻同一滚动流，选中左侧导航时平滑滚动定位到对应卡片。
        try
        {
            foreach (var section in _settingsSections)
                section.Visibility = Visibility.Visible;
            ScrollToCard(card);
        }
        catch (Exception ex)
        {
            Log.Warn("切换设置分区失败", ex);
        }
    }

    /// <summary>把指定设置卡片平滑滚动到视口顶部（WinUI 自带的 BringIntoView 动画）。</summary>
    private void ScrollToCard(Microsoft.UI.Xaml.Controls.Control card)
    {
        try
        {
            card.StartBringIntoView(new Microsoft.UI.Xaml.BringIntoViewOptions
            {
                AnimationDesired = true,
                VerticalAlignmentRatio = 0.0,
                HorizontalAlignmentRatio = 0.0,
            });
        }
        catch (Exception ex)
        {
            Log.Warn("滚动到设置分区失败", ex);
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        PageLayout.Fit(PageScroll, PageContent);
        if (_loadedOnce) return;
        _loadedOnce = true;

        _suppressUiEvents = true;
        try
        {
            await ViewModel.LoadAsync();
            ApiKeyBox.Password = ViewModel.ApiKey;
            MapApiKeyBox.Password = ViewModel.MapApiKey;
            LoadFontUi();
            ThemeModeBox.SelectedIndex = ViewModel.ThemeMode switch
            {
                "light" => 1,
                "dark" => 2,
                _ => 0,
            };
            BackdropBox.SelectedIndex = (AppServices.Settings.Current.BackdropMode ?? "mica").ToLowerInvariant() switch
            {
                "acrylic" => 1,
                "none" => 2,
                _ => 0,
            };
            UpdateBackdropNote();
            DragModeBox.SelectedIndex = ViewModel.DragFileMode switch
            {
                "raw" => 1,
                "jpeg" => 2,
                "main" => 3,
                _ => 0,
            };
            DoubleClickOpenBox.SelectedIndex =
                string.Equals(AppServices.Settings.Current.DoubleClickOpenMode, "builtin", StringComparison.OrdinalIgnoreCase)
                    ? 1 : 0;
            LoadProxyUi();
            LoadLocalSendUi();
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    // ==================================================================================
    //  AI 接入
    // ==================================================================================
    private void Provider_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) ViewModel.ApplyProviderPreset(id);
    }

    private void MapApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        ViewModel.SetMapApiKey(MapApiKeyBox.Password);
        ViewModel.ScheduleSave();
    }

    private async void GeoInfDel_Click(object sender, RoutedEventArgs e)
    {
        try { await ViewModel.DeleteAllGeoListAsync(); }
        catch (Exception ex) { Log.Warn("清理地图数据失败", ex); }
    }

    private async void UpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.CheckUpdateAsync();
    }

    private async void UpdateInstall_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.DownloadAndInstallUpdateAsync();
    }

    private async void VisualSearchDownload_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.DownloadVisualSearchModelAsync();
    }

    private async void VisualSearchVerify_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.VerifyVisualSearchModelAsync();
    }

    private async void VisualSearchDelete_Click(object sender, RoutedEventArgs e)
    {
        var ok = await AppServices.Dialogs.ConfirmAsync("删除画面搜索模型", "删除已下载的本地模型文件？下次使用需要重新下载。", "删除", "取消");
        if (ok) await ViewModel.DeleteVisualSearchModelAsync();
    }

    private void VisualSearchOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.OpenVisualSearchModelFolder();
    }

    private async void VisualSearchIndex_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.BuildVisualSearchIndexAsync();
    }

    private async void AmapPlace_Click(object sender, RoutedEventArgs e)
    {
        try { await ViewModel.AmapPlaceFillAsync(); }
        catch (Exception ex) { AppEvents.SetError("高德反查失败：" + ex.Message); }
    }

    private async void Backfill_Click(object sender, RoutedEventArgs e)
    {
        try { await ViewModel.ToggleBackfillAsync(); }
        catch (Exception ex) { Log.Warn("补齐地图位置失败", ex); }
    }

    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        ViewModel.SetApiKey(ApiKeyBox.Password);
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e) => await ViewModel.TestConnectionAsync();

    private void Concurrency_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => SetInt(args.NewValue, v => ViewModel.Concurrency = v);

    private void Timeout_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => SetInt(args.NewValue, v => ViewModel.TimeoutSeconds = v);

    private void MaxImageDimension_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => SetInt(args.NewValue, v => ViewModel.MaxImageDimension = v);

    private void JpegQuality_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => SetInt(args.NewValue, v => ViewModel.JpegQuality = v);

    private void DailyLimit_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => SetInt(args.NewValue, v => ViewModel.DailyCallLimit = v);

    private void SetInt(double value, Action<int> apply)
    {
        if (_suppressUiEvents) return;
        if (double.IsNaN(value)) return;
        apply((int)Math.Round(value));
    }

    // ==================================================================================
    //  外观（明暗；设计语言已收敛为单一 Fluent）
    // ==================================================================================
    private void DragMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (DragModeBox.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
        ViewModel.DragFileMode = mode;
        AppEvents.SetStatus(mode switch
        {
            "raw" => "拖拽：只带 RAW",
            "jpeg" => "拖拽：只带 JPEG",
            "main" => "拖拽：只带主文件",
            _ => "拖拽：RAW + JPEG 一起",
        });
    }

    private async void DoubleClickOpen_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (DoubleClickOpenBox.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
        AppServices.Settings.Current.DoubleClickOpenMode = string.Equals(mode, "builtin", StringComparison.OrdinalIgnoreCase)
            ? "builtin" : "system";
        await SaveQuietAsync();
        AppEvents.SetStatus(AppServices.Settings.Current.DoubleClickOpenMode == "system"
            ? "素材双击已改为：系统默认应用打开"
            : "素材双击已改为：内置预览");
    }

    private void LoadProxyUi()
    {
        var s = AppServices.Settings.Current.VideoProxy;
        QuickLookProxySwitch.IsOn = s.AutoUseInQuickLook;
        ProxyWidthBox.Value = s.HighSpecMinWidth;
    }

    private void LoadLocalSendUi()
    {
        var s = AppServices.Settings.Current.LocalSend;
        LocalSendEnabledSwitch.IsOn = s.Enabled;
        LocalSendAliasBox.Text = s.Alias ?? "";
        LocalSendPortBox.Value = s.Port;
        LocalSendPinBox.Text = s.Pin ?? "";
        LocalSendTempSwitch.IsOn = s.ReceiveToTempLibrary;
        LocalSendXmpSwitch.IsOn = s.ShareIncludeXmp;
        LocalSendStatusText.Text = AppServices.LocalSend.StatusText;
    }

    private async Task SaveQuietAsync()
    {
        try { await AppServices.Settings.SaveAsync(); }
        catch (Exception ex) { Log.Warn("保存设置失败", ex); }
    }

    private async void QuickLookProxy_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        AppServices.Settings.Current.VideoProxy.AutoUseInQuickLook = QuickLookProxySwitch.IsOn;
        await SaveQuietAsync();
    }

    private async void ProxyWidth_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_suppressUiEvents || double.IsNaN(args.NewValue)) return;
        AppServices.Settings.Current.VideoProxy.HighSpecMinWidth = (int)Math.Clamp(Math.Round(args.NewValue), 0, 16384);
        await SaveQuietAsync();
    }

    private async void ScanProxy_Click(object sender, RoutedEventArgs e) => await Proxy.ScanAsync();

    private async void BuildProxy_Click(object sender, RoutedEventArgs e) => await Proxy.BuildAsync();

    private void CancelProxy_Click(object sender, RoutedEventArgs e) => Proxy.Cancel();

    private void OpenProxyFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppServices.VideoProxy.ProxyDirectory);
            OpenFolder(AppServices.VideoProxy.ProxyDirectory);
        }
        catch (Exception ex)
        {
            Log.Warn("打开代理目录失败", ex);
            AppEvents.SetError("无法打开代理目录");
        }
    }

    private async void SaveLocalSend_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var s = AppServices.Settings.Current.LocalSend;
            s.Enabled = LocalSendEnabledSwitch.IsOn;
            s.Alias = string.IsNullOrWhiteSpace(LocalSendAliasBox.Text) ? null : LocalSendAliasBox.Text.Trim();
            s.Port = double.IsNaN(LocalSendPortBox.Value) ? 53317
                : (int)Math.Clamp(Math.Round(LocalSendPortBox.Value), 1024, 65535);
            s.Pin = string.IsNullOrWhiteSpace(LocalSendPinBox.Text) ? null : LocalSendPinBox.Text.Trim();
            s.ReceiveToTempLibrary = LocalSendTempSwitch.IsOn;
            s.ShareIncludeXmp = LocalSendXmpSwitch.IsOn;
            await AppServices.Settings.SaveAsync();
            await AppServices.LocalSend.RestartAsync();
            LocalSendStatusText.Text = AppServices.LocalSend.StatusText;
            AppEvents.SetStatus("LocalSend 设置已保存并应用");
        }
        catch (Exception ex)
        {
            Log.Warn("保存 LocalSend 设置失败", ex);
            LocalSendStatusText.Text = "保存失败：" + ex.Message;
        }
    }

    private async void ThemeMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (ThemeModeBox.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
        await ViewModel.ApplyThemeModeAsync(mode);
    }

    /// <summary>窗口背板：云母 / 亚克力 / 纯色，立即生效并持久化。</summary>
    private async void Backdrop_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (BackdropBox.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
        try
        {
            AppServices.Settings.Current.BackdropMode = mode;
            await AppServices.Settings.SaveAsync();
            await AppServices.WindowChrome.RefreshBackdropAsync();
            UpdateBackdropNote();
        }
        catch (Exception ex)
        {
            Log.Warn("切换窗口背板失败", ex);
        }
    }

    /// <summary>如实显示背板是否被系统降级，避免用户以为"设置没生效"。</summary>
    private void UpdateBackdropNote()
    {
        try
        {
            var requested = (AppServices.Settings.Current.BackdropMode ?? "mica").ToLowerInvariant();
            var applied = AppServices.WindowChrome.AppliedBackdrop;
            BackdropNote.Text = requested switch
            {
                "none" => "纯色模式：不使用系统模糊背板",
                _ when applied == "none" => "当前系统不支持该效果，已回退纯色（云母 / 亚克力需要 Windows 11 22000+）",
                _ when applied == "acrylic" && requested == "mica" => "云母不可用，已回退为亚克力",
                "acrylic" => "已应用亚克力模糊背板",
                _ => "已应用云母（Mica）背板",
            };
        }
        catch (Exception ex)
        {
            Log.Warn("更新背板提示失败", ex);
        }
    }


    // ==================================================================================
    //  自定义字体
    // ==================================================================================
    private void LoadFontUi()
    {
        _suppressUiEvents = true;
        try
        {
            var vm = ViewModel;
            FillFontBox(FontFamilyBox, vm.FontFamily);
            FillFontBox(FontTitleBox, vm.FontTitle);
            FillFontBox(FontSubtitleBox, vm.FontSubtitle);
            FillFontBox(FontBodyBox, vm.FontBody);
            FillFontBox(FontCaptionBox, vm.FontCaption);
            UpdateFontPreview();
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void FillFontBox(ComboBox box, string selected)
    {
        box.Items.Clear();
        foreach (var family in ViewModel.FontFamilies) box.Items.Add(family);
        box.SelectedItem = selected;
        if (box.SelectedIndex < 0) box.SelectedIndex = 0;
    }

    private static FontFamily ResolveFontFamily(string? label)
        => string.IsNullOrWhiteSpace(label) || label == SettingsViewModel.FontDefaultLabel
            ? new FontFamily("Segoe UI Variable Text")
            : new FontFamily(label);

    private void UpdateFontPreview()
    {
        var body = ResolveFontFamily(ViewModel.FontPerRole ? ViewModel.FontBody : ViewModel.FontFamily);
        var title = ResolveFontFamily(ViewModel.FontPerRole ? ViewModel.FontTitle : ViewModel.FontFamily);
        FontPreviewTitle.FontFamily = title;
        FontPreviewBody.FontFamily = body;
    }

    private async void FontFamily_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (FontFamilyBox.SelectedItem is not string family) return;
        ViewModel.FontFamily = family;
        UpdateFontPreview();
        await ViewModel.ApplyFontSettingsAsync();
    }

    private async void FontRole_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (sender is not ComboBox { SelectedItem: string family } box) return;
        switch (box.Tag as string)
        {
            case "title": ViewModel.FontTitle = family; break;
            case "subtitle": ViewModel.FontSubtitle = family; break;
            case "body": ViewModel.FontBody = family; break;
            case "caption": ViewModel.FontCaption = family; break;
        }
        UpdateFontPreview();
        await ViewModel.ApplyFontSettingsAsync();
    }

    // ==================================================================================
    //  媒体库
    // ==================================================================================
    private async void AddExcludedFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            await ViewModel.AddExcludedFolderAsync(folder.Path);
        }
        catch (Exception ex)
        {
            Log.Warn("选择排除文件夹失败", ex);
            AppEvents.SetError($"选择文件夹失败：{ex.Message}");
        }
    }

    private async void RemoveExcludedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string folder })
            await ViewModel.RemoveExcludedFolderAsync(folder);
    }

    private async void AddLibrary_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            await ViewModel.AddLibraryAsync(folder.Path);
        }
        catch (Exception ex)
        {
            Log.Warn("选择媒体库文件夹失败", ex);
            AppEvents.SetError($"选择文件夹失败：{ex.Message}");
        }
    }

    private async void RescanLibrary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LibraryItemViewModel item)
            await ViewModel.RescanAsync(item);
    }

    private async void LoadDeviceAliases_Click(object sender, RoutedEventArgs e)
        => await ViewModel.LoadDeviceAliasesAsync();

    private async void SaveDeviceAliases_Click(object sender, RoutedEventArgs e)
        => await ViewModel.SaveDeviceAliasesAsync();

    private async void LoadDeviceLuts_Click(object sender, RoutedEventArgs e)
        => await ViewModel.LoadDeviceLutBindingsAsync();

    private void SuggestSonyLuts_Click(object sender, RoutedEventArgs e) => ViewModel.SuggestSonyLuts();

    private async void SaveDeviceLuts_Click(object sender, RoutedEventArgs e)
        => await ViewModel.SaveDeviceLutBindingsAsync();

    private void ResetDeviceLuts_Click(object sender, RoutedEventArgs e) => ViewModel.ResetDeviceLutBindings();

    private void ResetDeviceAliases_Click(object sender, RoutedEventArgs e)
        => ViewModel.ResetDeviceAliases();

    private async void RelocateLibrary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LibraryItemViewModel item) return;
        try
        {
            var picker = new FolderPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeFilter.Add("*");
            picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            await ViewModel.RelocateLibraryAsync(item, folder.Path);
        }
        catch (Exception ex)
        {
            Log.Warn("选择新目录失败", ex);
            AppEvents.SetError($"选择目录失败：{ex.Message}");
        }
    }

    private async void PurgeLibrary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LibraryItemViewModel item)
            await ViewModel.PurgeMissingAsync(item);
    }

    private async void RemoveLibrary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LibraryItemViewModel item)
            await ViewModel.RemoveLibraryAsync(item);
    }

    // ==================================================================================
    //  工具链 / 缓存 / 保存
    // ==================================================================================
    private async void ReloadFfmpeg_Click(object sender, RoutedEventArgs e) => await ViewModel.ReloadFfmpegAsync();

    /// <summary>截图/验收用：STJ_DEMO_SETTINGS_CACHE=1 滚到缓存区；STJ_DEMO_SETTINGS_DEVICES=1 滚到设备名称区。</summary>
    /// <summary>
    /// 验收用（无 GUI 自动化时验证 CLIP 链路）：
    /// STJ_DEMO_VISUAL_INDEX=1 建立索引，STJ_DEMO_VISUAL_QUERY=红色 跑一次检索并写日志。
    /// </summary>
    private async void RunVisualSearchDemoIfRequested()
    {
        if (Environment.GetEnvironmentVariable("STJ_DEMO_VISUAL_INDEX") != "1") return;
        try
        {
            await Task.Delay(400);
            var limitText = Environment.GetEnvironmentVariable("STJ_DEMO_VISUAL_LIMIT");
            var limit = int.TryParse(limitText, out var parsed) ? parsed : 0;
            if (limit > 0)
            {
                var report = new Progress<string>(message => Log.Info("演示：" + message));
                await StjMediaViewer.App.Services.VisualSearchService.IndexMissingAsync(report, limit);
            }
            else
            {
                await ViewModel.BuildVisualSearchIndexAsync();
            }
            Log.Info("演示：索引结果 " + ViewModel.VisualSearchIndexText);

            var query = Environment.GetEnvironmentVariable("STJ_DEMO_VISUAL_QUERY");
            if (string.IsNullOrWhiteSpace(query)) query = "红色";
            var ids = await StjMediaViewer.App.Services.VisualSearchService.SearchAsync(query, 5);
            Log.Info($"演示：画面搜索“{query}”命中 {ids.Count} 条");
            foreach (var id in ids)
            {
                var asset = await AppServices.Store.GetAsync(id);
                Log.Info($"    命中 {id} {asset?.FileName}");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("演示：画面搜索失败", ex);
        }
    }

    private void ApplyDemoScroll()
    {
        var cache = Environment.GetEnvironmentVariable("STJ_DEMO_SETTINGS_CACHE") == "1";
        var devices = Environment.GetEnvironmentVariable("STJ_DEMO_SETTINGS_DEVICES") == "1";
        var luts = Environment.GetEnvironmentVariable("STJ_DEMO_SETTINGS_LUT") == "1";
        var split = Environment.GetEnvironmentVariable("STJ_DEMO_SETTINGS_SPLIT") == "1";
        var exchange = Environment.GetEnvironmentVariable("STJ_DEMO_SETTINGS_EXCHANGE") == "1";
        var localSend = Environment.GetEnvironmentVariable("STJ_DEMO_SETTINGS_LS") == "1";
        var proxy = Environment.GetEnvironmentVariable("STJ_DEMO_SETTINGS_PROXY") == "1";
        var license = Environment.GetEnvironmentVariable("STJ_DEMO_SETTINGS_LICENSE") == "1";
        if (!cache && !devices && !luts && !split && !exchange && !localSend && !proxy && !license) return;

        DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(1600);
            if (FindScrollViewer(this) is not { } scroll) return;
            if (cache)
            {
                scroll.ChangeView(null, scroll.ScrollableHeight, null);
                return;
            }
            if (license)
            {
                var aboutCard = _settingsSections.OfType<Controls.SectionCard>()
                    .FirstOrDefault(c => c.Header?.Contains("关于") == true);
                if (aboutCard is not null)
                {
                    ScrollToCard(aboutCard);
                    await Task.Delay(900);
                    scroll.ChangeView(null, scroll.ScrollableHeight, null);
                    return;
                }
            }

            // 设备名称卡片：按"设备"标题找到它在滚动内容里的位置
            var targetText = license ? "许可证与分发"
                : localSend ? "LocalSend 远程导入"
                : proxy ? "视频预览代理"
                : exchange ? "设置与图片数据迁移"
                : split ? "照片 / 视频分成两个库" : luts ? "设备 ↔ LUT 绑定" : "设备名称";
            if (FindTextBlock(this, targetText) is { } heading && scroll.Content is UIElement content)
            {
                try
                {
                    var transform = heading.TransformToVisual(content);
                    var offset = transform.TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                    scroll.ChangeView(null, Math.Max(0, offset - 40), null, true);
                }
                catch { }
            }
        });
    }

    private static TextBlock? FindTextBlock(DependencyObject root, string text)
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock tb && tb.Text == text) return tb;
            if (FindTextBlock(child, text) is { } found) return found;
        }
        return null;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindScrollViewer(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i)) is { } found)
                return found;
        }
        return null;
    }

    private async void ClearCache_Click(object sender, RoutedEventArgs e) => await ViewModel.ClearCacheAsync();

    private async void PickCacheFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
            };
            picker.FileTypeFilter.Add("*");
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            ViewModel.CachePath = folder.Path;
            ViewModel.ScheduleSave();
        }
        catch (Exception ex)
        {
            Core.Util.Log.Warn("选择缓存目录失败", ex);
        }
    }

    private void ResetCacheFolder_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ResetCachePath();
        ViewModel.ScheduleSave();
    }

    private async void CleanCacheNow_Click(object sender, RoutedEventArgs e) => await ViewModel.CleanCacheNowAsync();

    private void ReplayOnboarding_Click(object sender, RoutedEventArgs e) => ViewModel.ReplayOnboarding();

    private void Warmup_Click(object sender, RoutedEventArgs e)
    {
        try { ViewModel.ToggleWarmup(); }
        catch (Exception ex) { Core.Util.Log.Warn("启动缩略图预热失败", ex); }
    }

    private async void SaveAll_Click(object sender, RoutedEventArgs e) => await ViewModel.SaveAsync();

    // 验收用：STJ_DEMO_EXCHANGE=1 → 导出到临时文件，再按 fillEmpty 导回，验证整条 UI 链路（不弹选择框）
    private async void RunExchangeDemoIfRequested()
    {
        if (Environment.GetEnvironmentVariable("STJ_DEMO_EXCHANGE") != "1") return;
        try
        {
            await Task.Delay(2500);
            var path = Path.Combine(Path.GetTempPath(), "stj-exchange-demo.json");
            await ViewModel.ExportExchangeAsync(path);
            Core.Util.Log.Info($"[demo-exchange] 导出：{ViewModel.ExchangeStatus}");
            var preview = await ViewModel.PrepareImportAsync(path);
            if (preview is null)
            {
                Core.Util.Log.Warn($"[demo-exchange] 预览失败：{ViewModel.ExchangeStatus}");
                return;
            }
            Core.Util.Log.Info($"[demo-exchange] 预览：{preview.Summary.Replace('\n', ' ')}");
            await ViewModel.ApplyImportAsync(preview, StjMediaViewer.Core.Exchange.ExchangeMergeMode.FillEmpty);
            Core.Util.Log.Info($"[demo-exchange] 导入：{ViewModel.ExchangeStatus.Replace('\n', ' ')}");
        }
        catch (Exception ex) { Core.Util.Log.Warn("[demo-exchange] 失败", ex); }
    }

    private async void ExportExchange_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileSavePicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.SuggestedFileName = $"STJ-设置与图片数据-{DateTime.Now:yyyyMMdd-HHmmss}";
            picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            await ViewModel.ExportExchangeAsync(file.Path);
        }
        catch (Exception ex)
        {
            ViewModel.ExchangeStatus = "导出失败：" + ex.Message;
            Log.Warn("[exchange] 导出失败", ex);
        }
    }

    private async void ImportExchange_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add(".json");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            var preview = await ViewModel.PrepareImportAsync(file.Path);
            if (preview is null) return;

            var dialog = new ContentDialog
            {
                Title = "导入设置与图片数据",
                Content = new ScrollViewer
                {
                    MaxHeight = 320,
                    Content = new TextBlock
                    {
                        Text = preview.Summary,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                    },
                },
                PrimaryButtonText = "只填空字段",
                SecondaryButtonText = "覆盖已有值",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,
            };
            var choice = await dialog.ShowAsync();
            var mode = choice switch
            {
                ContentDialogResult.Primary => StjMediaViewer.Core.Exchange.ExchangeMergeMode.FillEmpty,
                ContentDialogResult.Secondary => StjMediaViewer.Core.Exchange.ExchangeMergeMode.Overwrite,
                _ => (StjMediaViewer.Core.Exchange.ExchangeMergeMode?)null,
            };
            if (mode is null) return;
            await ViewModel.ApplyImportAsync(preview, mode.Value);
        }
        catch (Exception ex)
        {
            ViewModel.ExchangeStatus = "导入失败：" + ex.Message;
            Log.Warn("[exchange] 导入失败", ex);
        }
    }

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(ViewModel.AppDataPath, "stj-media-viewer.log");

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(ViewModel.AppDataPath);

    private static void OpenFolder(string? path, string? selectFile = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            Directory.CreateDirectory(path);
            var args = $"\"{path}\"";
            if (!string.IsNullOrWhiteSpace(selectFile))
            {
                var file = Path.Combine(path, selectFile);
                if (File.Exists(file)) args = $"/select,\"{file}\"";
            }
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开目录失败", ex);
            AppEvents.SetError("无法打开目录");
        }
    }
}