using System;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Geo;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Views;
public sealed partial class MapPage : Page
{
    private const string MapHostName = "stj.map";
    private const string MapFileName = "map.html";

    private bool _initialized;

    public MapPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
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
    /// 处理页面发来的消息  [事件处理]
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

            await PushGeoLevels();
        }
        catch (Exception ex)
        {
            Log.Warn("WebView 消息处理失败", ex);
        }
    }

    /// <summary>按 6 个层级聚合，一次推给页面  [实例函数][异步]</summary>
    private async Task PushGeoLevels()
    {
        //初始化数据库
        using var geoStore = new GeoStore(AppServices.LibraryDatabasePath);
        await geoStore.InitializeAsync();
        var dbGeoPoints = await geoStore.ListAllAssetGeoAsync();

        //缩放断点随纬度变化，先用数据所在纬度当参考
        const double referenceLatitude = 38.0455;
        var zoomThresholds = BuildZoomThresholds(referenceLatitude);

        var pushLevels = new List<object>();
        var pushLevelsNames = new List<List<string>>();
        //当前遍历的层级(0~5)，来自地理分组键的下标
        for (var geoLevel = 0; geoLevel <= 5; geoLevel++)
        {
            var geoGroups = new Dictionary<string, (int Count, double LatSum, double LonSum, string Label)>(
                StringComparer.Ordinal);
            pushLevelsNames.Add(new List<string>());
            //当前遍历的素材点，来自 asset_geo
            foreach (var dbGeoPoint in dbGeoPoints)
            {
                var groupKey = dbGeoPoint.Path.KeyAt(geoLevel);
                if (groupKey is null) continue;

                //EXIF 存的是 WGS-84，高德瓦片是 GCJ-02，不转换会偏一条街
                var (gcjLatitude, gcjLongitude) = GeoCoordConverter.Wgs84ToGcj02(
                    dbGeoPoint.Latitude, dbGeoPoint.Longitude);
                var geoLabel = dbGeoPoint.Path.NameAt(geoLevel) ?? "";

                if (geoGroups.TryGetValue(groupKey, out var currentGroup))
                    geoGroups[groupKey] = (
                        currentGroup.Count + 1,
                        currentGroup.LatSum + gcjLatitude,
                        currentGroup.LonSum + gcjLongitude,
                        currentGroup.Label);
                else geoGroups[groupKey] = (1, gcjLatitude, gcjLongitude, geoLabel);

                //空名字跳过
                if (geoLabel.Length == 0) continue;

                //这一层已经收过同名就跳过
                if (pushLevelsNames[geoLevel].Contains(geoLabel)) continue;

                pushLevelsNames[geoLevel].Add(geoLabel);
            }

            var levelPoints = geoGroups.Values.Select(groupValue => new
            {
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

        var pushPayload = JsonSerializer.Serialize(new
        {
            type = "levels",
            thresholds = zoomThresholds,
            levels = pushLevels,
            levelNames = pushLevelsNames
        });
        WebView.CoreWebView2.PostWebMessageAsJson(pushPayload);
        Log.Info($"[map] 已推送 {dbGeoPoints.Count} 个素材，分 6 层");
    }

    /// <summary>把「米/像素」阈值换算成 zoom 断点  [静态函数]</summary>
    private static double[] BuildZoomThresholds(double latitude)
    {
        //Web 墨卡托：赤道处 156543.03392 米/像素，乘 cos(纬度) 得到该纬度的值
        const double equatorMetersPerPixel = 156543.03392;
        var metersPerPixelAtZoom0 = equatorMetersPerPixel * Math.Cos(latitude * Math.PI / 180.0);
        double ZoomFor(double metersPerPixel) => Math.Log2(metersPerPixelAtZoom0 / metersPerPixel);

        //对应 GeoZoom 那五条阈值：4000 国 / 400 省 / 10 市 / 2 区 / 0.2 街道
        return new[] { ZoomFor(8000), ZoomFor(2100), ZoomFor(200), ZoomFor(15), ZoomFor(2.5) };
    }
}
