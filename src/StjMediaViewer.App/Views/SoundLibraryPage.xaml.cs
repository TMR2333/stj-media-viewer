using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using StjMediaViewer.App.Controls;
using StjMediaViewer.App.Services;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 音效库：卡片本身就是迷你时间轴（波形 + 刻度 + 可拖播放头）。
/// 单击选中、双击/空格播放、拖动蓝线定位；播放控制只保留底部一个媒体面板。
/// </summary>
public sealed partial class SoundLibraryPage : Page
{
    public SoundLibraryViewModel ViewModel => SoundLibraryViewModel.Shared;
    public string[] ConvertFormats { get; } = { "wav", "mp3", "flac", "m4a", "ogg" };

    private readonly MediaPlayer _player = new();
    private DispatcherTimer? _timer;
    private SoundRow? _current;
    private SoundRow? _selected;
    private bool _playing;
    private string? _outputFolder;
    private bool _cardDragging;

    public SoundLibraryPage()
    {
        InitializeComponent();
        SoundCard.Selected += OnCardSelected;
        SoundCard.SeekRequested += OnCardSeek;
        SoundCard.PlayRequested += OnCardPlay;
        SoundCard.DragStarted += OnCardDragStarted;
        SoundCard.DragEnded += OnCardDragEnded;
        _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            _playing = false;
            _timer?.Stop();
            UpdateTransport();
            UpdateProgressUi();
        });
        Unloaded += (_, _) =>
        {
            SoundCard.Selected -= OnCardSelected;
            SoundCard.SeekRequested -= OnCardSeek;
            SoundCard.PlayRequested -= OnCardPlay;
            SoundCard.DragStarted -= OnCardDragStarted;
            SoundCard.DragEnded -= OnCardDragEnded;
            Stop();
            _player.Dispose();
        };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
        SoundGrid.ItemsSource = ViewModel.Sounds;
    }

    // ================================================== 卡片事件

    private void OnCardSelected(SoundRow row)
    {
        _selected = row;
        ShowDetails(row);
    }

    private void OnCardPlay(SoundRow row)
    {
        _selected = row;
        ShowDetails(row);
        PlayFrom(row, currentFraction: 0);
    }

    private void OnCardDragStarted(SoundRow row)
    {
        _cardDragging = true;
        _selected = row;
        ShowDetails(row);
        // 拖动时先停掉进度回写，避免和播放定时器抢播放头位置
        _timer?.Stop();
    }

    private void OnCardDragEnded(SoundRow row)
    {
        _cardDragging = false;
        if (_playing) _timer?.Start();
    }

    private void OnCardSeek(SoundRow row, double fraction)
    {
        _selected = row;
        ShowDetails(row);
        if (ReferenceEquals(_current, row))
        {
            SeekTo(fraction);
            UpdateProgressUi();
        }
        else
        {
            Load(row);
            SeekTo(fraction);
        }
    }

    // ================================================== 播放

    private void Load(SoundRow row)
    {
        _current = row;
        _player.Source = MediaSource.CreateFromUri(new Uri(row.Item.FullPath));
    }

    private void PlayFrom(SoundRow row, double currentFraction)
    {
        if (!ReferenceEquals(_current, row)) Load(row);
        SeekTo(currentFraction);
        _player.Play();
        _playing = true;
        _timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick -= Timer_Tick;
        _timer.Tick += Timer_Tick;
        _timer.Start();
        UpdateTransport();
    }

    private void SeekTo(double fraction)
    {
        try
        {
            var dur = _player.PlaybackSession.NaturalDuration;
            if (dur > TimeSpan.Zero) _player.PlaybackSession.Position = dur * Math.Clamp(fraction, 0, 1);
        }
        catch { }
    }

    private void Timer_Tick(object? sender, object e)
    {
        if (!_playing || _current is null || _cardDragging) return;
        var session = _player.PlaybackSession;
        var dur = session.NaturalDuration;
        var frac = dur.TotalSeconds > 0 ? session.Position.TotalSeconds / dur.TotalSeconds : 0;
        SetCardProgress(_current, frac, playing: true);
        PlayTimeText.Text = $"{session.Position:m\\:ss} / {dur:m\\:ss}";
    }

    private void UpdateProgressUi()
    {
        if (_current is null || _cardDragging) return;
        var session = _player.PlaybackSession;
        var dur = session.NaturalDuration;
        var frac = dur.TotalSeconds > 0 ? session.Position.TotalSeconds / dur.TotalSeconds : 0;
        SetCardProgress(_current, frac, playing: _playing);
        PlayTimeText.Text = $"{session.Position:m\\:ss} / {dur:m\\:ss}";
    }

    private void SetCardProgress(SoundRow row, double fraction, bool playing)
    {
        try
        {
            if (SoundGrid.ContainerFromItem(row) is GridViewItem container &&
                container.ContentTemplateRoot is SoundCard card)
            {
                card.SetProgress(fraction, playing);
            }
            else
            {
                foreach (var item in SoundGrid.Items)
                {
                    if (ReferenceEquals(item, row) && SoundGrid.ContainerFromItem(item) is GridViewItem c &&
                        c.ContentTemplateRoot is SoundCard c2) { c2.SetProgress(fraction, playing); break; }
                }
            }
        }
        catch { }
    }

    private void Transport_Click(object sender, RoutedEventArgs e)
    {
        if (_playing)
        {
            _player.Pause();
            _playing = false;
            _timer?.Stop();
            UpdateTransport();
            return;
        }
        if (_current is not null)
        {
            _player.Play();
            _playing = true;
            _timer?.Start();
            UpdateTransport();
            return;
        }
        if (_selected is not null) PlayFrom(_selected, 0);
    }

    /// <summary>ShellPage 的空格统一入口：有选中音效就播放/暂停。</summary>
    public bool TryTogglePlayback()
    {
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement() is TextBox or ComboBox) return false;
        // 和双击完全一致：空格 = 播放当前选中音效（从卡片播放头位置开始，已在播则从头重播）
        if (_selected is null) return false;
        var frac = ReferenceEquals(_current, _selected) && _playing ? 0 : CurrentFraction();
        PlayFrom(_selected, frac);
        return true;
    }

    private double CurrentFraction()
    {
        try
        {
            var dur = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            return dur > 0 ? _player.PlaybackSession.Position.TotalSeconds / dur : 0;
        }
        catch { return 0; }
    }

    private void UpdateTransport()
    {
        TransportGlyph.Glyph = _playing ? "\uE769" : "\uE768";
        TransportText.Text = _playing ? "暂停" : "播放";
        CurrentSoundText.Text = _current is null ? "未在播放" : (_playing ? "播放：" : "已暂停：") + _current.Name;
    }

    private void Stop()
    {
        try
        {
            _player.Pause();
            _player.Source = null;
        }
        catch { }
        _playing = false;
        _timer?.Stop();
    }

    // ================================================== 详情 / 转换

    private void ShowDetails(SoundRow row)
    {
        DetailName.Text = row.Name;
        var info = new FileInfo(row.Item.FullPath);
        var format = info.Extension.TrimStart('.').ToUpperInvariant();
        var size = info.Length >= 1048576 ? $"{info.Length / 1048576.0:0.0} MB" : $"{info.Length / 1024.0:0} KB";
        DetailMeta.Text = $"{format} · {row.DurationText} · {size}";
        DetailPath.Text = row.Item.FullPath;
    }

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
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
            OutFolderText.Text = folder.Path;
        }
        catch (Exception ex) { Log.Warn("选择输出文件夹失败", ex); }
    }

    private void SameFolderSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (ChooseFolderButton is not null) ChooseFolderButton.IsEnabled = !SameFolderSwitch.IsOn;
    }

    private async void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) { ConvertStatus.Text = "先点一个音效。"; return; }
        var format = FormatBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(format)) return;
        if (!SameFolderSwitch.IsOn && string.IsNullOrWhiteSpace(_outputFolder))
        {
            ConvertStatus.Text = "先选择输出文件夹。";
            return;
        }
        var asset = new MediaAsset
        {
            Id = "sfx:" + _selected.Item.FullPath,
            FullPath = _selected.Item.FullPath,
            FileName = _selected.Name,
            Kind = MediaKind.Audio,
            FormatCode = Path.GetExtension(_selected.Name).TrimStart('.').ToUpperInvariant(),
        };
        ConvertButton.IsEnabled = false;
        ConvertStatus.Text = "正在转换…";
        try
        {
            var progress = new Progress<(int Done, int Total, string Current)>(p =>
                ConvertStatus.Text = $"转换 {p.Done + 1}/{p.Total}：{p.Current}");
            var result = await MediaConvertService.ConvertAsync(
                new[] { asset }, format!, SameFolderSwitch.IsOn ? null : _outputFolder, progress);
            ConvertStatus.Text = result.Ok > 0 ? $"转换完成：{result.Ok} 个" : "转换失败：" + (result.Errors.FirstOrDefault() ?? "");
        }
        catch (Exception ex) { ConvertStatus.Text = "转换失败：" + ex.Message; Log.Warn("音效格式转换失败", ex); }
        finally { ConvertButton.IsEnabled = true; }
    }

    // ================================================== 文件夹 / 拖拽

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            ViewModel.AddFolder(folder.Path);
            SoundGrid.ItemsSource = ViewModel.Sounds;
        }
        catch (Exception ex) { Log.Warn("添加音效文件夹失败", ex); }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadAsync();

    private void ClearFolders_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.RemoveAllFolders();
        SoundGrid.ItemsSource = ViewModel.Sounds;
    }

    private void SoundGrid_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        try
        {
            var rows = e.Items.OfType<SoundRow>().ToList();
            if (rows.Count == 0) { e.Cancel = true; return; }
            var files = new List<Windows.Storage.StorageFile>();
            foreach (var row in rows)
            {
                var file = DragFileCache.Take(row.Item.FullPath);
                if (file is not null) files.Add(file);
            }
            if (files.Count == 0) { e.Cancel = true; return; }
            e.Data.SetStorageItems(files);
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            e.Data.Properties.Description = string.Join(", ", rows.Select(r => r.Name).Take(3));
        }
        catch (Exception ex) { Log.Warn("拖拽音效失败", ex); e.Cancel = true; }
    }
}