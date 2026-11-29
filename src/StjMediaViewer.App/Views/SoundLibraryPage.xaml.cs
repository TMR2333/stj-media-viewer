using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml.Navigation;
using StjMediaViewer.App.Services;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.Media.Playback;
using PathIo = System.IO.Path;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 音效库：扫描音频、波形缩略图、点选试听；右侧详情 + 格式转换；底部单轨时间轴
/// （把音效拖进来，悬停看信息，空格从播放头播放——模仿 Audition 的基本操作）。
/// </summary>
public sealed partial class SoundLibraryPage : Page
{
    public SoundLibraryViewModel ViewModel => SoundLibraryViewModel.Shared;
    public string[] ConvertFormats { get; } = { "wav", "mp3", "flac", "m4a", "ogg" };

    private sealed class Clip
    {
        public required SoundRow Row;
        public double Start;
        public double Duration;
        public Border Host = null!;
    }

    private readonly List<Clip> _clips = new();
    private const double PxPerSec = 48;
    private MediaPlayer? _player;
    private DispatcherTimer? _timer;
    private bool _playing;
    private double _playhead;
    private Clip? _currentClip;
    private Rectangle? _playheadLine;
    private string? _outputFolder;
    private SoundRow? _selected;
    private bool _activeIsTimeline;
    private bool _playheadDragging;
    private SoundRow? _previewRow;

    public SoundLibraryPage()
    {
        InitializeComponent();
        Unloaded += (_, _) => StopPlayback();
        TimelineCanvas.PointerPressed += TimelineCanvas_PointerPressed;
        TimelineCanvas.PointerMoved += TimelineCanvas_PointerMoved;
        TimelineCanvas.PointerReleased += TimelineCanvas_PointerReleased;
    }

    /// <summary>由 ShellPage 的空格全局处理调用（Grid 会吞空格，所以统一在根上兜）。</summary>
    public bool TryToggleTimeline()
    {
        if (FocusManager.GetFocusedElement() is TextBox or ComboBox) return false;
        if (_clips.Count == 0)
        {
            if (_playing && !_activeIsTimeline) { StopPlayback(); return true; }
            PlaySelected();
            return true;
        }
        ToggleTimeline();
        return true;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
        SoundGrid.ItemsSource = ViewModel.Sounds;
    }

    // ============================================================ 列表 / 详情

    private void SoundGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        // 单击只选中；播放用双击或空格。
        if (e.ClickedItem is not SoundRow row) return;
        _selected = row;
        ShowDetails(row);
        ViewModel.StopPreview();
        StopPlayback();
    }

    private void SoundGrid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => PlaySelected();

    private void PlaySelected()
    {
        if (_selected is null) return;
        _activeIsTimeline = false;
        _previewRow = _selected;
        _playing = true;
        try
        {
            _player ??= new MediaPlayer();
            _player.Source = MediaSource.CreateFromUri(new Uri(_selected.Item.FullPath));
            _player.MediaEnded -= Preview_MediaEnded;
            _player.MediaEnded += Preview_MediaEnded;
            _player.Play();
            CurrentSoundText.Text = "播放：" + _selected.Name;
            UpdatePlayButton();
        }
        catch (Exception ex) { Log.Warn("音效播放失败", ex); }
    }

    private void Preview_MediaEnded(MediaPlayer sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        _playing = false;
        UpdatePlayButton();
    });

    private void ShowDetails(SoundRow row)
    {
        DetailName.Text = row.Name;
        var info = new FileInfo(row.Item.FullPath);
        var format = info.Extension.TrimStart('.').ToUpperInvariant();
        var size = info.Length >= 1048576
            ? $"{info.Length / 1048576.0:0.0} MB"
            : $"{info.Length / 1024.0:0} KB";
        DetailMeta.Text = $"{format} · {row.DurationText} · {size}";
        DetailPath.Text = row.Item.FullPath;
    }

    // ============================================================ 格式转换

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
        if (_selected is null)
        {
            ConvertStatus.Text = "先在左边点一个音效。";
            return;
        }
        var format = FormatBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(format)) return;
        if (!SameFolderSwitch.IsOn && string.IsNullOrWhiteSpace(_outputFolder))
        {
            ConvertStatus.Text = "先选择输出文件夹，或打开「输出到原文件夹」。";
            return;
        }

        var asset = new MediaAsset
        {
            Id = "sfx:" + _selected.Item.FullPath,
            FullPath = _selected.Item.FullPath,
            FileName = _selected.Name,
            Kind = MediaKind.Audio,
            FormatCode = PathIo.GetExtension(_selected.Name).TrimStart('.').ToUpperInvariant(),
        };

        ConvertButton.IsEnabled = false;
        ConvertStatus.Text = "正在转换…";
        try
        {
            var progress = new Progress<(int Done, int Total, string Current)>(p =>
                ConvertStatus.Text = $"转换 {p.Done + 1}/{p.Total}：{p.Current}");
            var result = await MediaConvertService.ConvertAsync(
                new[] { asset }, format!, SameFolderSwitch.IsOn ? null : _outputFolder, progress);
            ConvertStatus.Text = result.Ok > 0
                ? $"转换完成：{result.Ok} 个。输出：{(SameFolderSwitch.IsOn ? "原文件夹" : _outputFolder)}"
                : "转换失败：" + (result.Errors.FirstOrDefault() ?? "未知错误");
        }
        catch (Exception ex)
        {
            ConvertStatus.Text = "转换失败：" + ex.Message;
            Log.Warn("音效格式转换失败", ex);
        }
        finally { ConvertButton.IsEnabled = true; }
    }

    // ============================================================ 目录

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

    // ============================================================ 拖拽 → 时间轴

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
        catch (Exception ex)
        {
            Log.Warn("拖拽音效失败", ex);
            e.Cancel = true;
        }
    }

    private void Timeline_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems) ||
            e.DataView.Contains(StandardDataFormats.Text))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "放到时间轴上";
        }
    }

    private async void Timeline_Drop(object sender, DragEventArgs e)
    {
        try
        {
            var paths = new List<string>();
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                paths.AddRange(items.OfType<Windows.Storage.StorageFile>().Select(f => f.Path));
            }
            if (paths.Count == 0 && e.DataView.Contains(StandardDataFormats.Text))
            {
                var text = await e.DataView.GetTextAsync();
                paths.AddRange(text.Split('\r', '\n', StringSplitOptions.RemoveEmptyEntries));
            }
            if (paths.Count == 0) return;

            var pos = e.GetPosition(TimelineCanvas);
            var start = Math.Max(0, pos.X / PxPerSec);
            foreach (var path in paths.Where(p => File.Exists(p) && SoundService.IsAudio(p)))
            {
                var row = ViewModel.Sounds.FirstOrDefault(s =>
                              string.Equals(s.Item.FullPath, path, StringComparison.OrdinalIgnoreCase))
                          ?? new SoundRow(new SoundItem(path, PathIo.GetFileName(path), 0, null));
                AddClip(row, start);
                start += Math.Max(1, row.Item.DurationSeconds);
            }
        }
        catch (Exception ex) { Log.Warn("音效拖入时间轴失败", ex); }
    }

    private void AddClip(SoundRow row, double start)
    {
        var duration = row.Item.DurationSeconds > 0 ? row.Item.DurationSeconds : 2;
        // 与已有片段重叠时，把后面的整体右移，保持单轨不重叠
        foreach (var c in _clips.Where(c => c.Start >= start - 0.01))
            c.Start += duration;

        var clip = new Clip { Row = row, Start = start, Duration = duration };
        var host = new Border
        {
            Height = 96,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["AppSurfaceBrush"],
            BorderBrush = (Brush)Application.Current.Resources["AppCardStrokeBrush"],
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = BuildClipContent(row, start, duration),
        };
        ToolTipService.SetToolTip(host, $"{row.Name}\n{row.DurationText} · 拖入时间轴后可空格播放");
        host.PointerEntered += (_, _) =>
        {
            _selected = row;
            ShowDetails(row);
            host.BorderBrush = (Brush)Application.Current.Resources["AccentBrush"];
        };
        host.PointerExited += (_, _) =>
            host.BorderBrush = (Brush)Application.Current.Resources["AppCardStrokeBrush"];
        clip.Host = host;
        _clips.Add(clip);
        TimelineCanvas.Children.Add(host);
        Relayout();
    }

    private static UIElement BuildClipContent(SoundRow row, double start, double duration)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock
        {
            Text = TimeSpan.FromSeconds(start).ToString(@"m\:ss\.f"),
            FontSize = 10,
            Opacity = 0.75,
        });
        var wave = new Image { Height = 48, Stretch = Stretch.Fill };
        if (row.Waveform is not null) wave.Source = row.Waveform;
        panel.Children.Add(wave);
        panel.Children.Add(new TextBlock
        {
            Text = row.Name,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        panel.Children.Add(new TextBlock
        {
            Text = TimeSpan.FromSeconds(duration).ToString(@"m\:ss"),
            FontSize = 10,
            Opacity = 0.7,
        });
        return panel;
    }

    private void ClearTimeline_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        foreach (var c in _clips) TimelineCanvas.Children.Remove(c.Host);
        _clips.Clear();
        _playhead = 0;
        Relayout();
    }

    // ============================================================ 时间轴布局

    private void Relayout()
    {
        var total = TotalSeconds;
        var width = Math.Max(800, total * PxPerSec + 240);
        TimelineCanvas.Width = width;

        DrawRuler(width);

        foreach (var clip in _clips)
        {
            Canvas.SetLeft(clip.Host, clip.Start * PxPerSec);
            Canvas.SetTop(clip.Host, 34);
            clip.Host.Width = Math.Max(60, clip.Duration * PxPerSec);
            Canvas.SetZIndex(clip.Host, 1);
        }

        if (_playheadLine is null)
        {
            _playheadLine = new Rectangle
            {
                Width = 3,
                Height = 150,
                Fill = (Brush)Application.Current.Resources["AccentBrush"],
                IsHitTestVisible = false,
                RadiusX = 1.5,
                RadiusY = 1.5,
            };
            Canvas.SetZIndex(_playheadLine, 10000);
            TimelineCanvas.Children.Add(_playheadLine);
        }
        Canvas.SetTop(_playheadLine, 0);
        Canvas.SetLeft(_playheadLine, _playhead * PxPerSec);
        Canvas.SetZIndex(_playheadLine, 10000);
        UpdateTimelineText();
    }

    private void DrawRuler(double width)
    {
        // 时间刻度合并到每个素材块内部，画布上不再单独画标尺。
    }

    private double TotalSeconds => _clips.Count == 0 ? 0 : _clips.Max(c => c.Start + c.Duration);

    private void TimelineCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => Relayout();

    private void TimelineCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _playheadDragging = true;
        TimelineCanvas.CapturePointer(e.Pointer);
        SetPlayheadFromPointer(e);
        e.Handled = true;
    }

    private void TimelineCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_playheadDragging) return;
        SetPlayheadFromPointer(e);
        e.Handled = true;
    }

    private void TimelineCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _playheadDragging = false;
        TimelineCanvas.ReleasePointerCapture(e.Pointer);
        if (_playing && _activeIsTimeline) StartFrom(_playhead, restart: true);
        e.Handled = true;
    }

    private void SetPlayheadFromPointer(PointerRoutedEventArgs e)
    {
        var x = e.GetCurrentPoint(TimelineCanvas).Position.X;
        _playhead = Math.Max(0, Math.Min(Math.Max(TotalSeconds, 1), x / PxPerSec));
        if (_playheadLine is not null) Canvas.SetLeft(_playheadLine, _playhead * PxPerSec);
        UpdateTimelineText();
    }

    private void TimelineCanvas_Tapped(object sender, TappedRoutedEventArgs e)
    {
        var pos = e.GetPosition(TimelineCanvas);
        _playhead = Math.Max(0, Math.Min(TotalSeconds, pos.X / PxPerSec));
        if (_playing) StartFrom(_playhead, restart: true);
        else { Relayout(); UpdateTimelineText(); }
        e.Handled = true;
    }

    // ============================================================ 时间轴播放（Audition 风格）

    private void TimelinePlay_Click(object sender, RoutedEventArgs e)
    {
        if (_playing)
        {
            StopPlayback(keepHead: true);
            return;
        }
        if (_activeIsTimeline && _clips.Count > 0) { StartFrom(_playhead, restart: true); return; }
        if (_previewRow is not null) { _selected = _previewRow; PlaySelected(); return; }
        if (_clips.Count > 0) ToggleTimeline();
    }

    private void ToggleTimeline()
    {
        if (_clips.Count == 0) { UpdateTimelineText(); return; }
        if (_playing && _activeIsTimeline) { StopPlayback(keepHead: true); return; }
        StartFrom(_playhead, restart: true);
    }

    private void StartFrom(double seconds, bool restart)
    {
        var total = TotalSeconds;
        if (total <= 0) return;
        if (seconds >= total) seconds = 0;

        var idx = _clips.FindIndex(c => seconds >= c.Start && seconds < c.Start + c.Duration);
        if (idx < 0)
        {
            var next = _clips.OrderBy(c => c.Start).FirstOrDefault(c => c.Start >= seconds);
            if (next is null) { seconds = 0; idx = 0; }
            else { idx = _clips.IndexOf(next); seconds = next.Start; }
        }
        var clip = _clips[idx];
        _playhead = seconds;
        _activeIsTimeline = true;

        try
        {
            _player ??= new MediaPlayer();
            if (_currentClip != clip)
            {
                _player.Source = MediaSource.CreateFromUri(new Uri(clip.Row.Item.FullPath));
                _currentClip = clip;
                _player.MediaEnded -= Player_MediaEnded;
                _player.MediaEnded += Player_MediaEnded;
            }
            var offset = Math.Max(0, seconds - clip.Start);
            _player.PlaybackSession.Position = TimeSpan.FromSeconds(offset);
            _player.Play();
            _playing = true;

            _timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick -= Timer_Tick;
            _timer.Tick += Timer_Tick;
            _timer.Start();

            if (_playheadLine is not null) Canvas.SetLeft(_playheadLine, _playhead * PxPerSec);
            UpdatePlayButton();
            UpdateTimelineText();
        }
        catch (Exception ex)
        {
            Log.Warn("时间轴播放失败", ex);
            StopPlayback();
        }
    }

    private void Timer_Tick(object? sender, object e)
    {
        if (!_playing || _player?.PlaybackSession is not { } session) return;
        if (_currentClip is null) return;
        _playhead = _currentClip.Start + session.Position.TotalSeconds;
        if (_playheadLine is not null) Canvas.SetLeft(_playheadLine, _playhead * PxPerSec);
        UpdateTimelineText();
    }

    private void Player_MediaEnded(MediaPlayer sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_currentClip is null) return;
        var next = _clips.OrderBy(c => c.Start).FirstOrDefault(c => c.Start >= _currentClip.Start + _currentClip.Duration - 0.05);
        if (next is null) { StopPlayback(); return; }
        StartFrom(next.Start, restart: true);
    });

    private void StopPlayback(bool keepHead = false)
    {
        _playing = false;
        _timer?.Stop();
        try
        {
            _player?.Pause();
            if (!keepHead) _player!.PlaybackSession.Position = TimeSpan.Zero;
        }
        catch { }
        UpdatePlayButton();
        if (!keepHead) { _playhead = 0; if (_playheadLine is not null) Canvas.SetLeft(_playheadLine, 0); }
        UpdateTimelineText();
    }

    private void UpdatePlayButton()
    {
        TimelinePlayGlyph.Glyph = _playing ? "\uE769" : "\uE768";
        TimelinePlayText.Text = _playing ? "暂停" : "播放";
        if (!_activeIsTimeline && _previewRow is not null && _playing)
            CurrentSoundText.Text = "播放：" + _previewRow.Name;
        else if (_playing)
            CurrentSoundText.Text = "时间轴播放中";
        else if (!_playing)
            CurrentSoundText.Text = "未在播放";
    }

    private void UpdateTimelineText()
    {
        var dur = _player?.PlaybackSession?.NaturalDuration.TotalSeconds ?? 0;
        TimelineTime.Text = $"{TimeSpan.FromSeconds(_playhead):m\\:ss\\.f} / {TimeSpan.FromSeconds(TotalSeconds):m\\:ss}";
    }
}