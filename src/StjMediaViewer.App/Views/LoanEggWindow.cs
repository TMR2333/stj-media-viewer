using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Util;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.FaceAnalysis;
using Windows.Media.MediaProperties;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 隐藏彩蛋：点击「关于」页版本号进入的“STJ 极速贷”恶搞流程。
/// 纯本地演示：不联网、不落盘、不产生任何真实借贷；最后一步（收款信息）必定失败。
/// 人脸核验使用 Windows 本地人脸检测器，并按要求检查本机是否已安装本地模型，
/// 未安装时直接报错并引导去设置里下载。
/// </summary>
public sealed class LoanEggWindow : Window
{
    private const int WindowWidth = 900;
    private const int WindowHeight = 680;
    private const string ModelFolder = "clip-vit-base-patch32";

    private readonly Grid _host = new() { Padding = new Thickness(28, 18, 28, 24) };
    private readonly TextBlock _stageText = new()
    {
        FontSize = 12,
        Opacity = 0.55,
        Text = "额度评估",
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly Image _preview = new() { Stretch = Stretch.UniformToFill };
    private SoftwareBitmapSource? _previewSource;
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private FfmpegCamera? _ffcam;
    private SoftwareBitmap? _latestFrame;
    private TaskCompletionSource<SoftwareBitmap?>? _frameRequest;
    private readonly System.Diagnostics.Stopwatch _previewClock = System.Diagnostics.Stopwatch.StartNew();
    private bool _closing;

    private readonly WebView2 _webView = new();
    private FaceDetector? _faceDetector;

    private int _amount = 8000;
    private readonly Border[] _amountChips = new Border[4];
    private static readonly int[] AmountOptions = { 3000, 8000, 20000, 50000 };

    public LoanEggWindow(string? startStep = null)
    {
        Title = "STJ 极速贷";
        BuildChrome();
        Closed += (_, _) => Cleanup();
        switch (startStep)
        {
            case "camera": ShowCameraStep(); break;
            case "liveness": ShowCameraStep(); ShowLivenessStep(); break;
            case "html": ShowSuccessStep(); break;
            case "pay": ShowPayoutStep(); break;
            case "form": ShowCollectionStep(); break;
            case "model": ShowFatal("未安装本地模型", "人脸核验需要本机的 AI 模型支持。\n\n请到「设置 → 画面搜索模型」下载并安装本地模型后重试。", "去下载本地模型", Close); break;
            default: ShowAmountStep(); break;
        }
    }

    // ───────────────────────── 窗口骨架 ─────────────────────────

    private void BuildChrome()
    {
        ExtendsContentIntoTitleBar = true;
        var root = new Grid
        {
            RequestedTheme = ElementTheme.Dark,
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 23, 24, 30)),
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(46) },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };

        // 标题栏：品牌 + 彩蛋标识（右侧让出系统按钮区）
        var bar = new Grid
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 31, 32, 40)),
            Padding = new Thickness(16, 0, 150, 0),
        };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new FontIcon { Glyph = "\uE8C7", FontSize = 15, Opacity = 0.85 });
        brand.Children.Add(new TextBlock { Text = "STJ 极速贷", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        brand.Children.Add(new TextBlock
        {
            Text = "秒批通道 · 极速放款",
            FontSize = 12,
            Opacity = 0.55,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
        });
        bar.Children.Add(brand);

        var egg = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 2, 8, 2),
            CornerRadius = new CornerRadius(999),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("AppCardStrokeBrush", ColorHelper.FromArgb(255, 60, 62, 74)),
            Background = Brush("AppSurfaceRaisedBrush", ColorHelper.FromArgb(255, 32, 34, 42)),
            Child = new TextBlock { Text = "彩蛋演示 · 无真实借贷", FontSize = 11, Opacity = 0.6 },
        };
        bar.Children.Add(egg);
        Grid.SetRow(bar, 0);
        root.Children.Add(bar);

        Grid.SetRow(_host, 1);
        root.Children.Add(_host);

        Content = root;
        SetTitleBar(bar);

        try
        {
            if (AppWindow.Presenter is OverlappedPresenter p) p.SetBorderAndTitleBar(false, false);
        }
        catch (Exception ex) { Log.Warn("彩蛋窗口边框设置失败", ex); }

        AppWindow.Resize(new SizeInt32(WindowWidth, WindowHeight));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var w = Math.Min(WindowWidth, area.Width - 40);
        var h = Math.Min(WindowHeight, area.Height - 40);
        AppWindow.Resize(new SizeInt32(w, h));
        AppWindow.Move(new PointInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2));
    }

    private static Brush Brush(string key, Windows.UI.Color fallback)
        => Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);

    private static Style? Style(string key)
        => Application.Current.Resources.TryGetValue(key, out var value) && value is Style style ? style : null;

    private void SetStage(string text) => _stageText.Text = text;

    private void Swap(UIElement content, string stage)
    {
        SetStage(stage);
        _host.Children.Clear();
        _host.Children.Add(content);
    }

    // ───────────────────────── 第 1 步：额度 ─────────────────────────

    private void ShowAmountStep()
    {
        StopCamera();
        var panel = new StackPanel { Spacing = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 720 };

        panel.Children.Add(new TextBlock
        {
            Text = "恭喜您，已获得 STJ 极速贷授信额度",
            FontSize = 15,
            Opacity = 0.7,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "¥ 200,000",
            FontSize = 52,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Brush("AccentTextFillColorPrimaryBrush", ColorHelper.FromArgb(255, 96, 165, 250)),
        });
        panel.Children.Add(new TextBlock
        {
            Text = "选择本次借款金额（演示彩蛋，不会产生任何真实借款）",
            FontSize = 13,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        for (var i = 0; i < AmountOptions.Length; i++)
        {
            var value = AmountOptions[i];
            var chip = new Border
            {
                Padding = new Thickness(18, 10, 18, 10),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                BorderBrush = Brush("AppCardStrokeBrush", ColorHelper.FromArgb(255, 60, 62, 74)),
                Background = Brush("AppSurfaceBrush", ColorHelper.FromArgb(255, 28, 30, 38)),
                Child = new TextBlock
                {
                    Text = $"¥{value:N0}",
                    FontSize = 15,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                },
            };
            var index = i;
            chip.Tapped += (_, _) => { _amount = value; HighlightChip(index); };
            _amountChips[i] = chip;
            row.Children.Add(chip);
        }
        panel.Children.Add(row);
        HighlightChip(1);

        var primary = PrimaryButton("立即申请", async (_, _) => await StartVerificationAsync());
        primary.HorizontalAlignment = HorizontalAlignment.Center;
        primary.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(primary);

        Swap(panel, "额度评估");
    }

    private void HighlightChip(int index)
    {
        for (var i = 0; i < _amountChips.Length; i++)
        {
            var chip = _amountChips[i];
            if (chip is null) continue;
            var on = i == index;
            chip.BorderBrush = on
                ? Brush("AccentFillColorDefaultBrush", ColorHelper.FromArgb(255, 96, 165, 250))
                : Brush("AppCardStrokeBrush", ColorHelper.FromArgb(255, 60, 62, 74));
            chip.Background = on
                ? Brush("AccentSubtleBrush", ColorHelper.FromArgb(255, 38, 54, 78))
                : Brush("AppSurfaceBrush", ColorHelper.FromArgb(255, 28, 30, 38));
        }
    }

    // ───────────────────────── 第 2 步：人像核验 ─────────────────────────

    /// <summary>本机是否已安装本地模型（人脸核验按需求强依赖它；纯本地运行，照片不出机器）。</summary>
    private static bool HasLocalModel()
    {
        try { return VisualSearchModelService.IsReady; }
        catch (Exception ex) { Log.Warn("彩蛋：检查本地模型失败", ex); return false; }
    }

    private async Task StartVerificationAsync()
    {
        if (!HasLocalModel())
        {
            ShowFatal(
                "未安装本地模型",
                "人脸核验需要本机的 AI 模型支持（模型完全在本地运行，不上传照片）。\n\n请到「设置 → 画面搜索模型」下载并安装本地模型后重试。",
                "去下载本地模型",
                () =>
                {
                    Close();
                    try { ShellPage.Current?.NavigateToView("settings"); }
                    catch (Exception ex) { Log.Warn("打开设置页失败", ex); }
                });
            return;
        }

        ShowCameraStep();
        await Task.Yield();
    }

    private void ShowCameraStep()
    {
        var grid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };

        var frame = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 10, 11, 15)),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("AppCardStrokeBrush", ColorHelper.FromArgb(255, 60, 62, 74)),
            MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Center,
            MinHeight = 320,
        };
        var layers = new Grid();
        layers.Children.Add(_preview);

        // 取景框
        var guide = new Border
        {
            Width = 240,
            Height = 300,
            CornerRadius = new CornerRadius(120),
            BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(Colors.White),
            Opacity = 0.45,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        layers.Children.Add(guide);
        frame.Child = layers;
        Grid.SetRow(frame, 0);
        grid.Children.Add(frame);

        var footer = new StackPanel { Spacing = 10, Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        var tip = new TextBlock
        {
            Text = "请正对摄像头，保持光线充足，不要遮挡面部",
            FontSize = 13,
            Opacity = 0.65,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        footer.Children.Add(tip);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        Button? verify = null;
        verify = PrimaryButton("开始核验", async (_, _) => await RunFaceCheckAsync(tip, verify!));
        buttons.Children.Add(verify);
        footer.Children.Add(buttons);
        Grid.SetRow(footer, 1);
        grid.Children.Add(footer);

        Swap(grid, "人像核验");
        _ = StartCameraAsync(tip);
    }

    private async Task StartCameraAsync(TextBlock tip)
    {
        await StopCameraAsync();

        try
        {
            var capture = new MediaCapture();
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            });

            var source = capture.FrameSources.Values.FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
                         ?? capture.FrameSources.Values.FirstOrDefault();
            if (source is null) throw new InvalidOperationException("没有可用的摄像头视频源");

            MediaFrameReader reader;
            try { reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8); }
            catch { reader = await capture.CreateFrameReaderAsync(source); }

            reader.FrameArrived += OnFrameArrived;
            await reader.StartAsync();

            _capture = capture;
            _reader = reader;
            _previewSource = new SoftwareBitmapSource();
            _preview.Source = _previewSource;
            tip.Text = "摄像头已就绪 · 请正对镜头，然后点击「开始核验」";
            Log.Info("彩蛋：摄像头已启动（Media Foundation）");
            return;
        }
        catch (Exception ex)
        {
            Log.Warn("彩蛋：Media Foundation 摄像头不可用，尝试 DirectShow", ex);
        }

        // Media Foundation 看不到只注册为 DirectShow 设备的虚拟摄像头（例如 OBS Virtual Camera），
        // 这里用 ffmpeg 的 dshow 后端兜底取帧。
        try
        {
            var ffmpeg = FfmpegCamera.ResolveFfmpeg();
            if (string.IsNullOrWhiteSpace(ffmpeg))
            {
                tip.Text = "没有检测到可用的摄像头";
                tip.Foreground = new SolidColorBrush(Colors.OrangeRed);
                Log.Warn("彩蛋：没有 Media Foundation 摄像头，也没有 ffmpeg");
                return;
            }

            var ffcam = new FfmpegCamera(ffmpeg);
            if (ffcam.Start(OnFfmpegFrame))
            {
                _ffcam = ffcam;
                _previewSource = new SoftwareBitmapSource();
                _preview.Source = _previewSource;
                tip.Text = $"摄像头已就绪（{ffcam.DeviceName}）· 请正对镜头，然后点击「开始核验」";
                Log.Info("彩蛋：摄像头已启动（ffmpeg/DirectShow · " + ffcam.DeviceName + "）");
                return;
            }

            var detail = ffcam.Error ?? "未知错误";
            ffcam.Dispose();
            tip.Text = "没有检测到可用的摄像头";
            tip.Foreground = new SolidColorBrush(Colors.OrangeRed);
            Log.Warn("彩蛋：ffmpeg 摄像头不可用 · " + detail);
        }
        catch (Exception ex)
        {
            Log.Warn("彩蛋：ffmpeg 摄像头启动失败", ex);
            tip.Text = "没有检测到可用的摄像头";
            tip.Foreground = new SolidColorBrush(Colors.OrangeRed);
        }
    }

    private async Task StopCameraAsync()
    {
        try
        {
            if (_reader is not null)
            {
                _reader.FrameArrived -= OnFrameArrived;
                await _reader.StopAsync();
                _reader.Dispose();
            }
        }
        catch (Exception ex) { Log.Warn("彩蛋：停止摄像头读取失败", ex); }
        _reader = null;
        try { _capture?.Dispose(); } catch { }
        _capture = null;
        try { _ffcam?.Dispose(); } catch { }
        _ffcam = null;
        var frame = Interlocked.Exchange(ref _latestFrame, null);
        frame?.Dispose();
    }

    private void StopCamera() => _ = StopCameraAsync();

    private void Cleanup()
    {
        _closing = true;
        var pending = Interlocked.Exchange(ref _frameRequest, null);
        pending?.TrySetResult(null);
        StopCamera();
    }

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (_closing) return;
        try
        {
            SoftwareBitmap? bitmap = null;
            using (var frame = sender.TryAcquireLatestFrame())
            {
                var source = frame?.VideoMediaFrame?.SoftwareBitmap;
                if (source is not null) bitmap = SoftwareBitmap.Copy(source);
            }
            if (bitmap is null) return;

            var previous = Interlocked.Exchange(ref _latestFrame, bitmap);
            previous?.Dispose();

            var request = Interlocked.Exchange(ref _frameRequest, null);
            request?.TrySetResult(SoftwareBitmap.Copy(bitmap));

            if (_previewClock.ElapsedMilliseconds < 80) return;
            _previewClock.Restart();
            var preview = SoftwareBitmap.Copy(bitmap);
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    if (_previewSource is not null) await _previewSource.SetBitmapAsync(preview);
                    else preview.Dispose();
                }
                catch { preview.Dispose(); }
            });
        }
        catch (Exception ex) { Log.Warn("彩蛋：处理摄像头帧失败", ex); }
    }

    private void OnFfmpegFrame(SoftwareBitmap frame)
    {
        if (_closing) return;
        try
        {
            var bitmap = SoftwareBitmap.Copy(frame);
            var previous = Interlocked.Exchange(ref _latestFrame, bitmap);
            previous?.Dispose();

            var request = Interlocked.Exchange(ref _frameRequest, null);
            request?.TrySetResult(SoftwareBitmap.Copy(bitmap));

            if (_previewClock.ElapsedMilliseconds < 80) return;
            _previewClock.Restart();
            var preview = SoftwareBitmap.Copy(bitmap);
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    if (_previewSource is not null) await _previewSource.SetBitmapAsync(preview);
                    else preview.Dispose();
                }
                catch { preview.Dispose(); }
            });
        }
        catch (Exception ex) { Log.Warn("彩蛋：处理 ffmpeg 帧失败", ex); }
    }

    private async Task<SoftwareBitmap?> CaptureFrameAsync(int timeoutMs = 2500)
    {
        var tcs = new TaskCompletionSource<SoftwareBitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _frameRequest, tcs);
        var finished = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        if (finished == tcs.Task) return tcs.Task.Result;

        Interlocked.Exchange(ref _frameRequest, null);
        var latest = Volatile.Read(ref _latestFrame);
        return latest is null ? null : SoftwareBitmap.Copy(latest);
    }

    private async Task<bool> DetectFaceAsync()
    {
        var frame = await CaptureFrameAsync();
        if (frame is null) return false;
        using (frame)
        {
            var detector = await EnsureFaceDetectorAsync();
            var formats = FaceDetector.GetSupportedBitmapPixelFormats();
            var target = formats.Contains(BitmapPixelFormat.Gray8) ? BitmapPixelFormat.Gray8 : formats[0];
            using var converted = SoftwareBitmap.Convert(frame, target);
            var faces = await detector.DetectFacesAsync(converted);
            Log.Info($"彩蛋：人脸检测 → {faces.Count} 张脸");
            return faces.Count > 0;
        }
    }

    private async Task<FaceDetector> EnsureFaceDetectorAsync()
    {
        if (_faceDetector is not null) return _faceDetector;
        _faceDetector = await FaceDetector.CreateAsync();
        return _faceDetector;
    }

    private async Task RunFaceCheckAsync(TextBlock tip, Button startButton)
    {
        startButton.IsEnabled = false;
        tip.Foreground = null;
        tip.Text = "正在截取画面并进行人脸核验…";
        try
        {
            var hasFace = await DetectFaceAsync();
            if (!hasFace)
            {
                tip.Text = "未检测到人脸：请正对摄像头、摘掉遮挡物后重试。";
                tip.Foreground = new SolidColorBrush(Colors.OrangeRed);
                startButton.IsEnabled = true;
                return;
            }
            ShowLivenessStep();
        }
        catch (Exception ex)
        {
            Log.Warn("彩蛋：人脸核验失败", ex);
            tip.Text = "核验失败：" + ex.Message;
            tip.Foreground = new SolidColorBrush(Colors.OrangeRed);
            startButton.IsEnabled = true;
        }
    }

    // ───────────────────────── 第 3 步：活体动作 ─────────────────────────

    private void ShowLivenessStep()
    {
        var panel = new StackPanel { Spacing = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        var frame = new Border
        {
            Width = 380,
            Height = 380,
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 10, 11, 15)),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("AppCardStrokeBrush", ColorHelper.FromArgb(255, 60, 62, 74)),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var layers = new Grid();
        var preview = new Image { Stretch = Stretch.UniformToFill };
        if (_previewSource is not null) preview.Source = _previewSource;
        layers.Children.Add(preview);
        var ring = new Border
        {
            Width = 250,
            Height = 250,
            CornerRadius = new CornerRadius(125),
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Colors.White),
            Opacity = 0.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        layers.Children.Add(ring);
        frame.Child = layers;
        panel.Children.Add(frame);

        var prompt = new TextBlock
        {
            Text = "请按提示完成动作",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        panel.Children.Add(prompt);

        var detail = new TextBlock
        {
            Text = "活体检测中…",
            FontSize = 13,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        panel.Children.Add(detail);

        var progress = new ProgressBar { Width = 320, IsIndeterminate = true, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(progress);

        Swap(panel, "活体检测");
        _ = RunLivenessAsync(prompt, detail, progress);
    }

    private async Task RunLivenessAsync(TextBlock prompt, TextBlock detail, ProgressBar progress)
    {
        var steps = new (string Prompt, string Hint)[]
        {
            ("请向右慢慢转头", "让面部侧向右侧，保持 1 秒"),
            ("请眨眨眼", "连续眨两下眼睛"),
            ("请张张嘴", "自然张开嘴巴，保持 1 秒"),
        };

        foreach (var step in steps)
        {
            if (_closing) return;
            prompt.Text = step.Prompt;
            detail.Text = step.Hint;
            progress.Value = 0;
            await Task.Delay(900);
            if (_closing) return;

            detail.Text = "检测中…";
            var ok = false;
            try { ok = await DetectFaceAsync(); } catch (Exception ex) { Log.Warn("彩蛋：活体检测取帧失败", ex); }
            if (!ok)
            {
                ShowFatal("活体检测中断", "面部离开了取景框，请保持正对摄像头并重新开始核验。", "重新核验", ShowCameraStep);
                return;
            }
            await Task.Delay(1400);
            if (_closing) return;
        }

        progress.IsIndeterminate = false;
        progress.Value = 100;
        detail.Text = "活体检测通过";
        await Task.Delay(650);
        if (_closing) return;
        ShowSuccessStep();
    }

    // ───────────────────────── 第 4 步：HTML 放款动画 ─────────────────────────

    private void ShowSuccessStep()
    {
        _ = StopCameraAsync();
        var grid = new Grid();
        grid.Children.Add(_webView);
        Swap(grid, "放款成功");
        _ = LoadSuccessPageAsync();
    }

    private async Task LoadSuccessPageAsync()
    {
        try
        {
            await _webView.EnsureCoreWebView2Async();
            var core = _webView.CoreWebView2;
            core.WebMessageReceived -= OnWebMessage;
            core.WebMessageReceived += OnWebMessage;
            // 禁止导航到外部：这个页面只用于本地动画
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("about:") && !e.Uri.StartsWith("data:")) e.Cancel = true;
            };
            var html = ReadSuccessHtml().Replace("{{AMOUNT}}", _amount.ToString("N0"));
            _webView.NavigateToString(html);
        }
        catch (Exception ex)
        {
            Log.Warn("彩蛋：放款动画加载失败", ex);
            ShowFatal("放款成功", $"¥{_amount:N0} 已放款。", "下一步", ShowPayoutStep);
        }
    }

    private void OnWebMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            var raw = args.TryGetWebMessageAsString();
            if (raw.Contains("next", StringComparison.Ordinal)) ShowPayoutStep();
        }
        catch (Exception ex) { Log.Warn("彩蛋：处理网页消息失败", ex); }
    }

    private static string ReadSuccessHtml()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Egg", "loan-success.html");
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        catch (Exception ex) { Log.Warn("彩蛋：读取放款动画 HTML 失败", ex); }

        return "<html><body style='background:#12131a;color:#f2f4f8;font-family:Segoe UI;display:flex;" +
               "align-items:center;justify-content:center;height:100vh;flex-direction:column'>" +
               "<h1>贷款审核通过，放款成功</h1><div style='font-size:46px;color:#3ddc97'>¥{{AMOUNT}}</div>" +
               "<button onclick=\"chrome.webview.postMessage(JSON.stringify({type:'next'}))\" " +
               "style='margin-top:24px;padding:10px 34px;border-radius:8px;background:#3ddc97;border:none;font-size:15px'>下一步</button></body></html>";
    }

    // ───────────────────────── 第 5 步：处理付款信息 ─────────────────────────

    private void ShowPayoutStep()
    {
        var panel = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
        panel.Children.Add(new TextBlock
        {
            Text = "正在处理付款信息",
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        var bar = new ProgressBar { Width = 360, IsIndeterminate = true, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(bar);
        var line = new TextBlock
        {
            Text = "风控校验中…",
            FontSize = 13,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        panel.Children.Add(line);
        Swap(panel, "付款处理");
        _ = RunPayoutAsync(line);
    }

    private async Task RunPayoutAsync(TextBlock line)
    {
        var steps = new[] { "风控校验中…", "资方匹配中…", "放款通道校验中…", "付款信息处理中…" };
        foreach (var step in steps)
        {
            if (_closing) return;
            line.Text = step;
            await Task.Delay(820);
        }
        if (_closing) return;
        ShowCollectionStep();
    }

    // ───────────────────────── 第 6 步：收款信息（必失败） ─────────────────────────

    private void ShowCollectionStep()
    {
        var panel = new StackPanel { Spacing = 12, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        panel.Children.Add(new TextBlock
        {
            Text = "请填写收款信息",
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"放款金额 ¥{_amount:N0} · 实名认证后 2 小时内到账",
            FontSize = 13,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        var form = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(88) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            RowSpacing = 10,
            ColumnSpacing = 10,
            Margin = new Thickness(0, 10, 0, 0),
        };
        for (var r = 0; r < 6; r++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var method = new ComboBox { ItemsSource = new[] { "银行卡", "支付宝", "微信零钱" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var holder = new TextBox { PlaceholderText = "收款人姓名" };
        var idCard = new TextBox { PlaceholderText = "身份证号" };
        var cardNumber = new TextBox { PlaceholderText = "银行卡号 / 收款账号" };
        var address = new TextBox { PlaceholderText = "开户地址（省 / 市 / 开户行）" };
        var phone = new TextBox { PlaceholderText = "银行预留手机号" };

        var fields = new (string Label, FrameworkElement Input)[]
        {
            ("收款方式", method),
            ("实名信息", holder),
            ("身份证号", idCard),
            ("收款账号", cardNumber),
            ("地址", address),
            ("手机号", phone),
        };
        for (var i = 0; i < fields.Length; i++)
        {
            var row = i;
            var label = new TextBlock
            {
                Text = fields[i].Label,
                FontSize = 13,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(label, row);
            Grid.SetColumn(label, 0);
            form.Children.Add(label);
            Grid.SetRow(fields[i].Input, row);
            Grid.SetColumn(fields[i].Input, 1);
            form.Children.Add(fields[i].Input);
        }
        panel.Children.Add(form);

        var error = new TextBlock
        {
            Text = string.Empty,
            FontSize = 13,
            Foreground = new SolidColorBrush(Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        panel.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        var submit = PrimaryButton("提交", (_, _) =>
        {
            // 无论填没填，这里都直接失败——彩蛋到这一步就结束了。
            var filled = !string.IsNullOrWhiteSpace(holder.Text)
                         && !string.IsNullOrWhiteSpace(idCard.Text)
                         && !string.IsNullOrWhiteSpace(cardNumber.Text);
            error.Text = filled
                ? "收款信息核验失败（错误码 E-8842）：该账户暂不支持放款，请联系客服。"
                : "请完整填写收款信息后再提交（彩蛋里这一步永远不会成功）。";
            Log.Info("彩蛋：收款信息提交被拒绝");
        });
        buttons.Children.Add(submit);

        var restart = GhostButton("重新开始", (_, _) => ShowAmountStep());
        buttons.Children.Add(restart);
        panel.Children.Add(buttons);

        Swap(panel, "收款信息");
    }

    // ───────────────────────── 报错面板 ─────────────────────────

    private void ShowFatal(string title, string message, string actionText, Action action)
    {
        var panel = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 560 };
        panel.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = 34, Foreground = new SolidColorBrush(Colors.OrangeRed), HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            LineHeight = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(PrimaryButton(actionText, (_, _) => action()));
        buttons.Children.Add(GhostButton("关闭", (_, _) => Close()));
        panel.Children.Add(buttons);

        Swap(panel, "提示");
    }

    // ───────────────────────── 控件工厂 ─────────────────────────

    private static Button PrimaryButton(string text, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 140,
            Height = 38,
            FontSize = 14,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Style = Style("AppPrimaryButtonStyle") ?? Style("AccentButtonStyle"),
        };
        button.Click += handler;
        return button;
    }

    private static Button GhostButton(string text, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = text,
            Height = 38,
            MinWidth = 100,
            FontSize = 14,
            Style = Style("AppSubtleButtonStyle"),
        };
        button.Click += handler;
        return button;
    }
}