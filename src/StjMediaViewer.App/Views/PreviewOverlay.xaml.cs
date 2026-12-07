using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using StjMediaViewer.App.ViewModels;
using StjMediaViewer.Core.Models;
using StjMediaViewer.Core.Util;
using Windows.System;
using Windows.Media.Core;
using Windows.Media.Playback;
using Microsoft.UI.Xaml.Media.Animation;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 全屏预览覆盖层：图片缩放/平移、视频播放、左右翻页、评分与色标快捷操作。
/// 由 <see cref="ShellPage"/> 挂在整个窗口最上层，因此能盖住顶栏与状态栏。
/// </summary>
public sealed partial class PreviewOverlay : UserControl
{
    private bool _dragging;
    private Windows.Foundation.Point _dragStartPoint;
    private double _dragStartHorizontal;
    private double _dragStartVertical;
    private MediaPlayer? _audioPlayer;
    private Microsoft.UI.Xaml.DispatcherTimer? _audioTimer;
    private bool _closing;
    private bool _suppressZoomText;

    public PreviewOverlay()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        // 系统解码器（Media Foundation）不支持 4:2:2 / 10-bit / HEVC 时，
        // MediaPlayerElement 会抛 MediaFailed：这时切到 ffmpeg 生成的预览代理。
        VideoPlayer.Loaded += (_, _) => HookMediaPlayer();
        // ScrollViewer 自带 ZoomMode 会把滚轮当成滚动/缩放处理，这里用 handledEventsToo 抢在前面，
        // 保证"滚轮 = 以指针为中心缩放"这一条交互契约稳定生效。
        AddHandler(PointerWheelChangedEvent, new PointerEventHandler(Overlay_WheelZoom), true);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PreviewViewModel.Current) or nameof(PreviewViewModel.Index))
                SetupAudio();
        };
    }

    public PreviewViewModel ViewModel => PreviewViewModel.Shared;

    // ==================================================================================
    //  打开 / 关闭
    // ==================================================================================
    public void Show(IReadOnlyList<MediaAsset> assets, int index)
    {
        _closing = false;
        ViewModel.Open(assets, index);
        RunOpenAnimation();
        SetupAudio();
        DispatcherQueue.TryEnqueue(() =>
        {
            ResetZoom();
            // 把焦点放到关闭按钮上：Esc / ← / → 等按键才能沿视觉树冒泡到 OverlayRoot。
            try { CloseButton.Focus(FocusState.Programmatic); }
            catch { /* 焦点设置失败不影响可用性 */ }
        });
    }

    public void Close()
    {
        if (_closing) return;
        if (!ViewModel.IsOpen) return;
        _closing = true;
        RunCloseAnimation(() =>
        {
            try { VideoPlayer.MediaPlayer?.Pause(); } catch { /* 播放器未就绪时忽略 */ }
            StopAudio();
            _dragging = false;
            ViewModel.Close();
            _closing = false;
        });
    }

    // ---------------- 过渡动画 ----------------
    private void RunOpenAnimation()
    {
        try
        {
            OverlayRoot.Opacity = 0;
            AnimScale.ScaleX = 0.985;
            AnimScale.ScaleY = 0.985;

            var sb = new Storyboard();
            var fade = new DoubleAnimation
            {
                From = 0, To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(150)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(fade, OverlayRoot);
            Storyboard.SetTargetProperty(fade, "Opacity");
            sb.Children.Add(fade);

            foreach (var prop in new[] { "ScaleX", "ScaleY" })
            {
                var scale = new DoubleAnimation
                {
                    From = 0.985, To = 1,
                    Duration = new Duration(TimeSpan.FromMilliseconds(170)),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                Storyboard.SetTarget(scale, AnimScale);
                Storyboard.SetTargetProperty(scale, prop);
                sb.Children.Add(scale);
            }
            sb.Begin();
        }
        catch { OverlayRoot.Opacity = 1; }
    }

    private void RunCloseAnimation(Action done)
    {
        try
        {
            var sb = new Storyboard();
            var fade = new DoubleAnimation
            {
                From = OverlayRoot.Opacity, To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(120)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            };
            Storyboard.SetTarget(fade, OverlayRoot);
            Storyboard.SetTargetProperty(fade, "Opacity");
            sb.Children.Add(fade);
            sb.Completed += (_, _) => done();
            sb.Begin();
        }
        catch { done(); }
    }

    // ---------------- 音频播放 ----------------
    private void SetupAudio()
    {
        try
        {
            if (!ViewModel.IsOpen || ViewModel.Current is not { Kind: MediaKind.Audio } asset ||
                !File.Exists(asset.FullPath))
            {
                StopAudio();
                return;
            }
            _audioPlayer ??= new MediaPlayer();
            _audioPlayer.Source = MediaSource.CreateFromUri(new Uri(asset.FullPath));
            _audioPlayer.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(UpdateAudioUi);
            _audioTimer ??= new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _audioTimer.Tick -= AudioTimer_Tick;
            _audioTimer.Tick += AudioTimer_Tick;
            _audioTimer.Start();
            UpdateAudioUi();
        }
        catch (Exception ex) { Log.Warn("预览音频初始化失败", ex); }
    }

    private void AudioTimer_Tick(object? sender, object e) => UpdateAudioUi();

    private void UpdateAudioUi()
    {
        try
        {
            var playing = _audioPlayer?.PlaybackSession?.PlaybackState == MediaPlaybackState.Playing;
            AudioPlayGlyph.Glyph = playing ? "\uE769" : "\uE768";
            AudioPlayText.Text = playing ? "暂停" : "播放";
            if (_audioPlayer?.PlaybackSession is { } session && session.NaturalDuration > TimeSpan.Zero)
                AudioTime.Text = $"{session.Position:mm\\:ss} / {session.NaturalDuration:mm\\:ss}";
        }
        catch { }
    }

    private void AudioPlay_Click(object sender, RoutedEventArgs e) => ToggleAudio();

    private void ToggleAudio()
    {
        try
        {
            if (_audioPlayer?.PlaybackSession is not { } session) return;
            if (session.PlaybackState == MediaPlaybackState.Playing)
            {
                _audioPlayer.Pause();
            }
            else
            {
                if (session.NaturalDuration > TimeSpan.Zero && session.Position >= session.NaturalDuration)
                    session.Position = TimeSpan.Zero;
                _audioPlayer.Play();
            }
            UpdateAudioUi();
        }
        catch (Exception ex) { Log.Warn("音频播放失败", ex); }
    }

    private void StopAudio()
    {
        try
        {
            _audioTimer?.Stop();
            if (_audioPlayer is not null)
            {
                _audioPlayer.Pause();
                _audioPlayer.Source = null;
            }
            AudioTime.Text = "0:00 / 0:00";
            AudioPlayGlyph.Glyph = "\uE768";
            AudioPlayText.Text = "播放";
        }
        catch { }
    }

    private Windows.Media.Playback.MediaPlayer? _hookedPlayer;

    private void HookMediaPlayer()
    {
        try
        {
            var player = VideoPlayer.MediaPlayer;
            if (player is null || ReferenceEquals(player, _hookedPlayer)) return;
            _hookedPlayer = player;
            player.MediaFailed += (playerSender, args) =>
            {
                Log.Info($"[preview] MediaFailed：{args.ErrorMessage}（{args.Error}）→ 尝试 ffmpeg 预览代理");
                // MediaFailed 在后台线程触发，ViewModel 的属性会触发 x:Bind 更新 → 必须切回 UI 线程
                DispatcherQueue.TryEnqueue(() => _ = ViewModel.SwitchToProxyAsync());
            };
        }
        catch (Exception ex)
        {
            Log.Warn("挂接视频播放失败事件失败", ex);
        }
    }

    private void OpenExternal_Click(object sender, RoutedEventArgs e) => ViewModel.OpenInExternalPlayer();

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PreviewViewModel.VideoSource):
                HookMediaPlayer();
                break;
            case nameof(PreviewViewModel.RotationDegrees):
            case nameof(PreviewViewModel.FlipHorizontal):
            case nameof(PreviewViewModel.FlipVertical):
                ApplyImageTransform();
                break;
            case nameof(PreviewViewModel.Image):
                AudioGlyph.Visibility = ViewModel.Image is null ? Visibility.Visible : Visibility.Collapsed;
                ResetZoom();
                // BitmapImage 是延迟解码的：内容布局完成前 ChangeView 会被忽略，
                // 等 ImageOpened / 一小段布局时间后再适配一次。
                if (ViewModel.Image is Microsoft.UI.Xaml.Media.Imaging.BitmapImage bmp)
                {
                    bmp.ImageOpened += OnPreviewImageOpened;
                }
                DispatcherQueue.TryEnqueue(async () =>
                {
                    await Task.Delay(200);
                    ResetZoom();
                });
                break;
            case nameof(PreviewViewModel.Current):
            case null:
            case "":
                ResetZoom();
                break;
        }
    }

    // ==================================================================================
    //  预览编辑工具条：缩放 / 旋转 / 翻转
    // ==================================================================================
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ApplyZoom(ZoomScroll.ZoomFactor / 1.25);
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ApplyZoom(ZoomScroll.ZoomFactor * 1.25);
    private void ZoomFit_Click(object sender, RoutedEventArgs e) => ApplyZoom(ComputeFitZoom());
    private void ZoomFill_Click(object sender, RoutedEventArgs e) => ApplyZoom(ComputeFillZoom());
    private void ZoomActual_Click(object sender, RoutedEventArgs e) => ApplyZoom(2.0);

    private void ApplyZoom(double factor)
    {
        try
        {
            var target = (float)Math.Clamp(factor, (double)ZoomScroll.MinZoomFactor, (double)ZoomScroll.MaxZoomFactor);
            ZoomScroll.ChangeView(null, null, target, true);
        }
        catch (Exception ex)
        {
            Log.Warn("缩放失败", ex);
        }
    }

    private async void RotateLeft_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.RotateAsync(-90);
        ApplyImageTransform();
        FitAfterRotation();
    }

    private async void RotateRight_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.RotateAsync(90);
        ApplyImageTransform();
        FitAfterRotation();
    }

    /// <summary>旋转 90°/270° 后，如果画面超出窗口就自动缩小到能看全。</summary>
    private void FitAfterRotation()
    {
        try
        {
            ZoomScroll.ChangeView(null, null, ComputeFitZoom(), true);
        }
        catch (Exception ex)
        {
            Log.Warn("旋转后自适应缩放失败", ex);
        }
    }

    private async void FlipH_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ToggleFlipHorizontalAsync();
        ApplyImageTransform();
    }

    private async void FlipV_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ToggleFlipVerticalAsync();
        ApplyImageTransform();
    }

    private async void ResetEdits_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ResetEditsAsync();
        ApplyImageTransform();
    }

    /// <summary>把 ViewModel 里的旋转 / 翻转同步到 Image 的渲染变换。</summary>
    private void ApplyImageTransform()
    {
        try
        {
            ImageRotate.Angle = ViewModel.RotationDegrees % 360;
            ImageScale.ScaleX = ViewModel.FlipHorizontal ? -1 : 1;
            ImageScale.ScaleY = ViewModel.FlipVertical ? -1 : 1;
        }
        catch (Exception ex)
        {
            Log.Warn("应用旋转/翻转变换失败", ex);
        }
    }

    // ==================================================================================
    //  缩放 / 平移
    // ==================================================================================
    private void ResetZoom()
    {
        _suppressZoomText = true;
        try
        {
            ZoomScroll.ChangeView(null, null, ComputeFillZoom(), true);
            ViewModel.ZoomText = "铺满";
        }
        catch
        {
            // 布局尚未完成时 ChangeView 可能抛，忽略。
        }
        finally
        {
            _suppressZoomText = false;
        }
    }

    private void OnPreviewImageOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.Media.Imaging.BitmapImage bmp)
            bmp.ImageOpened -= OnPreviewImageOpened;
        DispatcherQueue.TryEnqueue(ResetZoom);
    }

    /// <summary>按"当前旋转后的画面"算能完整显示的缩放比例（ScrollViewer 内容按图片原始像素布局）。</summary>
    /// <summary>铺满窗口（cover）：按长边放大到盖住视口，溢出的部分可以滚动查看。</summary>
    private float ComputeFillZoom()
    {
        try
        {
            if (ViewModel.Current is not { } asset || asset.Width is not > 0 || asset.Height is not > 0) return 1f;
            double vw = ZoomScroll.ActualWidth;
            double vh = ZoomScroll.ActualHeight;
            if (vw <= 0 || vh <= 0) return 1f;
            double w = asset.Width.Value;
            double h = asset.Height.Value;
            if (ViewModel.RotationDegrees % 180 == 90) (w, h) = (h, w);
            return (float)Math.Clamp(Math.Max(vw / w, vh / h), 0.1, 8);
        }
        catch { return 1f; }
    }

    private float ComputeFitZoom()
    {
        try
        {
            if (ViewModel.Current is not { } asset || asset.Width is not > 0 || asset.Height is not > 0) return 1f;
            double vw = ZoomScroll.ActualWidth;
            double vh = ZoomScroll.ActualHeight;
            if (vw <= 0 || vh <= 0) return 1f;

            double w = asset.Width.Value;
            double h = asset.Height.Value;
            if (ViewModel.RotationDegrees % 180 == 90) (w, h) = (h, w);

            var zoom = Math.Min(vw / w, vh / h);
            return (float)Math.Clamp(zoom, 0.1, 8);
        }
        catch
        {
            return 1f;
        }
    }

    private void ZoomScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_suppressZoomText) return;
        var zoom = ZoomScroll.ZoomFactor;
        var fit = ComputeFitZoom();
        ViewModel.ZoomText = Math.Abs(zoom - fit) < Math.Max(0.005, fit * 0.01)
            ? "适应"
            : $"{zoom * 100:0}%";
    }

    private void Overlay_WheelZoom(object sender, PointerRoutedEventArgs e)
    {
        if (!ViewModel.IsOpen || ViewModel.Image is null) return;
        var point = e.GetCurrentPoint(ZoomScroll);
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0) return;

        var factor = ZoomScroll.ZoomFactor;
        var target = (float)Math.Clamp(delta > 0 ? factor * 1.15 : factor / 1.15, 0.1, 8.0);
        if (Math.Abs(target - factor) < 0.0001) { e.Handled = true; return; }

        // 以鼠标位置为锚点缩放：先算出指针处的相对位置，缩放后再把偏移补回去。
        var pos = point.Position;
        var extentW = ZoomScroll.ExtentWidth;
        var extentH = ZoomScroll.ExtentHeight;
        var relX = extentW > 0 ? (ZoomScroll.HorizontalOffset + pos.X) / extentW : 0.5;
        var relY = extentH > 0 ? (ZoomScroll.VerticalOffset + pos.Y) / extentH : 0.5;

        ZoomScroll.ChangeView(null, null, target, true);
        ZoomScroll.UpdateLayout();
        var newExtentW = ZoomScroll.ExtentWidth;
        var newExtentH = ZoomScroll.ExtentHeight;
        ZoomScroll.ChangeView(
            relX * newExtentW - pos.X,
            relY * newExtentH - pos.Y,
            null,
            true);

        ViewModel.ZoomText = $"{target * 100:0}%";
        e.Handled = true;
    }

    private void ZoomScroll_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(ZoomScroll);
        if (!point.Properties.IsLeftButtonPressed) return;
        _dragging = true;
        _dragStartPoint = point.Position;
        _dragStartHorizontal = ZoomScroll.HorizontalOffset;
        _dragStartVertical = ZoomScroll.VerticalOffset;
        ZoomScroll.CapturePointer(e.Pointer);
    }

    private void ZoomScroll_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var pos = e.GetCurrentPoint(ZoomScroll).Position;
        var dx = pos.X - _dragStartPoint.X;
        var dy = pos.Y - _dragStartPoint.Y;
        if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5) return;
        ZoomScroll.ChangeView(_dragStartHorizontal - dx, _dragStartVertical - dy, null, true);
    }

    private void ZoomScroll_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ZoomScroll.ReleasePointerCapture(e.Pointer);
    }

    private void ZoomScroll_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var asset = ViewModel.Current;
        if (asset is null) return;

        if (ZoomScroll.ZoomFactor > 1.05)
        {
            ResetZoom();
            return;
        }

        // 适应 → 1:1：按"画面实际像素 / 当前显示像素"求缩放倍率。
        var viewportW = ZoomScroll.ViewportWidth;
        var viewportH = ZoomScroll.ViewportHeight;
        if (viewportW <= 0 || viewportH <= 0 || asset.Width is not > 0) return;

        double naturalW = asset.Width!.Value;
        double naturalH = asset.Height is > 0 ? asset.Height!.Value : naturalW;
        var ar = naturalW / naturalH;
        var drawnW = Math.Min(viewportW, viewportH * ar);
        if (drawnW <= 0) return;

        var target = (float)Math.Clamp(naturalW / drawnW, 0.1, 8.0);
        ZoomScroll.ChangeView(null, null, target, false);
        ViewModel.ZoomText = $"{target * 100:0}%";
        e.Handled = true;
    }

    private void ZoomReset_Click(object sender, RoutedEventArgs e) => ResetZoom();

    private void ZoomScroll_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // 点画布空白处（不是图片本身）关闭预览。
        if (e.OriginalSource is Image) return;
        Close();
    }

    private void Scrim_Tapped(object sender, TappedRoutedEventArgs e) => Close();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Previous_Click(object sender, RoutedEventArgs e) => ViewModel.Previous();

    private void Next_Click(object sender, RoutedEventArgs e) => ViewModel.Next();

    // ==================================================================================
    //  键盘
    // ==================================================================================
    private void Overlay_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                Close();
                e.Handled = true;
                break;
            case VirtualKey.Left:
                ViewModel.Previous();
                e.Handled = true;
                break;
            case VirtualKey.Right:
                ViewModel.Next();
                e.Handled = true;
                break;
            case VirtualKey.Space:
                TogglePlayback();
                e.Handled = true;
                break;
            // 预览编辑快捷键：R 顺转 / Shift+R 逆转 / F 水平翻转 / V 垂直翻转 / 0 适应 / 1 100%
            case VirtualKey.R:
                if (ViewModel.CanEdit)
                {
                    _ = ViewModel.RotateAsync(e.KeyStatus.IsMenuKeyDown || IsShiftDown() ? -90 : 90)
                        .ContinueWith(_ => DispatcherQueue.TryEnqueue(ApplyImageTransform));
                    e.Handled = true;
                }
                break;
            case VirtualKey.F:
                if (ViewModel.CanEdit)
                {
                    _ = ViewModel.ToggleFlipHorizontalAsync()
                        .ContinueWith(_ => DispatcherQueue.TryEnqueue(ApplyImageTransform));
                    e.Handled = true;
                }
                break;
            case VirtualKey.V:
                if (ViewModel.CanEdit)
                {
                    _ = ViewModel.ToggleFlipVerticalAsync()
                        .ContinueWith(_ => DispatcherQueue.TryEnqueue(ApplyImageTransform));
                    e.Handled = true;
                }
                break;
            case VirtualKey.Number0:
                ApplyZoom(ComputeFitZoom());
                e.Handled = true;
                break;
            case VirtualKey.Number1:
                ApplyZoom(2.0);
                e.Handled = true;
                break;
            case VirtualKey.Add:
                ApplyZoom(ZoomScroll.ZoomFactor * 1.25);
                e.Handled = true;
                break;
            case VirtualKey.Subtract:
                ApplyZoom(ZoomScroll.ZoomFactor / 1.25);
                e.Handled = true;
                break;
        }
    }

    private static bool IsShiftDown()
    {
        try
        {
            var state = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
            return state.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        }
        catch
        {
            return false;
        }
    }

    private void TogglePlayback()
    {
        if (ViewModel.IsAudio)
        {
            ToggleAudio();
            return;
        }
        try
        {
            var player = VideoPlayer.MediaPlayer;
            if (player is null) return;
            if (player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing)
                player.Pause();
            else
                player.Play();
        }
        catch
        {
            // 未接入播放器时忽略。
        }
    }

    // ==================================================================================
    //  快速评分 / 色标 / 选用
    // ==================================================================================
    private async void PreviewStars_RatingChanged(object? sender, int rating)
    {
        var asset = ViewModel.Current;
        if (asset is null) return;
        await InspectorViewModel.Shared.ApplyQuickEditAsync(asset, a =>
        {
            a.Rating = Math.Clamp(rating, 0, 5);
            a.Provenance[ClassDimension.Rating] = FieldProvenance.Of(ClassSource.Manual);
        });
        ViewModel.RefreshCurrent();
    }

    private async void LabelRed_Click(object sender, RoutedEventArgs e) => await SetColorLabelAsync("red");
    private async void LabelYellow_Click(object sender, RoutedEventArgs e) => await SetColorLabelAsync("yellow");
    private async void LabelGreen_Click(object sender, RoutedEventArgs e) => await SetColorLabelAsync("green");
    private async void LabelBlue_Click(object sender, RoutedEventArgs e) => await SetColorLabelAsync("blue");
    private async void LabelNone_Click(object sender, RoutedEventArgs e) => await SetColorLabelAsync(null);

    private async Task SetColorLabelAsync(string? label)
    {
        var asset = ViewModel.Current;
        if (asset is null) return;
        await InspectorViewModel.Shared.ApplyQuickEditAsync(asset, a => a.ColorLabel = label);
        ViewModel.RefreshCurrent();
    }

    private async void Pick_Click(object sender, RoutedEventArgs e)
    {
        var asset = ViewModel.Current;
        if (asset is null) return;
        await InspectorViewModel.Shared.ApplyQuickEditAsync(asset, a => a.IsPick = a.IsPick == true ? null : true);
        ViewModel.RefreshCurrent();
    }

    private async void Reject_Click(object sender, RoutedEventArgs e)
    {
        var asset = ViewModel.Current;
        if (asset is null) return;
        await InspectorViewModel.Shared.ApplyQuickEditAsync(asset, a => a.IsPick = a.IsPick == false ? null : false);
        ViewModel.RefreshCurrent();
    }
}