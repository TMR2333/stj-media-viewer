using System;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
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
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

            var localDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Map");
            core.SetVirtualHostNameToFolderMapping(
                MapHostName, localDir, CoreWebView2HostResourceAccessKind.Allow
                );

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
}
