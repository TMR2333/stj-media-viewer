using Windows.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using StjMediaViewer.Core.Models;
using StjMediaViewer.App.Views;
using StjMediaViewer.Core.Util;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StjMediaViewer.App.Services;

/// <summary>
/// 自定义字体：枚举系统已安装字体，把设置映射到各字号层级的字体 token，并触发界面重建。
/// 一个字体家族里通常带 Regular/SemiBold/Bold 等多个字重，样式里的 FontWeight 会自动选用对应字重。
/// </summary>
public sealed class FontService
{
    public const string DefaultBody = "Segoe UI Variable Text";
    public const string DefaultDisplay = "Segoe UI Variable Display";

    private static readonly (string Key, string Setting)[] RoleKeys =
    {
        ("AppDisplayFontFamily", "display"),
        ("AppFontTitleFamily", "title"),
        ("AppFontSubtitleFamily", "subtitle"),
        ("AppFontFamily", "body"),
        ("AppFontCaptionFamily", "caption"),
    };

    private List<string>? _installed;
    private ResourceDictionary? _tokenDictionary;

    /// <summary>当前正文字体家族（ShellPage 用它给整棵视觉树设置继承字体）。</summary>
    public string CurrentBodyFamily { get; private set; } = DefaultBody;

    /// <summary>字体设置变化后触发：ShellPage 用它把新字体套到整窗（含弹出层）。</summary>
    public event Action? Changed;

    /// <summary>系统里可用的字体家族（去重、排序；Win10 上 Segoe UI Variable 可能不存在）。</summary>
    public IReadOnlyList<string> InstalledFonts
    {
        get
        {
            if (_installed is not null) return _installed;
            var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            ReadFonts(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts", set);
            ReadFonts(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts", set);
            if (set.Count == 0)
            {
                set.Add(DefaultBody);
                set.Add(DefaultDisplay);
            }
            _installed = set.ToList();
            return _installed;
        }
    }

    private static void ReadFonts(RegistryKey root, string path, ISet<string> into)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            if (key is null) return;
            foreach (var name in key.GetValueNames())
            {
                var family = name;
                var paren = family.IndexOf('(');
                if (paren > 0) family = family[..paren].Trim();
                // 去掉 "Semibold"/"Bold"/"Italic" 等具体字重后缀，尽量归并到家族名
                foreach (var suffix in new[] { " Light", " Semilight", " Semibold", " SemiBold", " Bold", " Italic", " Regular", " Medium", " Black", " Thin" })
                {
                    if (family.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        family = family[..^suffix.Length].Trim();
                }
                if (!string.IsNullOrWhiteSpace(family)) into.Add(family);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("读取已安装字体失败", ex);
        }
    }

    /// <summary>读出设置对应的各层级字体。</summary>
    public (string Display, string Title, string Subtitle, string Body, string Caption) Resolve(FontSettings settings)
    {
        var body = string.IsNullOrWhiteSpace(settings.BodyFamily) ? DefaultBody : settings.BodyFamily!;
        var display = string.IsNullOrWhiteSpace(settings.DisplayFamily) ? DefaultDisplay : settings.DisplayFamily!;
        var title = string.IsNullOrWhiteSpace(settings.TitleFamily) ? DefaultDisplay : settings.TitleFamily!;
        var subtitle = string.IsNullOrWhiteSpace(settings.SubtitleFamily) ? DefaultBody : settings.SubtitleFamily!;
        var caption = string.IsNullOrWhiteSpace(settings.CaptionFamily) ? DefaultBody : settings.CaptionFamily!;

        if (!settings.PerRole)
        {
            var family = string.IsNullOrWhiteSpace(settings.Family) ? null : settings.Family;
            body = family ?? DefaultBody;
            display = family ?? DefaultDisplay;
            title = family ?? DefaultDisplay;
            subtitle = family ?? DefaultBody;
            caption = family ?? DefaultBody;
        }
        return (display, title, subtitle, body, caption);
    }

    /// <summary>把设置应用到当前皮肤词典，并按需重建视觉树。</summary>
    public void Apply(FontSettings settings, bool rebuild)
    {
        var (display, title, subtitle, body, caption) = Resolve(settings);
        CurrentBodyFamily = body;
        Log.Info($"字体解析 → display={display} / title={title} / body={body} / caption={caption}");
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AppDisplayFontFamily"] = display,
            ["AppFontTitleFamily"] = title,
            ["AppFontSubtitleFamily"] = subtitle,
            ["AppFontFamily"] = body,
            ["AppFontCaptionFamily"] = caption,
        };
        try
        {
            PublishFontTokens(map);
            ApplyImplicitStyles(body);
            // rebuild 会重建皮肤词典，把字体 token 覆盖回默认值；延迟再写一次确保生效
            if (rebuild)
            {
                var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                queue?.TryEnqueue(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(200);
                    try { PublishFontTokens(map); }
                    catch (Exception ex) { Log.Warn("重新应用字体 token 失败", ex); }
                });
            }
        }
        catch (Exception ex)
        {
            Log.Warn("应用自定义字体失败", ex);
        }

        // 立即刷一遍当前窗口，之后导航出来的页面由 ShellPage 继续套用
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warn("广播字体变更失败", ex);
        }
        try
        {
            var window = ShellPage.Current;
            if (window?.Content is DependencyObject content) ApplyToTree(content);
            // 启动阶段主题/皮肤还会刷新一次，把已改好的字体又打回默认值，
            // 所以分几次延迟复扫，等界面彻底稳定后收口。
            var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            foreach (var delay in new[] { 400, 1200, 2600 })
            {
                dq?.TryEnqueue(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(delay);
                    try
                    {
                        if (ShellPage.Current?.Content is DependencyObject c2) ApplyToTree(c2);
                        ApplyToOpenPopups();
                    }
                    catch (Exception ex) { Log.Warn("字体延迟复扫失败", ex); }
                });
            }
            ApplyToOpenPopups();
        }
        catch { }
    }

    /// <summary>把字体套到当前打开的弹出层（菜单 / 下拉 / 对话框 / 提示），弹出层不在 ShellPage 视觉树里。</summary>
    public void ApplyToOpenPopups()
    {
        try
        {
            var root = ShellPage.Current?.Content as FrameworkElement;
            var xamlRoot = root?.XamlRoot;
            if (xamlRoot is null) return;
            foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
            {
                if (popup.Child is DependencyObject child) ApplyToTree(child);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("给弹出层应用字体失败", ex);
        }
    }

    // ---------------- 全局生效：视觉树遍历 + 隐式样式 + 字重自适应 ----------------

    /// <summary>只覆盖"系统默认字体"，保留标题/显示字体（否则标题被压成正文、字重也变细）。</summary>
    private static bool ShouldOverrideFamily(FontFamily? family)
    {
        if (IsIconFamily(family)) return false;
        var name = family?.Source;
        if (string.IsNullOrWhiteSpace(name)) return true;
        return name.StartsWith("Segoe UI", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsIconFamily(FontFamily? family)
    {
        var name = family?.Source ?? "";
        return name.Contains("Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Segoe MDL2", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Cascadia", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Consolas", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] WeightStyleNames =
    {
        "Thin", "ExtraLight", "UltraLight", "Light", "SemiLight", "Regular", "Normal",
        "Medium", "DemiBold", "SemiBold", "Semibold", "Bold", "ExtraBold", "UltraBold", "Black", "Heavy",
    };

    private readonly Dictionary<string, HashSet<int>> _familyWeights = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>字体家族里实际存在的字重（从注册表里 "家族名 + 样式名" 的安装项推断）。</summary>
    private HashSet<int> WeightsOf(string family)
    {
        if (string.IsNullOrWhiteSpace(family)) return new HashSet<int> { 400, 700 };
        if (_familyWeights.TryGetValue(family, out var cached)) return cached;

        var found = new HashSet<int>();
        void Read(RegistryKey root)
        {
            try
            {
                using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
                if (key is null) return;
                foreach (var name in key.GetValueNames())
                {
                    if (!name.StartsWith(family, StringComparison.OrdinalIgnoreCase)) continue;
                    var rest = name[family.Length..].Trim();
                    foreach (var style in WeightStyleNames)
                    {
                        if (!rest.Contains(style, StringComparison.OrdinalIgnoreCase)) continue;
                        found.Add(style switch
                        {
                            "Thin" => 100,
                            "ExtraLight" or "UltraLight" => 200,
                            "Light" or "SemiLight" => 300,
                            "Medium" => 500,
                            "DemiBold" or "SemiBold" or "Semibold" => 600,
                            "Bold" => 700,
                            "ExtraBold" or "UltraBold" => 800,
                            "Black" or "Heavy" => 900,
                            _ => 400,
                        });
                    }
                }
            }
            catch { }
        }
        Read(Registry.LocalMachine);
        Read(Registry.CurrentUser);
        if (found.Count == 0) found.UnionWith(new[] { 400, 700 });
        _familyWeights[family] = found;
        return found;
    }

    /// <summary>把请求的字重映射到该字体实际拥有的最近字重。</summary>
    public ushort ResolveWeight(ushort requested)
    {
        var weights = WeightsOf(CurrentBodyFamily);
        if (weights.Contains(requested)) return requested;
        // 优先取"不小于请求值"的最近字重，避免标题被映射到更细的字重
        var heavier = weights.Where(w => w >= requested).OrderBy(w => w).FirstOrDefault();
        if (heavier != 0) return (ushort)heavier;
        return (ushort)weights.OrderByDescending(w => w).First();
    }

    /// <summary>给整棵视觉树套上当前字体：只改"没显式指定字体"的元素，图标字体保持不动。</summary>
    public void ApplyToTree(DependencyObject? root)
    {
        if (root is null) return;
        var visited = 0;
        var overridden = 0;
        try
        {
            Walk(root);
        }
        catch (Exception ex)
        {
            Log.Warn("全局字体遍历失败", ex);
        }

        void Walk(DependencyObject node)
        {
            if (node is FontIcon or SymbolIcon or MediaPlayerElement or WebView2 or Image) return;
            visited++;

            if (node is TextBlock text)
            {
                if (ShouldOverrideFamily(text.FontFamily))
                {
                    text.FontFamily = new FontFamily(CurrentBodyFamily);
                    overridden++;
                }
                if (text.FontWeight.Weight != 400)
                    text.FontWeight = new FontWeight { Weight = ResolveWeight(text.FontWeight.Weight) };
            }
            else if (node is Control control)
            {
                if (ShouldOverrideFamily(control.FontFamily))
                {
                    control.FontFamily = new FontFamily(CurrentBodyFamily);
                    overridden++;
                }
                if (control is ContentControl cc && cc.FontWeight.Weight != 400)
                    cc.FontWeight = new FontWeight { Weight = ResolveWeight(cc.FontWeight.Weight) };
            }

            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        if (overridden > 0) Log.Info($"字体遍历：访问 {visited} 个节点，改写 {overridden} 处字体");
    }

    /// <summary>
    /// 把字体 token 发布到运行时词典。
    /// 皮肤词典是 Source 装载的，根级写入必抛 0x800F1000，所以只能"末尾追加"一个自建词典：
    /// 合并词典按倒序查找，最后添加的词典优先级最高，且它带三套主题子词典，
    /// 能压过 Tokens.Base 主题词典里的默认值，页面里所有 {ThemeResource AppFontFamily} 才会解析到自定义字体。
    /// </summary>
    private void PublishFontTokens(IReadOnlyDictionary<string, string> map)
    {
        var app = Application.Current;
        if (app is null) return;
        try
        {
            var merged = app.Resources.MergedDictionaries;
            if (_tokenDictionary is null)
            {
                _tokenDictionary = new ResourceDictionary();
                foreach (var name in new[] { "Default", "Light", "Dark" })
                    _tokenDictionary.ThemeDictionaries[name] = new ResourceDictionary();
            }
            if (!merged.Contains(_tokenDictionary))
                merged.Add(_tokenDictionary);   // 切皮肤重建词典后补回末尾，保持最高优先级

            var values = new Dictionary<string, FontFamily>(StringComparer.Ordinal);
            foreach (var pair in map) values[pair.Key] = new FontFamily(pair.Value);
            // 控件内容字体：TextBox / ComboBox / NavigationViewItem 等内容区读这两个 token
            values["ControlContentThemeFontFamily"] = new FontFamily(CurrentBodyFamily);
            values["ContentControlThemeFontFamily"] = new FontFamily(CurrentBodyFamily);

            var written = 0;
            foreach (var themeValue in _tokenDictionary.ThemeDictionaries.Values)
            {
                if (themeValue is not ResourceDictionary themeDict) continue;
                foreach (var pair in values)
                {
                    try { themeDict[pair.Key] = pair.Value; written++; }
                    catch (Exception) { }
                }
            }
            // 兜底：直接条目（少数模板用普通查找而不是 ThemeResource）
            foreach (var pair in values)
            {
                try { app.Resources[pair.Key] = pair.Value; } catch (Exception) { }
            }
            Log.Info($"字体 token 发布 {written} 处（末尾词典 + 三套主题）");
        }
        catch (Exception ex)
        {
            Log.Warn("发布字体 token 失败", ex);
        }
    }

    /// <summary>注册 TextBlock 的隐式字体样式，覆盖没写 FontFamily 的裸 TextBlock。</summary>
    private void ApplyImplicitStyles(string body)
    {
        try
        {
            var app = Application.Current;
            if (app is null) return;
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new FontFamily(body)));
            app.Resources[typeof(TextBlock)] = style;

            // 其余常用控件也注册隐式字体：对话框/弹出层没有走视觉树遍历时同样生效
            foreach (var type in new[]
                     {
                         typeof(Button), typeof(ToggleButton), typeof(TextBox), typeof(PasswordBox),
                         typeof(ComboBox), typeof(CheckBox), typeof(RadioButton),
                     })
            {
                var controlStyle = new Style(type);
                controlStyle.Setters.Add(new Setter(Control.FontFamilyProperty, new FontFamily(body)));
                app.Resources[type] = controlStyle;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("注册隐式字体样式失败", ex);
        }
    }

    public void ApplySaved()
    {
        var settings = AppServices.Settings.Current.Font;
        if (settings is null) return;
        Apply(settings, rebuild: false);
    }
}
