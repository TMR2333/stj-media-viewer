using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Geo;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using System;
using System.IO;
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
        Unloaded += (_, _) => _pushCts?.Cancel();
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
            if (typeElement.GetString() != "ready") return;

            await PushGeoLevelsAsync();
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

                //空名字跳过
                if (geoLabel.Length == 0) continue;
                if (!nameSeen.Add(geoLabel)) continue;
                pushLevelsNames[geoLevel].Add(geoLabel);
            }

            var levelPoints = geoGroups.Values.Select(groupValue => new
            {
                assetId = groupValue.assetId,
                lat = groupValue.LatSum / groupValue.Count,
                lon = groupValue.LonSum / groupValue.Count,
                count = groupValue.Count,
                label = groupValue.Label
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
}
