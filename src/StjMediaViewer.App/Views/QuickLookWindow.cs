using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media.Animation;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 空格快速预览窗口（类 macOS Quick Look）：独立小窗、置顶、按空格/Esc 关闭。
/// 双击仍是全屏预览层。
/// </summary>
public sealed class QuickLookWindow : Window
{
    private readonly Grid _root;
    private readonly TextBlock _titleText;
    private readonly TextBlock _metaText;
    private readonly Grid _mediaHost;
    private readonly ScaleTransform _scale = new() { ScaleX = 1, ScaleY = 1 };
    private readonly TranslateTransform _translate = new();
    private ScrollViewer? _imageScroll;
    private double _zoom = 1;
    private Windows.Foundation.Point _panStart;
    private double _panOffsetX, _panOffsetY;
    private bool _panning;
    private bool _closing;
    private RectInt32 _finalRect;
    private DispatcherTimer? _windowTimer;
    private MediaPlayer? _player;
    private MediaPlayerElement? _video;
    private int _showVersion;
    private Button? _playButton;
    private FontIcon? _playGlyph;

    public QuickLookWindow()
    {
        Title = "快速预览";

        _titleText = new TextBlock
        {
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _metaText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.65,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
        };

        var header = new Grid { Padding = new Thickness(16, 10, 16, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(_titleText);
        texts.Children.Add(_metaText);
        header.Children.Add(texts);

        _mediaHost = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };

        var hint = new TextBlock
        {
            Text = "空格 / Esc 关闭",
            FontSize = 11,
            Opacity = 0.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 6, 16, 10),
        };

        _root = new Grid { Background = (Brush)Application.Current.Resources["AppWindowBackgroundBrush"] };
        _root.Children.Add(_mediaHost);
        // 标题栏内嵌在图片上方（半透明压层），窗口无系统标题栏。
        header.VerticalAlignment = VerticalAlignment.Top;
        header.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _root.Children.Add(header);
        hint.VerticalAlignment = VerticalAlignment.Bottom;
        _root.Children.Add(hint);
        _root.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        _root.RenderTransform = new TransformGroup
        {
            Children = { _scale, _translate },
        };
        _root.IsTabStop = true;
        _root.KeyDown += Root_KeyDown;

        Content = _root;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(header);
    }

    public void Show(MediaAsset asset)
    {
        _showVersion++;
        _titleText.Text = string.IsNullOrWhiteSpace(asset.Title) ? asset.FileName : asset.Title!;
        _metaText.Text = $"{asset.DisplayDevice} · {asset.CapturedAt:yyyy-MM-dd HH:mm} · {asset.FormatCode}";
        _mediaHost.Children.Clear();
        StopPlayer();

        switch (asset.Kind)
        {
            case MediaKind.Image:
                ShowImage(asset);
                break;
            case MediaKind.Video:
                ShowVideo(asset);
                break;
            case MediaKind.Audio:
                ShowAudio(asset);
                break;
            default:
                ShowPlaceholder("这个类型没有快速预览");
                break;
        }

        Activate();
        CenterOnScreen();
        RunOpenAnimation();
        DispatcherQueue.TryEnqueue(() => _root.Focus(FocusState.Programmatic));
    }

    private void ShowImage(MediaAsset asset)
    {
        try
        {
            var bitmap = new BitmapImage { UriSource = new Uri(asset.FullPath) };
            var transform = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
            var image = new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(12),
                RenderTransform = transform,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            };
            _zoom = 1;
            _panOffsetX = 0; _panOffsetY = 0;
            var host = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            host.Children.Add(image);
            host.PointerWheelChanged += (_, e) =>
            {
                var delta = e.GetCurrentPoint(host).Properties.MouseWheelDelta;
                _zoom = Math.Clamp(_zoom * (delta > 0 ? 1.12 : 1 / 1.12), 0.5, 8);
                transform.ScaleX = _zoom; transform.ScaleY = _zoom;
                e.Handled = true;
            };
            host.PointerPressed += (_, e) =>
            {
                _panning = true;
                _panStart = e.GetCurrentPoint(host).Position;
                _panOffsetX = image.Translation.X; _panOffsetY = image.Translation.Y;
                host.CapturePointer(e.Pointer);
            };
            host.PointerMoved += (_, e) =>
            {
                if (!_panning) return;
                var p = e.GetCurrentPoint(host).Position;
                image.Translation = new System.Numerics.Vector3(
                    (float)(_panOffsetX + p.X - _panStart.X),
                    (float)(_panOffsetY + p.Y - _panStart.Y), 0);
            };
            host.PointerReleased += (_, e) =>
            {
                _panning = false;
                host.ReleasePointerCapture(e.Pointer);
            };
            _mediaHost.Children.Add(host);
            bitmap.ImageFailed += (_, _) => ShowPlaceholder("这张图没有可用的内嵌预览（RAW 请用双击全屏预览）");
        }
        catch
        {
            ShowPlaceholder("无法加载预览");
        }
    }

    private void ShowVideo(MediaAsset asset)
    {
        var version = _showVersion;
        var autoProxy = AppServices.Settings.Current.VideoProxy.AutoUseInQuickLook;
        var proxy = AppServices.VideoProxy;
        var sourcePath = asset.FullPath;
        var usingProxy = false;
        if (autoProxy && proxy is { IsAvailable: true })
        {
            try
            {
                var cached = proxy.ProxyPathFor(asset.FullPath);
                if (File.Exists(cached) && new FileInfo(cached).Length > 4096)
                {
                    sourcePath = cached;
                    usingProxy = true;
                }
            }
            catch { }
        }

        AttachVideo(sourcePath);
        if (usingProxy)
            _metaText.Text += " · 预览代理";
        if (usingProxy || !autoProxy) return;

        // 先按原文件播放；系统解码器不支持（4:2:2 / 10-bit / HEVC / ProRes…）时当场生成代理再切过去
        try
        {
            if (_video?.MediaPlayer is { } player)
            {
                player.MediaFailed += async (_, _) =>
                {
                    try
                    {
                        if (version != _showVersion || proxy is null || !proxy.IsAvailable) return;
                        _metaText.Text += " · 正在生成预览代理…";
                        var proxyPath = await proxy.EnsureProxyAsync(asset.FullPath, null, CancellationToken.None);
                        if (string.IsNullOrEmpty(proxyPath) || version != _showVersion) return;
                        AttachVideo(proxyPath);
                        _metaText.Text = _metaText.Text.Replace(" · 正在生成预览代理…", "") + " · 预览代理";
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"[quicklook] 生成预览代理失败：{asset.FileName}", ex);
                    }
                };
            }
        }
        catch { }
    }

    private void AttachVideo(string path)
    {
        StopPlayer();
        _mediaHost.Children.Clear();
        _video = new MediaPlayerElement
        {
            Source = MediaSource.CreateFromUri(new Uri(path)),
            AreTransportControlsEnabled = true,
            AutoPlay = true,
            Stretch = Stretch.Uniform,
        };
        _mediaHost.Children.Add(_video);
    }

    private void ShowAudio(MediaAsset asset)
    {
        var panel = new StackPanel
        {
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(new FontIcon
        {
            Glyph = "\uE8D6",
            FontSize = 64,
            Opacity = 0.5,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        _playGlyph = new FontIcon { Glyph = "\uE768", FontSize = 14 };
        var text = new TextBlock { Text = "播放", FontSize = 12 };
        _playButton = new Button
        {
            Style = (Style)Application.Current.Resources["AppSubtleButtonStyle"],
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { _playGlyph, text },
            },
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _playButton.Click += (_, _) =>
        {
            if (_player is null) return;
            if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
            {
                _player.Pause();
                _playGlyph.Glyph = "\uE768";
                text.Text = "播放";
            }
            else
            {
                _player.Play();
                _playGlyph.Glyph = "\uE769";
                text.Text = "暂停";
            }
        };
        panel.Children.Add(_playButton);

        _player = new MediaPlayer();
        _player.Source = MediaSource.CreateFromUri(new Uri(asset.FullPath));
        _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_playGlyph is not null) _playGlyph.Glyph = "\uE768";
            text.Text = "播放";
        });
        _mediaHost.Children.Add(panel);
    }

    private void ShowPlaceholder(string text)
    {
        _mediaHost.Children.Clear();
        var panel = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(new FontIcon { Glyph = "\uE8B7", FontSize = 48, Opacity = 0.5 });
        panel.Children.Add(new TextBlock { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
        _mediaHost.Children.Add(panel);
    }

    private void StopPlayer()
    {
        try
        {
            if (_player is not null)
            {
                _player.Pause();
                _player.Source = null;
                _player.Dispose();
                _player = null;
            }
            _video?.MediaPlayer?.Pause();
            _video = null;
        }
        catch { }
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Space or VirtualKey.Escape)
        {
            e.Handled = true;
            CloseAnimated();
        }
    }

    private void AnimateWindowOpen()
    {
        try
        {
            var target = _finalRect;
            var startScale = 0.86;
            var sw = (int)(target.Width * startScale);
            var sh = (int)(target.Height * startScale);
            var sx = target.X + (target.Width - sw) / 2;
            var sy = target.Y + (target.Height - sh) / 2;
            AppWindow.MoveAndResize(new RectInt32(sx, sy, sw, sh));

            var steps = 10;
            var step = 0;
            _windowTimer?.Stop();
            _windowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(14) };
            _windowTimer.Tick += (_, _) =>
            {
                step++;
                var t = Math.Min(1.0, step / (double)steps);
                var e = 1 - Math.Pow(1 - t, 3); // easeOutCubic
                var w = (int)(sw + (target.Width - sw) * e);
                var h = (int)(sh + (target.Height - sh) * e);
                AppWindow.MoveAndResize(new RectInt32(
                    target.X + (target.Width - w) / 2,
                    target.Y + (target.Height - h) / 2, w, h));
                if (step >= steps) { _windowTimer?.Stop(); AppWindow.MoveAndResize(target); }
            };
            _windowTimer.Start();
        }
        catch { try { AppWindow.MoveAndResize(_finalRect); } catch { } }
    }

    private void AnimateWindowClose(Action done)
    {
        try
        {
            var target = _finalRect;
            var steps = 8;
            var step = 0;
            _windowTimer?.Stop();
            _windowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(14) };
            _windowTimer.Tick += (_, _) =>
            {
                step++;
                var t = Math.Min(1.0, step / (double)steps);
                var e = t * t; // easeInQuad
                var w = (int)(target.Width * (1 - 0.14 * e));
                var h = (int)(target.Height * (1 - 0.14 * e));
                AppWindow.MoveAndResize(new RectInt32(
                    target.X + (target.Width - w) / 2,
                    target.Y + (target.Height - h) / 2, w, h));
                if (step >= steps) { _windowTimer?.Stop(); done(); }
            };
            _windowTimer.Start();
        }
        catch { done(); }
    }

    private void RunOpenAnimation()
    {
        try
        {
            _root.Opacity = 0;
            _scale.ScaleX = 0.9;
            _scale.ScaleY = 0.9;
            _translate.Y = 18;

            var sb = new Storyboard();
            AddAnim(sb, _root, "Opacity", 0, 1, 190);
            AddAnim(sb, _scale, "ScaleX", 0.9, 1, 240);
            AddAnim(sb, _scale, "ScaleY", 0.9, 1, 240);
            AddAnim(sb, _translate, "Y", 18, 0, 260);
            sb.Begin();
        }
        catch { _root.Opacity = 1; }
    }

    private static void AddAnim(Storyboard sb, DependencyObject target, string property, double from, double to, int ms)
    {
        var anim = new DoubleAnimation
        {
            From = from, To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    private void CloseAnimated()
    {
        if (_closing) return;
        _closing = true;
        try
        {
            var sb = new Storyboard();
            AddAnim(sb, _root, "Opacity", _root.Opacity, 0, 140);
            var sx = new DoubleAnimation { To = 0.92, Duration = new Duration(TimeSpan.FromMilliseconds(160)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            Storyboard.SetTarget(sx, _scale); Storyboard.SetTargetProperty(sx, "ScaleX"); sb.Children.Add(sx);
            var sy = new DoubleAnimation { To = 0.92, Duration = new Duration(TimeSpan.FromMilliseconds(160)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            Storyboard.SetTarget(sy, _scale); Storyboard.SetTargetProperty(sy, "ScaleY"); sb.Children.Add(sy);
            sb.Completed += (_, _) => { try { Close(); } catch { } };
            sb.Begin();
            return;
            sb.Begin();
        }
        catch { Close(); }
    }

    private void CenterOnScreen()
    {
        try
        {
            var appWindow = AppWindow;
            var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var w = Math.Min((int)(area.Width * 0.6), 1100);
            var h = Math.Min((int)(area.Height * 0.66), 760);
            _finalRect = new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
            appWindow.MoveAndResize(_finalRect);
            if (appWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = true;
        }
        catch { }
    }
}