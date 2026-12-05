using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Geo;
using StjMediaViewer.Core.Util;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Graphics;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 独立的地图选点窗口：高德底图 + 关键字搜索，点击地图或选中搜索结果得到经纬度。
/// 返回 WGS-84 坐标；调用方用 await PickAsync(...) 拿结果。
/// </summary>
public sealed class LocationPickerWindow : Window
{
    private const string HostName = "stj.picker";
    private readonly WebView2 _webView = new();
    private readonly AutoSuggestBox _search = new()
    {
        Width = 320,
        PlaceholderText = "搜索地点（如：上海外滩）",
    };
    private readonly TextBlock _coordText = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        FontSize = 13,
    };
    private readonly TaskCompletionSource<(double Lat, double Lon)?> _tcs = new();
    private double? _lat;
    private double? _lon;

    private LocationPickerWindow(double? lat, double? lon)
    {
        Title = "在地图上选择位置";
        SetupChrome();
        Content = BuildContent();
        _lat = lat;
        _lon = lon;
    }

    public static Task<(double Lat, double Lon)?> PickAsync(double? lat, double? lon)
        => new LocationPickerWindow(lat, lon).ShowAndWaitAsync();

    private void SetupChrome()
    {
        ExtendsContentIntoTitleBar = true;
        var root = new Grid();
        SetTitleBar(root);
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter p)
            {
                p.SetBorderAndTitleBar(false, false);
            }
        }
        catch (Exception ex) { Log.Warn("选点窗口边框设置失败", ex); }

        AppWindow.Resize(new SizeInt32(920, 640));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Move(new PointInt32(
            area.X + (area.Width - 920) / 2,
            area.Y + (area.Height - 640) / 2));
    }

    private UIElement BuildContent()
    {
        var root = new Grid { Background = new SolidColorBrush(ColorHelper.FromArgb(255, 26, 26, 28)) };
        root.Children.Add(_webView);

        // 顶部搜索条
        var searchPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var searchButton = new Button { Content = "搜索" };
        searchPanel.Children.Add(_search);
        searchPanel.Children.Add(searchButton);
        var topBar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12),
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(ColorHelper.FromArgb(230, 40, 40, 44)),
            Child = searchPanel,
        };
        root.Children.Add(topBar);

        // 底部操作条
        var confirm = new Button { Content = "确定", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var cancel = new Button { Content = "取消" };
        var bottomRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        bottomRow.Children.Add(_coordText);
        bottomRow.Children.Add(confirm);
        bottomRow.Children.Add(cancel);
        var bottomBar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12),
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(ColorHelper.FromArgb(230, 40, 40, 44)),
            Child = bottomRow,
        };
        ((StackPanel)bottomBar.Child).HorizontalAlignment = HorizontalAlignment.Right;
        root.Children.Add(bottomBar);

        confirm.Click += (_, _) => CloseWith(_lat, _lon);
        cancel.Click += (_, _) => CloseWith(null, null);
        //联想词模板：左侧定位图标 + 地点名/地址，明确这条结果带经纬度
        _search.TextMemberPath = "Display";
        _search.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<StackPanel Orientation='Horizontal' Spacing='8'>" +
            "<FontIcon Glyph='&#xE707;' FontSize='14' VerticalAlignment='Center' />" +
            "<TextBlock Text='{Binding Display}' TextTrimming='CharacterEllipsis' VerticalAlignment='Center' />" +
            "</StackPanel></DataTemplate>");

        _search.TextChanged += async (_, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            _searchCts?.Cancel();
            var text = _search.Text?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length < 2)
            {
                _search.ItemsSource = null;
                return;
            }
            var cts = new CancellationTokenSource();
            _searchCts = cts;
            try
            {
                await Task.Delay(300, cts.Token);
                await SearchAsync(text, false, cts.Token);
            }
            catch (OperationCanceledException) { }
        };
        _search.SuggestionChosen += (_, args) =>
        {
            if (args.SelectedItem is PlaceSuggestion suggestion) SelectSuggestion(suggestion);
        };
        _search.QuerySubmitted += async (_, args) =>
        {
            if (args.ChosenSuggestion is PlaceSuggestion suggestion)
            {
                SelectSuggestion(suggestion);
                return;
            }
            await SearchAsync(args.QueryText, true);
        };
        searchButton.Click += async (_, _) => await SearchAsync(_search.Text, true);

        root.Loaded += async (_, _) => await InitWebViewAsync();
        Closed += (_, _) => _tcs.TrySetResult(null); // 用户直接关窗
        return root;
    }

    private sealed record PlaceSuggestion(string Display, string? Address, double Lat, double Lon);

    private List<PlaceSuggestion> _suggestions = new();
    private string? _selectedName;
    private CancellationTokenSource? _searchCts;

    /// <summary>搜索地点并弹出联想列表；flyToFirst=true 时直接选中第一条。</summary>
    private async Task SearchAsync(string? keyword, bool flyToFirst, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return;
        try
        {
            using var transport = AmapAroundSearch.FromSettings(AppServices.Settings);
            var hits = await transport.SearchPlacesAsync(keyword, ct);
            if (ct.IsCancellationRequested) return;
            _suggestions = hits
                .Select(h => new PlaceSuggestion(
                    string.IsNullOrWhiteSpace(h.Address) ? h.Name : $"{h.Name} · {h.Address}",
                    h.Address, h.Latitude, h.Longitude))
                .ToList();
            _search.ItemsSource = _suggestions;
            _search.IsSuggestionListOpen = _suggestions.Count > 0;
            if (_suggestions.Count == 0)
            {
                _coordText.Text = "没有搜到地点，换个关键字试试";
                return;
            }
            if (flyToFirst) SelectSuggestion(_suggestions[0]);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _coordText.Text = "搜索失败：" + ex.Message;
            Log.Warn("[picker] 搜索失败", ex);
        }
    }

    private void SelectSuggestion(PlaceSuggestion suggestion)
    {
        _lat = suggestion.Lat;
        _lon = suggestion.Lon;
        _selectedName = suggestion.Display;
        UpdateCoordText();
        Post(new { type = "setPoint", lat = suggestion.Lat, lon = suggestion.Lon, label = suggestion.Display });
    }

    private void UpdateCoordText()
    {
        _coordText.Text = _lat is { } lat && _lon is { } lon
            ? $"已选：{(_selectedName is null ? "地图点选" : _selectedName)} · {lat:F6}, {lon:F6}"
            : "尚未选择位置（点击地图或搜索）";
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            await _webView.EnsureCoreWebView2Async();
            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            var localDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Map");
            core.SetVirtualHostNameToFolderMapping(HostName, localDir, CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += (_, args) =>
            {
                try
                {
                    using var doc = JsonDocument.Parse(args.WebMessageAsJson);
                    if (!doc.RootElement.TryGetProperty("type", out var type)) return;
                    switch (type.GetString())
                    {
                        case "ready":
                            if (_lat is { } lat && _lon is { } lon)
                                Post(new { type = "setPoint", lat, lon, label = _selectedName ?? "" });
                            break;
                        case "picked":
                            if (doc.RootElement.TryGetProperty("lat", out var latEl) &&
                                doc.RootElement.TryGetProperty("lon", out var lonEl))
                            {
                                _lat = latEl.GetDouble();
                                _lon = lonEl.GetDouble();
                                _selectedName = doc.RootElement.TryGetProperty("label", out var labelEl)
                                    ? (string.IsNullOrWhiteSpace(labelEl.GetString()) ? null : labelEl.GetString())
                                    : null;
                                UpdateCoordText();
                            }
                            break;
                    }
                }
                catch (Exception ex) { Log.Warn("[picker] 消息解析失败", ex); }
            };
            _webView.Source = new Uri($"https://{HostName}/picker.html");
            UpdateCoordText();
        }
        catch (Exception ex)
        {
            Log.Warn("[picker] 地图初始化失败", ex);
        }
    }

    private void Post(object payload)
    {
        try { _webView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload)); }
        catch (Exception ex) { Log.Warn("[picker] 推送消息失败", ex); }
    }

    private async Task<(double, double)?> ShowAndWaitAsync()
    {
        Activate();
        var gcj = await _tcs.Task;
        if (gcj is not { } g) return null;
        var (lat, lon) = GeoCoordConverter.Gcj02ToWgs84(g.Lat, g.Lon);
        return (lat, lon);
    }

    private void CloseWith(double? lat, double? lon)
    {
        if (lat is { } la && lon is { } lo) _tcs.TrySetResult((la, lo));
        else _tcs.TrySetResult(null);
        Close();
    }
}