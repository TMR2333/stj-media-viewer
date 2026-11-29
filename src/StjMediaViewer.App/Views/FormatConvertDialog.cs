using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Views;

/// <summary>格式转换对话框：选目标格式、输出位置，然后由调用方跑转换。</summary>
public sealed class FormatConvertDialog : ContentDialog
{
    private readonly ComboBox _formatBox;
    private readonly ToggleSwitch _sameFolder;
    private readonly Button _chooseFolder;
    private readonly TextBlock _folderText;
    private readonly TextBlock _summary;
    private string? _outputFolder;

    public FormatConvertDialog(IReadOnlyList<MediaAsset> assets)
    {
        Title = "转换格式";
        PrimaryButtonText = "开始转换";
        CloseButtonText = "取消";
        DefaultButton = ContentDialogButton.Primary;

        var kind = assets.FirstOrDefault()?.Kind ?? MediaKind.Image;
        var formats = MediaConvertService.FormatsFor(kind);
        var supported = assets.Count(a => a.Kind == kind);

        _formatBox = new ComboBox { MinWidth = 220, ItemsSource = formats, SelectedIndex = 0 };
        _sameFolder = new ToggleSwitch { IsOn = true, OnContent = "输出到原文件夹", OffContent = "输出到指定文件夹" };
        _chooseFolder = new Button { Content = "选择文件夹…", IsEnabled = false };
        _folderText = new TextBlock { Text = "（未选择）", Style = (Style)Application.Current.Resources["AppMicroTextStyle"] };
        _summary = new TextBlock
        {
            Style = (Style)Application.Current.Resources["AppMicroTextStyle"],
            TextWrapping = TextWrapping.Wrap,
            Text = supported == assets.Count
                ? $"将转换 {assets.Count} 个{KindText(kind)}素材。"
                : $"将只转换其中 {supported} 个{KindText(kind)}素材（其它类型跳过）。",
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(new TextBlock { Text = "目标格式", Style = (Style)Application.Current.Resources["AppCaptionTextStyle"] });
        panel.Children.Add(_formatBox);
        panel.Children.Add(_summary);
        panel.Children.Add(_sameFolder);
        var folderRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        folderRow.Children.Add(_chooseFolder);
        folderRow.Children.Add(_folderText);
        panel.Children.Add(folderRow);
        Content = panel;

        _sameFolder.Toggled += (_, _) =>
        {
            _chooseFolder.IsEnabled = !_sameFolder.IsOn;
            _folderText.Opacity = _sameFolder.IsOn ? 0.5 : 1;
        };
        _chooseFolder.Click += async (_, _) =>
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FolderPicker();
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                picker.FileTypeFilter.Add("*");
                var folder = await picker.PickSingleFolderAsync();
                if (folder is null) return;
                _outputFolder = folder.Path;
                _folderText.Text = folder.Path;
            }
            catch (Exception ex) { Log.Warn("选择输出文件夹失败", ex); }
        };
    }

    public string? ChosenFormat => _formatBox.SelectedItem as string;
    public string? ChosenFolder => _sameFolder.IsOn ? null : _outputFolder;
    public MediaKind ChosenKind { get; private set; }

    public IReadOnlyList<MediaAsset> FilterAssets(IReadOnlyList<MediaAsset> assets)
    {
        var format = ChosenFormat;
        if (string.IsNullOrEmpty(format)) return Array.Empty<MediaAsset>();
        ChosenKind = assets.FirstOrDefault()?.Kind ?? MediaKind.Image;
        return assets.Where(a => a.Kind == ChosenKind).ToList();
    }

    private static string KindText(MediaKind kind) => kind switch
    {
        MediaKind.Image => "图片",
        MediaKind.Audio => "音频",
        MediaKind.Video => "视频",
        _ => "素材",
    };
}