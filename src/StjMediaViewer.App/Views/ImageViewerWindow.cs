using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using StjMediaViewer.App.Services;
using StjMediaViewer.Core.Util;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Windows.Graphics;
using Windows.System;

namespace StjMediaViewer.App.Views;

/// <summary>
/// 内置图片查看器：替代系统默认看图程序。
/// Fluent / WinUI 3 观感：Mica 标题区、中性深色画布、无多余装饰；
/// 解码走 WIC（BitmapImage），保留原始分辨率与内嵌 ICC，不缩放不调色，保证色彩准确。
/// </summary>
public sealed class ImageViewerWindow : Window
{
    /// <summary>可交给查看器的扩展名（WIC 已安装对应解码器即可打开）。</summary>
    public static readonly string[] SupportedExtensions =
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".apng", ".gif", ".bmp", ".dib", ".ico",
        ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif", ".jxr", ".hdp", ".wdp",
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".srf", ".sr2", ".raf", ".orf", ".rw2", ".pef", ".srw",
    };

    private static readonly string[] DirectoryScanExtensions = SupportedExtensions;

    private readonly Image _image = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
    };
    private readonly ScaleTransform _scale = new();
    private readonly RotateTransform _rotate = new();
    private readonly TranslateTransform _translate = new();
    private readonly TextBlock _title = new() { FontSize = 12, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _error = new()
    {
        FontSize = 14,
        Opacity = 0.85,
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private readonly Grid _canvas = new();
    private readonly Button _fitButton;
    private readonly Button _actualButton;

    private Border? _detailsPane;
    private readonly StackPanel _detailsContent = new() { Spacing = 6 };
    private bool _detailsOpen;
    private string? _currentPath;
    private List<string> _siblings = new();
    private int _index = -1;
    private double _zoom = 1;
    private bool _dragging;
    private Windows.Foundation.Point _dragStart;
    private double _dragX;
    private double _dragY;

    public ImageViewerWindow(string filePath)
    {
        Title = "STJ Media Viewer";
        ExtendsContentIntoTitleBar = true;
        _fitButton = MakeToolbarButton("适应", (_, _) => FitToWindow());
        _actualButton = MakeToolbarButton("100%", (_, _) => ActualSize());
        BuildChrome();
        LoadFolder(filePath);
        TryResize();
    }

    private void BuildChrome()
    {
        // 标题栏：左侧文件信息，中间留空拖动，右侧缩放按钮（系统关闭按钮由标题栏绘制）
        var titlePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        titlePanel.Children.Add(new FontIcon { Glyph = "\uE8B9", FontSize = 14, Opacity = 0.8 });
        titlePanel.Children.Add(_title);
        var titleGrid = new Grid();
        titleGrid.Children.Add(titlePanel);
        SetTitleBar(titleGrid);

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 150, 0) };
        toolbar.Children.Add(MakeIconButton("\uE7A7", (_, _) => Rotate(90), "旋转"));
        toolbar.Children.Add(MakeIconButton("\uE892", (_, _) => Navigate(-1), "上一张"));
        toolbar.Children.Add(MakeIconButton("\uE893", (_, _) => Navigate(1), "下一张"));
        toolbar.Children.Add(_fitButton);
        toolbar.Children.Add(_actualButton);

        var topRow = new Grid
        {
            Height = 44,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(ColorHelper.FromArgb(0xE6, 0x1C, 0x1C, 0x1E)),
        };
        topRow.Children.Add(titleGrid);
        topRow.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = toolbar,
        });

        var transform = new TransformGroup();
        transform.Children.Add(_scale);
        transform.Children.Add(_rotate);
        transform.Children.Add(_translate);
        _image.RenderTransform = transform;
        _canvas.Children.Add(_image);
        _canvas.Children.Add(_error);
        _canvas.Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x14, 0x14, 0x16));
        _canvas.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
        _canvas.PointerWheelChanged += OnWheel;
        _canvas.PointerPressed += OnPointerPressed;
        _canvas.PointerMoved += OnPointerMoved;
        _canvas.PointerReleased += OnPointerReleased;
        _canvas.DoubleTapped += (_, _) => { if (Math.Abs(_zoom - 1) < 0.001) ActualSize(); else FitToWindow(); };

        var statusBar = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(14, 6, 14, 6),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0xB3, 0x00, 0x00, 0x00)),
            Child = _status,
        };

        _detailsPane = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Width = 320,
            Margin = new Thickness(0, 44, 0, 0),
            Padding = new Thickness(14, 12, 14, 12),
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(ColorHelper.FromArgb(0xEE, 0x1C, 0x1C, 0x1E)),
            Child = new ScrollViewer { Content = _detailsContent },
        };

        var root = new Grid();
        root.Children.Add(_canvas);
        root.Children.Add(statusBar);
        root.Children.Add(_detailsPane);
        root.Children.Add(topRow);
        Content = root;

        // 顶部工具栏要盖在标题栏上，同时不挡拖动：把系统标题栏拖动区域留给标题区
        root.Loaded += (_, _) =>
        {
            _canvas.Focus(FocusState.Programmatic);
            FitToWindow();
        };
    }

    private static Button MakeIconButton(string glyph, RoutedEventHandler click, string tooltip)
    {
        var button = new Button
        {
            Content = new FontIcon
            {
                Glyph = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 14,
            },
            Height = 30,
            MinWidth = 38,
            Padding = new Thickness(6, 2, 6, 2),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Foreground = new SolidColorBrush(Colors.White),
        };
        button.Click += click;
        ToolTipService.SetToolTip(button, tooltip);
        return button;
    }

    private static Button MakeToolbarButton(string text, RoutedEventHandler click, string? tooltip = null)
    {
        var button = new Button
        {
            Content = text,
            FontSize = 13,
            Height = 30,
            MinWidth = 44,
            Padding = new Thickness(8, 2, 8, 2),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Foreground = new SolidColorBrush(Colors.White),
        };
        button.Click += click;
        if (tooltip is not null) ToolTipService.SetToolTip(button, tooltip);
        return button;
    }


    private void ToggleDetails()
    {
        _detailsOpen = !_detailsOpen;
        if (_detailsPane is null) return;
        _detailsPane.Visibility = _detailsOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_detailsOpen && _currentPath is { } path)
        {
            try
            {
                var info = new FileInfo(path);
                RefreshDetails(path, _image.Source is BitmapImage b ? b.PixelWidth : 0, _image.Source is BitmapImage b2 ? b2.PixelHeight : 0);
            }
            catch (Exception ex) { Log.Warn("读取详情失败", ex); }
        }
    }

    private void RefreshDetails(string path, int width, int height)
    {
        _detailsContent.Children.Clear();
        _detailsContent.Children.Add(new TextBlock
        {
            Text = "详细信息",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White),
            Margin = new Thickness(0, 0, 0, 6),
        });
        try
        {
            var info = new FileInfo(path);
            AddDetailRow("文件名", Path.GetFileName(path));
            AddDetailRow("路径", path);
            AddDetailRow("尺寸", width > 0 ? $"{width} × {height} px" : "—");
            AddDetailRow("格式", Path.GetExtension(path).TrimStart('.').ToUpperInvariant());
            AddDetailRow("大小", FormatBytes(info.Length));
            AddDetailRow("修改时间", info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
            AddDetailRow("索引", $"{_index + 1} / {_siblings.Count}");
        }
        catch (Exception ex)
        {
            AddDetailRow("读取失败", ex.Message);
        }
    }

    private void AddDetailRow(string label, string value)
    {
        var stack = new StackPanel { Spacing = 1, Margin = new Thickness(0, 0, 0, 6) };
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)),
        });
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Colors.White),
            TextWrapping = TextWrapping.Wrap,
        });
        _detailsContent.Children.Add(stack);
    }

    private async Task ImportCurrentAsync()
    {
        var path = _currentPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var libraries = await AppServices.Library.GetLibrariesAsync();
            if (libraries.Count == 0)
            {
                _status.Text = "还没有媒体库：请先在主程序里添加一个媒体库";
                return;
            }
            var root = libraries[0];
            if (path.StartsWith(root.Path, StringComparison.OrdinalIgnoreCase))
            {
                _status.Text = "这张图已经在媒体库中";
                return;
            }
            var target = Path.Combine(root.Path, Path.GetFileName(path));
            var n = 1;
            while (File.Exists(target))
            {
                target = Path.Combine(root.Path,
                    $"{Path.GetFileNameWithoutExtension(path)} ({n++}){Path.GetExtension(path)}");
            }
            _status.Text = "正在复制到媒体库…";
            File.Copy(path, target);
            _status.Text = "正在扫描导入…";
            await AppServices.Library.ScanLibraryAsync(root, AppServices.NewScanOptions());
            _status.Text = $"已导入到「{root.Name}」：{Path.GetFileName(target)}";
        }
        catch (Exception ex)
        {
            _status.Text = "导入失败：" + ex.Message;
            Log.Warn("[viewer] 导入失败", ex);
        }
    }

    private void TryResize()
    {
        AppWindow.Resize(new SizeInt32(1280, 860));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        if (area.Width < 1280 || area.Height < 860) AppWindow.Resize(new SizeInt32(1024, 720));
        AppWindow.Move(new PointInt32(
            area.X + Math.Max(0, (area.Width - 1280) / 2),
            area.Y + Math.Max(0, (area.Height - 860) / 2)));
    }

    private void LoadFolder(string filePath)
    {
        try
        {
            var full = Path.GetFullPath(filePath);
            var dir = Path.GetDirectoryName(full) ?? "";
            _siblings = Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir)
                    .Where(f => DirectoryScanExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase)
                    .ToList()
                : new List<string> { full };
            _index = _siblings.FindIndex(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase));
            if (_index < 0)
            {
                _siblings.Insert(0, full);
                _index = 0;
            }
            ShowCurrent();
        }
        catch (Exception ex)
        {
            Log.Warn("查看器读取目录失败", ex);
            ShowError("无法读取文件：" + ex.Message);
        }
    }

    private void ShowCurrent()
    {
        if (_index < 0 || _index >= _siblings.Count) return;
        var path = _siblings[_index];
        try
        {
            _error.Visibility = Visibility.Collapsed;
            _image.Visibility = Visibility.Visible;
            _zoom = 1;
            _scale.ScaleX = _scale.ScaleY = 1;
            _translate.X = _translate.Y = 0;
            _rotate.Angle = 0;

            var bitmap = new BitmapImage();
            bitmap.UriSource = new Uri(path);
            bitmap.ImageOpened += (_, _) =>
            {
                _title.Text = Path.GetFileName(path);
                _status.Text = $"{bitmap.PixelWidth} × {bitmap.PixelHeight} px · {Path.GetExtension(path).TrimStart('.').ToUpperInvariant()} · {FormatBytes(new FileInfo(path).Length)} · {_index + 1}/{_siblings.Count}";
                RefreshDetails(path, bitmap.PixelWidth, bitmap.PixelHeight);
                FitToWindow();
            };
            bitmap.ImageFailed += (_, e) =>
            {
                ShowError($"打不开这个格式：{Path.GetExtension(path)}\n{e.ErrorMessage}\n\nRAW/HEIC/AVIF 需要系统解码器（Microsoft Store 扩展）才能显示。");
            };
            _currentPath = path;
            _image.Source = bitmap;
            _title.Text = Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            ShowError("打不开：" + ex.Message);
        }
    }

    private void ShowError(string message)
    {
        _image.Visibility = Visibility.Collapsed;
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
        _status.Text = "无法显示";
    }

    private void Navigate(int delta)
    {
        if (_siblings.Count == 0) return;
        _index = (_index + delta + _siblings.Count) % _siblings.Count;
        ShowCurrent();
    }

    private void Rotate(double angle) => _rotate.Angle = (_rotate.Angle + angle) % 360;

    private void FitToWindow()
    {
        _zoom = 1;
        _scale.ScaleX = _scale.ScaleY = 1;
        _translate.X = _translate.Y = 0;
        _image.Stretch = Stretch.Uniform;
        _fitButton.Background = new SolidColorBrush(ColorHelper.FromArgb(0x44, 0xFF, 0xFF, 0xFF));
        _actualButton.Background = new SolidColorBrush(ColorHelper.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    }

    private void ActualSize()
    {
        if (_image.Source is not BitmapImage bitmap || _image.ActualWidth <= 0) return;
        _zoom = Math.Clamp(bitmap.PixelWidth / _image.ActualWidth, 0.05, 16);
        _scale.ScaleX = _scale.ScaleY = _zoom;
        _translate.X = _translate.Y = 0;
        _fitButton.Background = new SolidColorBrush(ColorHelper.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        _actualButton.Background = new SolidColorBrush(ColorHelper.FromArgb(0x44, 0xFF, 0xFF, 0xFF));
    }

    private void ZoomAt(double factor)
    {
        var next = Math.Clamp(_zoom * factor, 0.05, 16);
        if (Math.Abs(next - _zoom) < 0.0001) return;
        _zoom = next;
        _scale.ScaleX = _scale.ScaleY = _zoom;
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(_canvas).Properties.MouseWheelDelta;
        ZoomAt(delta > 0 ? 1.15 : 1 / 1.15);
        e.Handled = true;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_zoom <= 1.0001) return;
        _dragging = true;
        _dragStart = e.GetCurrentPoint(_canvas).Position;
        _dragX = _translate.X;
        _dragY = _translate.Y;
        _canvas.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var point = e.GetCurrentPoint(_canvas).Position;
        _translate.X = _dragX + (point.X - _dragStart.X);
        _translate.Y = _dragY + (point.Y - _dragStart.Y);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _canvas.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                Close();
                e.Handled = true;
                break;
            case VirtualKey.Left:
                Navigate(-1);
                e.Handled = true;
                break;
            case VirtualKey.Right:
                Navigate(1);
                e.Handled = true;
                break;
            case VirtualKey.Add:
            case (VirtualKey)187: // OEM +
                ZoomAt(1.15);
                e.Handled = true;
                break;
            case VirtualKey.Subtract:
            case (VirtualKey)189: // OEM -
                ZoomAt(1 / 1.15);
                e.Handled = true;
                break;
            case VirtualKey.Number0:
                FitToWindow();
                e.Handled = true;
                break;
            case VirtualKey.Number1:
                ActualSize();
                e.Handled = true;
                break;
        }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:F2} GB",
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:F1} MB",
        >= 1024 => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B",
    };
}