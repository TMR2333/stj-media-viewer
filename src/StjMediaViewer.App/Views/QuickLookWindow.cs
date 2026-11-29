using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using StjMediaViewer.Core.Models;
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
    private MediaPlayer? _player;
    private MediaPlayerElement? _video;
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

        var close = new Button
        {
            Style = (Style)Application.Current.Resources["AppIconButtonStyle"],
            Content = new FontIcon { Glyph = "\uE711", FontSize = 12 },
        };
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 1);
        header.Children.Add(close);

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
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.Children.Add(header);
        Grid.SetRow(_mediaHost, 1);
        _root.Children.Add(_mediaHost);
        Grid.SetRow(hint, 2);
        _root.Children.Add(hint);
        _root.IsTabStop = true;
        _root.KeyDown += Root_KeyDown;

        Content = _root;
    }

    public void Show(MediaAsset asset)
    {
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
        DispatcherQueue.TryEnqueue(() => _root.Focus(FocusState.Programmatic));
    }

    private void ShowImage(MediaAsset asset)
    {
        try
        {
            var bitmap = new BitmapImage { UriSource = new Uri(asset.FullPath) };
            _mediaHost.Children.Add(new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(12),
            });
            bitmap.ImageFailed += (_, _) => ShowPlaceholder("这张图没有可用的内嵌预览（RAW 请用双击全屏预览）");
        }
        catch
        {
            ShowPlaceholder("无法加载预览");
        }
    }

    private void ShowVideo(MediaAsset asset)
    {
        _video = new MediaPlayerElement
        {
            Source = MediaSource.CreateFromUri(new Uri(asset.FullPath)),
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
            Close();
        }
    }

    private void CenterOnScreen()
    {
        try
        {
            var appWindow = AppWindow;
            var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var w = Math.Min((int)(area.Width * 0.6), 1100);
            var h = Math.Min((int)(area.Height * 0.66), 760);
            appWindow.MoveAndResize(new RectInt32(
                area.X + (area.Width - w) / 2,
                area.Y + (area.Height - h) / 2, w, h));
            if (appWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = true;
        }
        catch { }
    }
}