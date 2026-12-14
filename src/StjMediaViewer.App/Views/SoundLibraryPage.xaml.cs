using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using StjMediaViewer.App.Controls;
using StjMediaViewer.App.Services;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;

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

    // ================================================== 框选状态
    private bool _marqueeActive;
    private bool _marqueeAdditive;
    private Windows.Foundation.Point _marqueeStart;
    /// <summary>Ctrl 框选时叠加的“原有选中项”。</summary>
    private readonly List<SoundRow> _marqueeBase = new();
    /// <summary>指针移动合并到一帧一次（高频拖动时不再每个 PointerMoved 都全量算）。</summary>
    private bool _marqueeTickQueued;
    private Windows.Foundation.Point _marqueePending;
    private Windows.Foundation.Point _marqueePendingGridPoint;
    /// <summary>框选拖到上下边缘时的自动滚动定时器。</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _marqueeScrollTimer;
    private ScrollViewer? _soundScroller;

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
        // 框选过程中由框选逻辑统一写 SelectedItems，这里不要动，否则每张卡都会打断框选
        if (_marqueeActive) return;
        // 单击卡片 = 单选：把 GridView 的选中同步成该行，保证卡片 / 框选 / 详情面板一致
        try
        {
            if (SoundGrid.SelectedItems.OfType<SoundRow>().Any(r => !ReferenceEquals(r, row)))
                SoundGrid.SelectedItems.Clear();
            if (!SoundGrid.SelectedItems.Contains(row)) SoundGrid.SelectedItems.Add(row);
            SoundGrid.SelectedItem = row;
        }
        catch (Exception ex) { Log.Warn("同步音效选中失败", ex); }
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
        // 多选：优先用 GridView 的选中项（框选 / Ctrl 多选），没有选中项时退回单击记录的那一个。
        var rows = SoundGrid.SelectedItems.OfType<SoundRow>().ToList();
        if (rows.Count == 0 && _selected is not null) rows.Add(_selected);
        if (rows.Count == 0) { ConvertStatus.Text = "先点一个音效。"; return; }
        var format = FormatBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(format)) return;
        if (!SameFolderSwitch.IsOn && string.IsNullOrWhiteSpace(_outputFolder))
        {
            ConvertStatus.Text = "先选择输出文件夹。";
            return;
        }
        var assets = rows.Select(row => new MediaAsset
        {
            Id = "sfx:" + row.Item.FullPath,
            FullPath = row.Item.FullPath,
            FileName = row.Name,
            Kind = MediaKind.Audio,
            FormatCode = Path.GetExtension(row.Name).TrimStart('.').ToUpperInvariant(),
        }).ToArray();
        ConvertButton.IsEnabled = false;
        ConvertStatus.Text = assets.Length == 1 ? "正在转换…" : $"正在转换 {assets.Length} 个音效…";
        try
        {
            var progress = new Progress<(int Done, int Total, string Current)>(p =>
                ConvertStatus.Text = $"转换 {p.Done + 1}/{p.Total}：{p.Current}");
            var result = await MediaConvertService.ConvertAsync(
                assets, format!, SameFolderSwitch.IsOn ? null : _outputFolder, progress);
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

    // ================================================== 框选

    private void SoundGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            var point = e.GetCurrentPoint(SoundGrid);
            if (!point.Properties.IsLeftButtonPressed) return;
            if (IsOnScrollBar(e.OriginalSource as DependencyObject)) return;
            // 只有按在空白处（不在任何 GridViewItem 容器内）才开始框选；
            // 按在卡片上仍走卡片自己的点选 / 拖播放头。
            if (FindAncestor<GridViewItem>(e.OriginalSource as DependencyObject) is not null) return;

            _marqueeActive = true;
            _marqueeAdditive = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);
            _marqueeStart = e.GetCurrentPoint(MarqueeCanvas).Position;
            _marqueePending = _marqueeStart;
            _marqueePendingGridPoint = point.Position;

            _marqueeBase.Clear();
            if (_marqueeAdditive)
                foreach (var row in SoundGrid.SelectedItems.OfType<SoundRow>())
                    _marqueeBase.Add(row);

            ShowMarquee(new Windows.Foundation.Rect(_marqueeStart, _marqueeStart));
            SoundGrid.CapturePointer(e.Pointer);
            StartMarqueeAutoScroll();
            e.Handled = true;
        }
        catch (Exception ex) { Log.Warn("音效框选按下失败", ex); }
    }

    private void SoundGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_marqueeActive) return;
        // 高频指针事件 → 每帧只算一次，避免拖动时一卡一卡
        _marqueePending = e.GetCurrentPoint(MarqueeCanvas).Position;
        _marqueePendingGridPoint = e.GetCurrentPoint(SoundGrid).Position;
        e.Handled = true;
        if (_marqueeTickQueued) return;
        _marqueeTickQueued = true;
        DispatcherQueue.TryEnqueue(MarqueeTick);
    }

    private void MarqueeTick()
    {
        _marqueeTickQueued = false;
        if (!_marqueeActive) return;
        try
        {
            var rect = NormalizeRect(_marqueeStart, _marqueePending);
            MarqueeRect.Width = rect.Width;
            MarqueeRect.Height = rect.Height;
            Canvas.SetLeft(MarqueeRect, rect.X);
            Canvas.SetTop(MarqueeRect, rect.Y);
            ApplyMarqueeSelection(rect);
        }
        catch (Exception ex) { Log.Warn("音效框选移动失败", ex); }
    }

    private void SoundGrid_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_marqueeActive) return;
        _marqueeActive = false;
        try
        {
            EndMarquee();
            SoundGrid.ReleasePointerCapture(e.Pointer);
        }
        catch { /* 指针已释放 */ }
        e.Handled = true;
    }

    private void SoundGrid_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_marqueeActive) return;
        _marqueeActive = false;
        EndMarquee();
    }

    private void EndMarquee()
    {
        StopMarqueeAutoScroll();
        _marqueeTickQueued = false;
        MarqueeRect.Visibility = Visibility.Collapsed;
        MarqueeRect.Width = 0;
        MarqueeRect.Height = 0;

        // 框选结束后：详情面板跟随第一个选中项（不动 SelectedItems，避免破坏多选）
        var selected = SoundGrid.SelectedItems.OfType<SoundRow>().ToList();
        if (selected.Count == 0) return;
        _selected = selected[0];
        ShowDetails(_selected);
    }

    private void ShowMarquee(Windows.Foundation.Rect rect)
    {
        MarqueeRect.Visibility = Visibility.Visible;
        MarqueeRect.Width = Math.Max(1, rect.Width);
        MarqueeRect.Height = Math.Max(1, rect.Height);
        Canvas.SetLeft(MarqueeRect, rect.X);
        Canvas.SetTop(MarqueeRect, rect.Y);
    }

    private static Windows.Foundation.Rect NormalizeRect(Windows.Foundation.Point a, Windows.Foundation.Point b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new Windows.Foundation.Rect(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    }

    /// <summary>把与框选矩形相交的（已实现出来的）卡片写进 GridView 的选中集。</summary>
    private void ApplyMarqueeSelection(Windows.Foundation.Rect rect)
    {
        // 只遍历“已经实现出来的”容器（视口内若干个），不对全部 Index 逐个找容器
        var panel = SoundGrid.ItemsPanelRoot;
        if (panel is null) return;

        var wanted = new HashSet<SoundRow>(_marqueeBase);
        foreach (var child in panel.Children)
        {
            if (child is not GridViewItem container) continue;
            if (container.ActualWidth <= 0 || container.ActualHeight <= 0) continue;

            Windows.Foundation.Rect bounds;
            try
            {
                bounds = container.TransformToVisual(MarqueeCanvas)
                    .TransformBounds(new Windows.Foundation.Rect(0, 0, container.ActualWidth, container.ActualHeight));
            }
            catch
            {
                continue;
            }

            var intersects = rect.X < bounds.X + bounds.Width && rect.X + rect.Width > bounds.X &&
                             rect.Y < bounds.Y + bounds.Height && rect.Y + rect.Height > bounds.Y;
            if (!intersects) continue;
            if (SoundGrid.ItemFromContainer(container) is SoundRow row) wanted.Add(row);
        }

        // 引用相等即可（SoundRow 没有重写 Equals），按数据源顺序整理后一次性写入选中集
        var current = SoundGrid.SelectedItems.OfType<SoundRow>().ToHashSet();
        if (current.SetEquals(wanted)) return;
        try
        {
            // 音效数量少，直接 Clear/Add 足够快；指针移动已经节流到每帧一次
            SoundGrid.SelectedItems.Clear();
            foreach (var row in ViewModel.Sounds)
                if (wanted.Contains(row)) SoundGrid.SelectedItems.Add(row);
        }
        catch (Exception ex) { Log.Warn("同步音效框选结果失败", ex); }
    }

    private void StartMarqueeAutoScroll()
    {
        if (_marqueeScrollTimer is null)
        {
            _marqueeScrollTimer = DispatcherQueue.CreateTimer();
            _marqueeScrollTimer.Interval = TimeSpan.FromMilliseconds(16);
            _marqueeScrollTimer.IsRepeating = true;
            _marqueeScrollTimer.Tick += (_, _) => MarqueeAutoScrollTick();
        }
        _marqueeScrollTimer.Start();
    }

    private void StopMarqueeAutoScroll() => _marqueeScrollTimer?.Stop();

    /// <summary>拖到上下边缘时自动滚动（简化为每帧 ±18px，边界 64px），滚动后重算框选。</summary>
    private void MarqueeAutoScrollTick()
    {
        if (!_marqueeActive) { StopMarqueeAutoScroll(); return; }
        _soundScroller ??= FindDescendant<ScrollViewer>(SoundGrid);
        if (_soundScroller is null) return;

        var height = SoundGrid.ActualHeight;
        if (height <= 0) return;
        const double edge = 64;
        const double step = 18;
        var y = _marqueePendingGridPoint.Y;
        double delta = 0;
        if (y < edge) delta = -step;
        else if (y > height - edge) delta = step;
        if (Math.Abs(delta) < 0.5) return;

        var max = _soundScroller.ScrollableHeight;
        var target = Math.Clamp(_soundScroller.VerticalOffset + delta, 0, max);
        if (Math.Abs(target - _soundScroller.VerticalOffset) < 0.5) return;

        _soundScroller.ChangeView(null, target, null, true);
        ApplyMarqueeSelection(NormalizeRect(_marqueeStart, _marqueePending));
    }

    private static bool IsOnScrollBar(DependencyObject? source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollBar) return true;
            if (node is GridView) return false;
        }
        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match) return match;
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject? node) where T : DependencyObject
    {
        if (node is null) return null;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }
}