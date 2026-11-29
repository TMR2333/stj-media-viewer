using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using StjMediaViewer.App.Services;
using StjMediaViewer.App.ViewModels;

namespace StjMediaViewer.App.Controls;

/// <summary>
/// 音效卡片 = 一个内嵌的迷你时间轴：波形 + 时间刻度 + 可拖动播放头。
/// 单击选中，双击播放，拖动/点击刻度定位播放位置（由页面统一播放）。
/// </summary>
public sealed class SoundCard : UserControl
{
    public static event Action<SoundRow, double>? SeekRequested;
    public static event Action<SoundRow>? PlayRequested;
    public static event Action<SoundRow>? Selected;
    public static event Action<SoundRow>? DragStarted;
    public static event Action<SoundRow>? DragEnded;

    public static readonly DependencyProperty SoundProperty = DependencyProperty.Register(
        nameof(Sound), typeof(object), typeof(SoundCard), new PropertyMetadata(null, OnSoundChanged));

    private readonly Grid _root;
    private readonly Image _wave = new() { Stretch = Stretch.Fill };
    private readonly Canvas _ruler = new() { Height = 12, IsHitTestVisible = false };
    private readonly Rectangle _playhead;
    private readonly TranslateTransform _playheadX = new();
    private readonly Rectangle _hoverLine;
    private readonly TranslateTransform _hoverX = new();
    private readonly TextBlock _name;
    private readonly TextBlock _duration;
    private double _progress;
    private bool _dragging;

    public object? Sound
    {
        get => GetValue(SoundProperty);
        set => SetValue(SoundProperty, value);
    }

    public SoundCard()
    {
        _name = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2 };
        _duration = new TextBlock { FontSize = 10, Opacity = 0.65 };
        _playhead = new Rectangle
        {
            Width = 2,
            Fill = (Brush)Application.Current.Resources["AccentBrush"],
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        _playhead.HorizontalAlignment = HorizontalAlignment.Left;
        _playhead.RenderTransform = _playheadX;
        _playhead.VerticalAlignment = VerticalAlignment.Stretch;
        _playhead.Margin = new Thickness(0, 0, 0, 0);
        _hoverLine = new Rectangle
        {
            Width = 2,
            Fill = (Brush)Application.Current.Resources["AccentBrush"],
            Opacity = 0.35,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            RenderTransform = _hoverX,
        };
        var waveHost = new Grid { Height = 64 };
        waveHost.Children.Add(_wave);
        waveHost.Children.Add(_ruler);
        waveHost.Children.Add(_hoverLine);
        waveHost.Children.Add(_playhead);

        var stack = new StackPanel { Spacing = 3 };
        stack.Children.Add(waveHost);
        stack.Children.Add(_name);
        stack.Children.Add(_duration);

        _root = new Grid
        {
            Width = 240,
            Height = 140,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["AppSurfaceBrush"],
            BorderBrush = (Brush)Application.Current.Resources["AppCardStrokeBrush"],
            BorderThickness = new Thickness(1),
            Children = { stack },
        };
        Content = _root;

        _root.PointerPressed += (_, e) =>
        {
            _dragging = true;
            _root.CapturePointer(e.Pointer);
            _hoverLine.Visibility = Visibility.Collapsed;
            ApplyPointer(e, solid: true);
            if (Sound is SoundRow row)
            {
                Selected?.Invoke(row);
                DragStarted?.Invoke(row);
            }
            e.Handled = true;
        };
        _root.PointerEntered += (_, e) =>
        {
            if (!_dragging) UpdateHover(e);
        };
        _root.PointerExited += (_, _) =>
        {
            if (!_dragging) _hoverLine.Visibility = Visibility.Collapsed;
        };
        _root.PointerMoved += (_, e) =>
        {
            if (_dragging) ApplyPointer(e, solid: true);
            else UpdateHover(e);
            if (_dragging) e.Handled = true;
        };
        _root.PointerReleased += (_, e) =>
        {
            _dragging = false;
            _root.ReleasePointerCapture(e.Pointer);
            if (Sound is SoundRow row)
            {
                SeekRequested?.Invoke(row, _progress);
                DragEnded?.Invoke(row);
            }
            e.Handled = true;
        };
        _root.DoubleTapped += (_, e) =>
        {
            if (Sound is SoundRow row) PlayRequested?.Invoke(row);
            e.Handled = true;
        };
    }

    private static void OnSoundChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SoundCard card) card.Bind();
    }

    private void Bind()
    {
        if (Sound is not SoundRow row) return;
        _name.Text = row.Name;
        _duration.Text = row.DurationText;
        _wave.Source = row.Waveform is null ? null : new BitmapImage(new Uri(row.Item.WaveformPath!));
        _ruler.Children.Clear();
        _playhead.Visibility = Visibility.Collapsed;
    }

    /// <summary>页面刷新播放进度（0..1）。</summary>
    public void SetProgress(double fraction, bool playing)
    {
        _progress = Math.Clamp(fraction, 0, 1);
        _playhead.Visibility = Visibility.Visible;
        _playhead.Opacity = playing ? 1 : 0.5;
        PositionPlayhead();
    }

    private void PositionPlayhead()
    {
        if (_root.ActualWidth <= 0) return;
        var x = Math.Max(0, (_root.ActualWidth - 16) * _progress);
        _playheadX.X = x; // 只改渲染变换，拖动时不触发布局，避免一卡一卡
    }

    private void UpdateHover(PointerRoutedEventArgs e)
    {
        if (_root.ActualWidth <= 0) return;
        var w = Math.Max(1, _root.ActualWidth - 16);
        var x = Math.Clamp(e.GetCurrentPoint(_root).Position.X - 8, 0, w);
        _hoverX.X = x;
        _hoverLine.Visibility = Visibility.Visible;
    }

    private void ApplyPointer(PointerRoutedEventArgs e, bool solid)
    {
        var w = Math.Max(1, _root.ActualWidth - 16);
        var x = e.GetCurrentPoint(_root).Position.X - 8;
        _progress = Math.Clamp(x / w, 0, 1);
        _playhead.Visibility = Visibility.Visible;
        _playhead.Opacity = solid ? 1 : 0.35;
        PositionPlayhead();
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        SizeChanged += (_, _) =>
        {
            DrawRuler();
            SetProgress(_progress, playing: false);
        };
    }

    private void DrawRuler()
    {
        _ruler.Children.Clear();
        if (Sound is not SoundRow row || _root.ActualWidth <= 0) return;
        var w = Math.Max(1, _root.ActualWidth - 16);
        var dur = row.Item.DurationSeconds > 0 ? row.Item.DurationSeconds : 0;
        var steps = 4;
        for (var i = 0; i <= steps; i++)
        {
            var x = w * i / steps;
            var tick = new Line
            {
                X1 = x, X2 = x, Y1 = 3, Y2 = 9,
                Stroke = (Brush)Application.Current.Resources["AppDividerBrush"],
                StrokeThickness = 1,
                IsHitTestVisible = false,
            };
            _ruler.Children.Add(tick);
            if (i % 2 == 0)
            {
                var label = new TextBlock
                {
                    Text = dur > 0 ? TimeSpan.FromSeconds(dur * i / steps).ToString(@"m\:ss") : "",
                    FontSize = 9,
                    Opacity = 0.6,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(label, Math.Min(x + 2, w - 24));
                _ruler.Children.Add(label);
            }
        }
    }
}