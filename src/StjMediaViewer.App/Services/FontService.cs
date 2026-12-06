using Microsoft.Win32;
using StjMediaViewer.Core.Models;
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

    /// <summary>当前正文字体家族（ShellPage 用它给整棵视觉树设置继承字体）。</summary>
    public string CurrentBodyFamily { get; private set; } = DefaultBody;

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
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AppDisplayFontFamily"] = display,
            ["AppFontTitleFamily"] = title,
            ["AppFontSubtitleFamily"] = subtitle,
            ["AppFontFamily"] = body,
            ["AppFontCaptionFamily"] = caption,
            ["ControlContentThemeFontFamily"] = body,
            ["ContentControlThemeFontFamily"] = body,
        };
        try
        {
            AppServices.Design.ApplyFontFamilies(map, rebuild);
        }
        catch (Exception ex)
        {
            Log.Warn("应用自定义字体失败", ex);
        }
    }

    public void ApplySaved()
    {
        var settings = AppServices.Settings.Current.Font;
        if (settings is null) return;
        Apply(settings, rebuild: false);
    }
}
