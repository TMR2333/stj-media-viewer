using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using StjMediaViewer.App.Services;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Catalog;
using StjMediaViewer.Core.Geo;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace StjMediaViewer.App.Views;

public sealed partial class MapPage : Page
{
    public MicaBackdrop MicaBackdropInstance { get; } = new MicaBackdrop();
    private const string MapHostName = "stj.map";
    //缩略图专用虚拟域名：故意不做目录映射，这样请求只能走 WebResourceRequested
    private const string ThumbHostName = "stjthumb";
    private const string MapFileName = "map.html";
    private record struct LoadingState(string Information, double Progress, bool IsDone);

    private bool _initialized;
    /// <summary>准备数据时的取消令牌，切走页面时用来叫停</summary>
    private CancellationTokenSource? _pushCts;

    /// <summary>准备数据的状态
    private bool _isPush = false;

    public MapPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        AppEvents.AssetUpdated += OnGeoChanged;
        AppEvents.LibraryContentChanged += OnLibraryContentChanged;
        Unloaded += (_, _) =>
        {
            _pushCts?.Cancel();
            AppEvents.AssetUpdated -= OnGeoChanged;
            AppEvents.LibraryContentChanged -= OnLibraryContentChanged;
        };
        Inspector.PreviewRequested += (_, asset) =>
        {
            var quickLook = new QuickLookWindow();
            quickLook.Show(asset);
        };
    }
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        try
        {

            await WebView.EnsureCoreWebView2Async();
            var core = WebView.CoreWebView2;

            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = true;   // 跑通后改 false
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;
            core.Settings.IsZoomControlEnabled = false;

            var localDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Map");
            core.SetVirtualHostNameToFolderMapping(
                MapHostName, localDir, CoreWebView2HostResourceAccessKind.Allow
                );
            core.WebMessageReceived += OnWebMessageReceived;

            //拦截缩略图请求：这个域名没有目录映射，所以一定会经过这里
            core.AddWebResourceRequestedFilter(
                $"*://{ThumbHostName}/*",
                CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;

            core.NavigationCompleted += (_,args) =>
            {
                if (args.IsSuccess) Log.Info($"[map] 已载入 https://{MapHostName}/{MapFileName}");
                else Log.Warn($"[map] 导航失败 {args.WebErrorStatus}");
            };

            WebView.Source = new Uri($"http://{MapHostName}/{MapFileName}");
            Log.Info($"[map] 目录 {localDir}");

        }
        catch (Exception ex)
        {
            Log.Warn("地图页初始化失败", ex);
        }
    }
    /// <summary>
    /// 处理页面发来的消息  [函数]
    /// 参数：WebView2实例  页面消息/元数据
    /// </summary>
    private async void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs coreMsgArgs)
    {
        try
        {
            var coreMsgDoc = JsonDocument.Parse(coreMsgArgs.WebMessageAsJson);
            //解析不到 type 才退出（注意感叹号）
            if (!coreMsgDoc.RootElement.TryGetProperty("type", out var typeElement)) return;
            switch (typeElement.GetString())
            {
                case "ready":
                    await PushGeoLevelsAsync();
                    break;
                case "openAtlas":
                    await OpenAtlasAsync(coreMsgDoc.RootElement);
                    break;
                case "picked":
                    await OnPickedAsync(coreMsgDoc.RootElement);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("WebView 消息处理失败", ex);
        }
    }
    /// <summary>
    /// 向webview发送加载进度信息  [回调函数]
    /// 参数：加载状态(LoadingState类型)
    /// </summary>
    private void PostLoading(LoadingState state)
    {
        var core = WebView.CoreWebView2;
        try
        {
            var postState = JsonSerializer.Serialize(new
            {
                type = "loading",
                text = state.Information,
                ratio = Math.Clamp(state.Progress / 100.0, 0, 1),
                done = state.IsDone
            });
            core.PostWebMessageAsJson(postState);
            Log.Info($"推送加载状态成功 说明：{state.Information} 进度：{state.Progress:0.#}% 已完成？：{state.IsDone}");
        }
        catch (Exception ex)
        {
            Log.Warn("推送加载状态失败",ex);
        }
    }
    /// <summary>
    /// 向webview推送一个json，推送数据比较复杂，结构如下：
    /// 主要数据在levels中
    /// <code>
    /// {
    ///   type: "levels"                    固定值，网页靠它认出这条消息
    ///   thresholds: [7.1, 9.7, 14.2, 17.9, 20.4]
    ///                                     5 个缩放断点，网页用来算当前第几层
    ///   levels: [ ... 6 个 ... ]          代表地理分组键的L0~L5 各层数据
    ///   levelNames: [["中国"], ["河北省"]] 每层的地名清单，只给日志用，不含坐标
    /// }
    ///
    /// levels 里的一个元素：
    /// {
    ///   level: 0                          第几层（0 国 ~ 5 楼）
    ///   minzoom: 0                        这一层开始显示的缩放
    ///   maxzoom: 7.1                      到这儿就换下一层
    ///   
    ///   points: [{                        这一层全部的分组键
    ///     lat: 39.9, lon: 116.4,          该分组键的经纬度，已转成高德坐标系
    ///     count: 5231,                    该分组键包含的照片数
    ///     label: "中国"                    聚合点代号
    ///     }]  
    /// }
    /// </code>
    /// </summary>
    private async Task PushGeoLevelsAsync()
    {
        if (Interlocked.Exchange(ref _isPush, true) == true) return;

        var progress = new Progress<LoadingState>(PostLoading);
        var cts = new CancellationTokenSource(); 
        _pushCts = cts;

        try
        {
            var result = await Task.Run(() => BuildPayloadJsonAsync(progress,cts.Token), cts.Token);

            var core = WebView.CoreWebView2;
            if (core == null) return;

            core.PostWebMessageAsJson(result.Json);
            Log.Info($"[map] 已推送 {result.AssetCount} 个素材，分 6 层");
        }
        catch (OperationCanceledException)
        {
            Log.Info("[map] 数据准备已取消");
        }
        catch (Exception ex)
        {
            Log.Warn("准备地图数据失败", ex);
        }
        finally
        {
            if (ReferenceEquals(_pushCts, cts)) _pushCts = null;
            cts.Dispose();
            Interlocked.Exchange(ref _isPush, false);
        }
    }
    /// <summary>一次推送需要的东西：拼好的 JSON 和素材条数  [记录]</summary>
    private sealed record MapPayload(string Json, int AssetCount);

    
    /// <summary>读库并聚合成 6 层  [静态函数][异步]<br/>
    /// 后台执行</summary>
    private static async Task<MapPayload> BuildPayloadJsonAsync(IProgress<LoadingState> progress,CancellationToken ct)
    {
        //后台线程有自己的数据库连接，算完就释放
        using var geoStore = new GeoStore(AppServices.LibraryDatabasePath);
        progress.Report(new("初始化数据库连接",0,false));
        await geoStore.InitializeAsync();
        var dbGeoPoints = await geoStore.ListAllAssetGeoAsync();
        ct.ThrowIfCancellationRequested();

        //缩放断点随纬度变化，先用数据所在纬度当参考
        const double referenceLatitude = 38.0455;
        var zoomThresholds = BuildZoomThresholds(referenceLatitude);

        var pushLevels = new List<object>();
        var pushLevelsNames = new List<List<string>>();

        //当前遍历的层级(0~5)，来自地理分组键的下标
        for (var geoLevel = 0; geoLevel <= 5; geoLevel++)
        {
            progress.Report(new($"正在分层遍历地理分组键 （{geoLevel + 1}/{6}）", geoLevel * 100.0 / 5,false));
            ct.ThrowIfCancellationRequested();

            var geoGroups = new Dictionary<string, (string assetId,int Count, double LatSum, double LonSum, string Label)>(
                StringComparer.Ordinal);
            // 每个分组最多记 4 个素材 id，供前端缩略图失败时轮换封面
            var samplesByGroup = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            //判重
            var nameSeen = new HashSet<string>(StringComparer.Ordinal);
            pushLevelsNames.Add(new List<string>());

            //当前遍历的素材点，来自 asset_geo
            foreach (var dbGeoPoint in dbGeoPoints)
            {
                var groupKey = dbGeoPoint.Path.KeyAt(geoLevel);
                if (groupKey is null) continue;

                //坐标系转换 EXIF 存的是 WGS-84，高德瓦片是 GCJ-02，不转换会偏一条街
                var (gcjLatitude, gcjLongitude) = GeoCoordConverter.Wgs84ToGcj02(
                    dbGeoPoint.Latitude, dbGeoPoint.Longitude);
                var geoLabel = dbGeoPoint.Path.NameAt(geoLevel) ?? "";
                if (geoGroups.TryGetValue(groupKey, out var currentGroup))
                    geoGroups[groupKey] = (
                        currentGroup.assetId,
                        currentGroup.Count + 1,
                        currentGroup.LatSum + gcjLatitude,
                        currentGroup.LonSum + gcjLongitude,
                        currentGroup.Label
                        );
                else
                    geoGroups[groupKey] = (dbGeoPoint.AssetId,1, gcjLatitude, gcjLongitude, geoLabel);

                if (!samplesByGroup.TryGetValue(groupKey, out var samples))
                {
                    samples = new List<string>();
                    samplesByGroup[groupKey] = samples;
                }
                if (samples.Count < 4 && !samples.Contains(dbGeoPoint.AssetId)) samples.Add(dbGeoPoint.AssetId);

                //空名字跳过
                if (geoLabel.Length == 0) continue;
                if (!nameSeen.Add(geoLabel)) continue;
                pushLevelsNames[geoLevel].Add(geoLabel);
            }

            var levelPoints = geoGroups.Select(group => new
            {
                assetId = group.Value.assetId,
                lat = group.Value.LatSum / group.Value.Count,
                lon = group.Value.LonSum / group.Value.Count,
                count = group.Value.Count,
                label = group.Value.Label,
                key = group.Key,
                level = geoLevel,
                fallbackIds = samplesByGroup.TryGetValue(group.Key, out var s) ? s : new List<string>()
            }).ToList();

            pushLevels.Add(new
            {
                level = geoLevel,
                minzoom = geoLevel == 0 ? 0 : zoomThresholds[geoLevel - 1],
                maxzoom = geoLevel == 5 ? 24 : zoomThresholds[geoLevel],
                points = levelPoints
            });
        }

        ct.ThrowIfCancellationRequested();

        var pushPayload = JsonSerializer.Serialize(new
        {
            type = "levels",
            thresholds = zoomThresholds,
            levels = pushLevels,
            levelNames = pushLevelsNames,
        });

        progress.Report(new("加载完成", 100, true));
        return new MapPayload(pushPayload, dbGeoPoints.Count);
    }

    /// <summary>把「米/像素」阈值换算成 zoom 断点  [静态函数]</summary>
    private static double[] BuildZoomThresholds(double latitude)
    {
        //Web 墨卡托：赤道处 156543.03392 米/像素，乘 cos(纬度) 得到该纬度的值
        const double equatorMetersPerPixel = 156543.03392;
        var metersPerPixelAtZoom0 = equatorMetersPerPixel * Math.Cos(latitude * Math.PI / 180.0);
        double ZoomFor(double metersPerPixel) => Math.Log2(metersPerPixelAtZoom0 / metersPerPixel);

        return new[] { ZoomFor(8000), ZoomFor(2100), ZoomFor(200), ZoomFor(15), ZoomFor(2.5) };
    }

    // ==================================================================== 缩略图

    /// <summary>assetId → MediaAsset 的内存缓存，避免每张图都查一次库</summary>
    private readonly Dictionary<string, MediaAsset> _assetCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 拦截 /thumb/{assetId}?s=96，按需返回缩略图 JPEG  [事件处理][异步]<br/>
    /// 参数：WebView2 环境 请求参数<br/>
    /// 响应带 Cache-Control，同一个 URL 之后只走浏览器缓存，不再进这里
    /// </summary>
    private async void OnWebResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();   //告诉浏览器：等我，别急着返回
        try
        {
            Log.Info($"[map] 缩略图请求 {args.Request.Uri} ({args.ResourceContext})");
            var uri = new Uri(args.Request.Uri);
            //路径形如 /thumb/{assetId}
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2) { NotFound(sender, args); return; }

            var assetId = Uri.UnescapeDataString(segments[1]);
            var size = ReadSize(uri.Query, 96);

            var asset = await GetAssetAsync(assetId);
            if (asset is null) { NotFound(sender, args); return; }

            var path = await AppServices.Thumbnails.GetThumbnailPathAsync(
                asset, size, ct: CancellationToken.None);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { NotFound(sender, args); return; }

            var bytes = await File.ReadAllBytesAsync(path);
            args.Response = sender.Environment.CreateWebResourceResponse(
                await ToRandomAccessStreamAsync(bytes),
                200, "OK",
                "Content-Type: image/jpeg\r\nCache-Control: max-age=86400");
        }
        catch (Exception ex)
        {
            Log.Warn($"地图缩略图失败 {args.Request.Uri}", ex);
            try { NotFound(sender, args); } catch { }
        }
        finally
        {
            //漏了这句浏览器会一直等，图片全裂
            deferral.Complete();
        }
    }

    /// <summary>按 id 取 MediaAsset，带内存缓存  [实例函数][异步]<br/>
    /// 参数：素材编号
    /// </summary>
    private async Task<MediaAsset?> GetAssetAsync(string assetId)
    {
        if (_assetCache.TryGetValue(assetId, out var cached)) return cached;

        var list = await AppServices.Store.GetByIdsAsync(new[] { assetId });
        var asset = list.Count > 0 ? list[0] : null;
        if (asset is not null) _assetCache[assetId] = asset;
        return asset;
    }

    /// <summary>从查询串里取 s= 参数  [静态函数]<br/>
    /// 参数：查询串 缺省值
    /// </summary>
    private static int ReadSize(string query, int fallback)
    {
        var index = query.IndexOf("s=", StringComparison.Ordinal);
        if (index < 0) return fallback;

        var end = query.IndexOf('&', index);
        var text = end < 0 ? query[(index + 2)..] : query[(index + 2)..end];
        return int.TryParse(text, out var value) ? Math.Clamp(value, 32, 512) : fallback;
    }

    /// <summary>字节转 WinRT 可读流  [静态函数][异步]<br/>
    /// 参数：JPEG 字节
    /// </summary>
    private static async Task<Windows.Storage.Streams.IRandomAccessStream> ToRandomAccessStreamAsync(byte[] bytes)
    {
        var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var writer = new Windows.Storage.Streams.DataWriter(stream);
        writer.WriteBytes(bytes);
        await writer.StoreAsync();
        writer.DetachStream();       //不 detach 的话下一行取到的流是关的
        stream.Seek(0);
        return stream;
    }

    /// <summary>返回 404  [静态函数]<br/>
    /// 参数：WebView2 环境 请求参数
    /// </summary>
    private static void NotFound(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
        => args.Response = sender.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");

    // ==========================================================================
    //  地图搜索 / 详情面板 / 高级位置编辑
    // ==========================================================================
    private MediaAsset? _selectedAsset;
    private bool _panelInListMode;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _geoRefreshTimer;
    private string _groupPanelTitle = "位置素材";
    private List<MediaAsset> _groupAssets = new();
    private bool _inspectorOpen;
    private bool _awaitingPick;
    private CancellationTokenSource? _searchCts;

    private sealed record MapSearchItem(string Display, string? AssetId, double Lat, double Lon)
    {
        public override string ToString() => Display;
    }

    private void DetailsToggle_Click(object sender, RoutedEventArgs e) => SetInspectorOpen(!_inspectorOpen);

    /// <summary>右侧详情栏展开/收起（淡入 + 轻微滑入，Fluent 缓动）</summary>
    private void SetInspectorOpen(bool open)
    {
        _inspectorOpen = open;
        DetailsToggleText.Text = open ? "收起详情" : "详情";
        DetailsHost.Visibility = Visibility.Visible;
        var transform = new TranslateTransform { X = open ? 18 : 0 };
        DetailsHost.RenderTransform = transform;
        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase
        {
            EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut,
        };
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        var opacity = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = open ? 0 : 1, To = open ? 1 : 0, Duration = TimeSpan.FromMilliseconds(160), EasingFunction = ease
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(opacity, DetailsHost);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(opacity, "Opacity");
        var slide = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = open ? 18 : 0, To = 0, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = ease
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(slide, transform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(slide, "X");
        storyboard.Children.Add(opacity);
        storyboard.Children.Add(slide);
        if (!open)
            storyboard.Completed += (_, _) => { if (!_inspectorOpen) DetailsHost.Visibility = Visibility.Collapsed; };
        storyboard.Begin();
    }

    private void ShowInspector(MediaAsset asset)
    {
        _selectedAsset = asset;
        EditLocationButton.IsEnabled = true;
        InspectorViewModel.Shared.Show(asset);
        ShowDetailMode(asset);
        if (!_inspectorOpen) SetInspectorOpen(true);
    }

    private async Task OpenAtlasAsync(JsonElement root)
    {
        if (!root.TryGetProperty("assetId", out var idElement)) return;
        var assetId = idElement.GetString();
        if (string.IsNullOrWhiteSpace(assetId)) return;

        var count = root.TryGetProperty("count", out var countEl) ? countEl.GetInt32() : 1;
        var key = root.TryGetProperty("key", out var keyEl) ? keyEl.GetString() : null;
        var level = root.TryGetProperty("level", out var levelEl) ? levelEl.GetInt32() : 5;
        var label = root.TryGetProperty("label", out var labelEl) ? labelEl.GetString() : null;

        if (count > 1 && !string.IsNullOrWhiteSpace(key))
        {
            await ShowGroupListAsync(key!, level, label ?? "位置素材");
            return;
        }

        var asset = await GetAssetAsync(assetId);
        if (asset is null) return;
        _groupAssets = new List<MediaAsset>();
        ShowInspector(asset);
    }

    private async Task ShowGroupListAsync(string key, int level, string label)
    {
        try
        {
            using var geo = new GeoStore(AppServices.LibraryDatabasePath);
            await geo.InitializeAsync();
            var points = await geo.ListAllAssetGeoAsync();
            var ids = points
                .Where(p => string.Equals(p.Path.KeyAt(level), key, StringComparison.Ordinal))
                .Select(p => p.AssetId)
                .Distinct(StringComparer.Ordinal)
                .Take(120)
                .ToList();

            var assets = new List<MediaAsset>();
            foreach (var id in ids)
            {
                var asset = await GetAssetAsync(id);
                if (asset is not null) assets.Add(asset);
            }
            _groupAssets = assets;
            _groupPanelTitle = $"{label} · {assets.Count} 个素材";
            AssetList.ItemsSource = assets;
            ShowListMode();
            SetInspectorOpen(true);
        }
        catch (Exception ex)
        {
            Log.Warn("[map] 读取分组素材失败", ex);
        }
    }

    private void ShowListMode()
    {
        _panelInListMode = true;
        PanelTitle.Text = _groupPanelTitle;
        PanelBackButton.Visibility = Visibility.Collapsed;
        AssetList.Visibility = Visibility.Visible;
        InspectorScroll.Visibility = Visibility.Collapsed;
        AssetList.SelectedItem = null;
    }

    private void ShowDetailMode(MediaAsset asset)
    {
        _panelInListMode = false;
        PanelTitle.Text = asset.FileName;
        PanelBackButton.Visibility = _groupAssets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AssetList.Visibility = Visibility.Collapsed;
        InspectorScroll.Visibility = Visibility.Visible;
    }

    private void ViewMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string tag }) MediaViewMenu.Navigate(Frame, tag);
    }

    private void PanelBack_Click(object sender, RoutedEventArgs e) => ShowListMode();

    private void PanelClose_Click(object sender, RoutedEventArgs e) => SetInspectorOpen(false);

    private void AssetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_panelInListMode || AssetList.SelectedItem is not MediaAsset asset) return;
        ShowInspector(asset);
    }

    private void FocusMap(double wgsLat, double wgsLon, double zoom = 13)
    {
        var (lat, lon) = GeoCoordConverter.Wgs84ToGcj02(wgsLat, wgsLon);
        PostToMap(new { type = "focus", lat, lon, zoom });
    }

    // 批量填写/检视面板改了坐标后，地图自动重新聚合，不用手动重进页面
    private void OnGeoChanged(object? sender, MediaAsset asset) => QueueGeoRefresh();

    private void OnLibraryContentChanged(object? sender, EventArgs e) => QueueGeoRefresh();

    private void QueueGeoRefresh()
    {
        if (!IsLoaded) return;
        _geoRefreshTimer ??= DispatcherQueue.CreateTimer();
        _geoRefreshTimer.Stop();
        _geoRefreshTimer.Interval = TimeSpan.FromMilliseconds(900);
        _geoRefreshTimer.IsRepeating = false;
        _geoRefreshTimer.Tick += (_, _) => _ = PushGeoLevelsAsync();
        _geoRefreshTimer.Start();
    }

    private void PostToMap(object payload)
    {
        try { WebView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload)); }
        catch (Exception ex) { Log.Warn("[map] 推送地图消息失败", ex); }
    }

    private async void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _searchCts?.Cancel();
        var text = sender.Text?.Trim() ?? "";
        if (text.Length < 1) { sender.ItemsSource = null; return; }
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        try
        {
            // 防抖：输入法还在组词时不要每次都重建联想列表（会打断 IME）
            await Task.Delay(280, cts.Token);
            if (cts.IsCancellationRequested || !string.Equals(sender.Text?.Trim(), text, StringComparison.Ordinal)) return;
            var items = await BuildSearchItemsAsync(text, cts.Token);
            if (!cts.IsCancellationRequested && string.Equals(sender.Text?.Trim(), text, StringComparison.Ordinal))
                sender.ItemsSource = items;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Warn("[map] 搜索失败", ex); }
    }

    private async Task<List<MapSearchItem>> BuildSearchItemsAsync(string text, CancellationToken ct)
    {
        var items = new List<MapSearchItem>();
        var assets = await AppServices.Store.QueryAsync(
            new AssetQuery { Text = text, CollapseGroups = true, Limit = 8 }, ct);
        foreach (var a in assets)
        {
            if (a.Latitude is not { } lat || a.Longitude is not { } lon) continue;
            items.Add(new MapSearchItem($"{a.FileName} · 素材", a.Id, lat, lon));
        }

        using var geo = new GeoStore(AppServices.LibraryDatabasePath);
        await geo.InitializeAsync(ct);
        var points = await geo.ListAllAssetGeoAsync(ct);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in points)
        {
            var label = p.Path.NameAt(2) ?? p.Path.NameAt(1) ?? p.Path.NameAt(4);
            if (string.IsNullOrWhiteSpace(label) || !label.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(label)) continue;
            items.Add(new MapSearchItem($"📍 {label} · 地点", null, p.Latitude, p.Longitude));
            if (items.Count >= 14) break;
        }
        return items;
    }

    private async void SearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is not MapSearchItem item) return;
        if (item.AssetId is { } id)
        {
            var asset = await GetAssetAsync(id);
            if (asset is not null) ShowInspector(asset);
        }
        FocusMap(item.Lat, item.Lon, item.AssetId is null ? 12 : 14);
    }

    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is MapSearchItem item)
        {
            SearchBox_SuggestionChosen(sender, new AutoSuggestBoxSuggestionChosenEventArgs());
            return;
        }
        var text = sender.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;
        var items = await BuildSearchItemsAsync(text, CancellationToken.None);
        sender.ItemsSource = items;
        if (items.Count > 0) FocusMap(items[0].Lat, items[0].Lon, 12);
    }

    // ---------------- 高级位置编辑 ----------------
    private async void EditLocation_Click(object sender, RoutedEventArgs e)
    {
        var asset = _selectedAsset ?? InspectorViewModel.Shared.CurrentAsset;
        if (asset is null) return;
        var result = await LocationPickerWindow.PickAsync(asset.Latitude, asset.Longitude);
        if (result is not { } point) return;
        await ApplyLocationWgsAsync(point.Lat, point.Lon);
    }

    /// <summary>写入 WGS-84 坐标（索引库 + 地图分组），并刷新详情</summary>
    private async Task ApplyLocationWgsAsync(double wgsLat, double wgsLon)
    {
        var asset = _selectedAsset ?? InspectorViewModel.Shared.CurrentAsset;
        if (asset is null) return;
        try
        {
            var place = AppServices.Geocoder?.Reverse(wgsLat, wgsLon);
            var patch = new BatchEditPatch
            {
                Latitude = wgsLat,
                Longitude = wgsLon,
                Country = place?.Country ?? "",
                Province = place?.Province ?? "",
                City = place?.City ?? "",
            };
            await AppServices.Store.ApplyBatchEditAsync(new[] { asset.Id }, patch);
            try { await AppServices.Xmp.WriteSidecarAsync(asset); } catch (Exception ex) { Log.Warn("写 XMP 失败", ex); }
            using (var geo = new GeoStore(AppServices.LibraryDatabasePath))
            {
                await geo.InitializeAsync();
                var path = GeoPath.FromSegments(place?.Country, place?.Province, place?.City, place?.District);
                await geo.SetAssetGeoAsync(asset.Id, path, wgsLat, wgsLon, "manual");
            }
            var updated = await GetAssetAsync(asset.Id);
            if (updated is not null) ShowInspector(updated);
            AppEvents.SetStatus($"已更新位置：{asset.FileName} → {place?.DisplayCity ?? $"{wgsLat:F5}, {wgsLon:F5}"}");
            await PushGeoLevelsAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("[map] 保存位置失败", ex);
            AppEvents.SetStatus("保存位置失败：" + ex.Message);
        }
    }

    private sealed record PlaceSearchHitView(string Display, string? Address, double Latitude, double Longitude);

    private async Task OnPickedAsync(JsonElement root)
    {
        if (!_awaitingPick) return;
        _awaitingPick = false;
        HintHost.Visibility = Visibility.Collapsed;
        if (!root.TryGetProperty("lat", out var latEl) || !root.TryGetProperty("lon", out var lonEl)) return;
        var lat = latEl.GetDouble();
        var lon = lonEl.GetDouble();
        await ApplyLocationAsync(lat, lon);
    }

    /// <summary>写入素材坐标（GCJ-02 输入），同时更新索引库与地图分组</summary>
    private async Task ApplyLocationAsync(double gcjLat, double gcjLon)
    {
        var asset = _selectedAsset ?? InspectorViewModel.Shared.CurrentAsset;
        if (asset is null) return;
        var (wgsLat, wgsLon) = GeoCoordConverter.Gcj02ToWgs84(gcjLat, gcjLon);
        try
        {
            var place = AppServices.Geocoder?.Reverse(wgsLat, wgsLon);
            var patch = new BatchEditPatch
            {
                Latitude = wgsLat,
                Longitude = wgsLon,
                Country = place?.Country ?? "",
                Province = place?.Province ?? "",
                City = place?.City ?? "",
            };
            await AppServices.Store.ApplyBatchEditAsync(new[] { asset.Id }, patch);
            using (var geo = new GeoStore(AppServices.LibraryDatabasePath))
            {
                await geo.InitializeAsync();
                var path = GeoPath.FromSegments(place?.Country, place?.Province, place?.City, place?.District);
                await geo.SetAssetGeoAsync(asset.Id, path, wgsLat, wgsLon, "manual");
            }
            var updated = await GetAssetAsync(asset.Id);
            if (updated is not null) ShowInspector(updated);
            AppEvents.SetStatus($"已更新位置：{asset.FileName} → {place?.DisplayCity ?? $"{wgsLat:F5}, {wgsLon:F5}"}");
            await PushGeoLevelsAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("[map] 保存位置失败", ex);
            AppEvents.SetStatus("保存位置失败：" + ex.Message);
        }
    }

}
