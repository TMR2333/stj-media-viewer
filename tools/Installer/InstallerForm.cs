using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StjMediaViewer.Installer;

/// <summary>安装结果：UI 与静默安装共用。</summary>
internal sealed class InstallOutcome
{
    public bool Ok { get; init; }
    public bool NeedElevation { get; init; }
    public string Message { get; init; } = "";
    public string TargetDir { get; init; } = "";
}

/// <summary>
/// 安装器主窗口：三步向导（选择位置 → 安装中 → 完成）全部在同一窗口内完成。
/// 目标目录覆盖确认、需要管理员权限的确认、安装完成后的「立即启动」勾选都在窗口内，
/// 不再弹系统 MessageBox —— 整个安装流程只有这一个窗口（外加系统自身的 UAC 授权框）。
/// </summary>
internal sealed class InstallerForm : Form
{
    /// <summary>安装包自己的目录名：用户选了上级目录时，程序装进这个子目录，不污染所选目录。</summary>
    internal const string AppDirectoryName = "STJ Media Viewer";

    /// <summary>历史目录名（默认安装路径用的就是这个），当作"已经是自己的目录"处理，避免重复套娃。</summary>
    private static readonly string[] OwnDirectoryNames = { AppDirectoryName, "StjMediaViewer" };

    /// <summary>
    /// 把用户选择的目录规整成最终安装目录：
    /// - 选的是 `D:\Apps` → `D:\Apps\STJ Media Viewer`（先建自己的子目录）；
    /// - 选的已经是自己的目录（`...\STJ Media Viewer` / 默认的 `...\StjMediaViewer`）→ 原样返回；
    /// - 便携版不调用这个方法（便携版按用户给的确切目录解压）。
    /// </summary>
    internal static string NormalizeInstallDirectory(string selected)
    {
        var trimmed = (selected ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed)) return trimmed;

        var full = Path.GetFullPath(trimmed);
        var leaf = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        foreach (var own in OwnDirectoryNames)
        {
            if (string.Equals(leaf, own, StringComparison.OrdinalIgnoreCase))
                return full;
        }
        return Path.Combine(full, AppDirectoryName);
    }

    private enum Step { Configure, Working, Done }

    private enum BannerKind { Info, Warning, Error, Success }

    private const int CaptionHeight = 46;

    private readonly FluentTheme _theme;
    private readonly float _s;
    private readonly FluentField _pathField;
    private readonly FluentSwitch _desktopSwitch;
    private readonly FluentSwitch _launchSwitch;
    private readonly FluentButton _browseButton;
    private readonly FluentButton _installButton;
    private readonly FluentButton _cancelButton;
    private readonly FluentButton _closeButton;
    private readonly FluentButton _openFolderButton;

    private readonly bool _elevated;
    private string _finalHint = "";

    private Step _step = Step.Configure;
    private string _banner = "";
    private BannerKind _bannerKind = BannerKind.Info;
    private bool _overwriteConfirmed;
    private bool _elevateConfirmed;
    private double _progress;
    private double _marquee;
    private string _status = "";
    private string _installedDir = "";
    private readonly System.Windows.Forms.Timer _tick;

    /// <summary>真正执行安装（在后台线程跑，进度经 IProgress 回报）。由 Program 注入。</summary>
    public Func<string, bool, IProgress<(string Phase, double Fraction)>, Task<InstallOutcome>>? InstallAsyncHandler { get; set; }

    /// <summary>请求以管理员身份重新启动安装器；返回 false 表示用户取消了 UAC。</summary>
    public Func<string, bool, bool>? ElevateHandler { get; set; }

    /// <summary>完成后按勾选启动应用。</summary>
    public Action<string>? StartHandler { get; set; }

    /// <summary>提权后自动开始安装（不再需要用户点第二次）。</summary>
    public bool AutoStart { get; set; }

    public string SelectedDirectory => _pathField.Box.Text.Trim().Trim('"');

    public bool CreateDesktopShortcut => _desktopSwitch.Checked;

    public InstallerForm(string defaultDirectory, bool elevated = false, bool desktopShortcut = false)
    {
        _elevated = elevated;
        // 允许 STJ_INSTALLER_THEME=light|dark 覆盖，便于两种主题都验证
        var themeOverride = Environment.GetEnvironmentVariable("STJ_INSTALLER_THEME");
        _theme = new FluentTheme(themeOverride switch
        {
            "light" => false,
            "dark" => true,
            _ => FluentTheme.IsSystemDark(),
        });
        _s = DeviceDpi / 96f;

        Text = "STJ Media Viewer 安装程序";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        KeyPreview = true;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = _theme.Window;
        Font = UiFonts.Get(10f);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        // 高 DPI 下按物理像素放大窗口，否则 660x470 的逻辑布局会被裁掉下半部分
        ClientSize = new Size(S(660), S(470));

        _pathField = new FluentField(_theme) { Scale = _s };
        _pathField.Box.Text = defaultDirectory;
        _pathField.Box.TextChanged += (_, _) => UpdateFinalPathHint();

        _browseButton = new FluentButton(_theme)
        {
            Text = "浏览…",
            Kind = FluentButton.ButtonKind.Secondary,
            Backdrop = _theme.Surface,
            Scale = _s,
            Font = UiFonts.Get(10f),
        };
        _browseButton.Click += (_, _) => BrowseForFolder();

        _desktopSwitch = new FluentSwitch(_theme)
        {
            Label = "创建桌面快捷方式",
            Description = "只在当前用户桌面放一个图标，随时可以从「设置 → 应用」卸载",
            Scale = _s,
            Checked = desktopShortcut,
        };

        _launchSwitch = new FluentSwitch(_theme)
        {
            Label = "立即启动 STJ Media Viewer",
            Description = "装好后直接打开素材库；取消勾选就只完成安装",
            Scale = _s,
            Checked = true,
            Visible = false,
        };

        _installButton = new FluentButton(_theme)
        {
            Text = "安装",
            Kind = FluentButton.ButtonKind.Primary,
            Backdrop = _theme.Window,
            Scale = _s,
            Font = UiFonts.Get(10.5f),
        };
        _installButton.Click += (_, _) => _ = PrimaryActionAsync();

        _cancelButton = new FluentButton(_theme)
        {
            Text = "取消",
            Kind = FluentButton.ButtonKind.Secondary,
            Backdrop = _theme.Window,
            Scale = _s,
            Font = UiFonts.Get(10.5f),
        };
        _cancelButton.Click += (_, _) => RequestClose();

        _openFolderButton = new FluentButton(_theme)
        {
            Text = "打开文件夹",
            Kind = FluentButton.ButtonKind.Secondary,
            Backdrop = _theme.Window,
            Scale = _s,
            Font = UiFonts.Get(10.5f),
            Visible = false,
        };
        _openFolderButton.Click += (_, _) => OpenInstalledFolder();

        _closeButton = new FluentButton(_theme)
        {
            Text = "\uE8BB",
            Kind = FluentButton.ButtonKind.Caption,
            CaptionClose = true,
            Backdrop = _theme.Window,
            Scale = _s,
            Font = UiFonts.Glyphs(10f),
            TabStop = false,
        };
        _closeButton.Click += (_, _) => RequestClose();

        Controls.AddRange(new Control[]
        {
            _pathField, _browseButton, _desktopSwitch, _launchSwitch,
            _installButton, _cancelButton, _openFolderButton, _closeButton,
        });

        _tick = new System.Windows.Forms.Timer { Interval = 40 };
        _tick.Tick += (_, _) =>
        {
            if (_step != Step.Working) return;
            _marquee = (_marquee + 0.02) % 1.0;
            InvalidateProgress();
        };

        ApplyStep(Step.Configure);
        UpdateFinalPathHint();

        AcceptButton = null;
        CancelButton = null;
        _pathField.Box.SelectAll();
    }

    private int S(float logical) => (int)Math.Round(logical * _s);

    private int BottomButtonY => S(470) - S(45);

    private void LayoutControls()
    {
        _closeButton.SetBounds(S(660) - S(46), 0, S(46), S(CaptionHeight));
        _pathField.SetBounds(S(24) + S(18), S(180) + S(38), S(660) - S(48) - S(18) * 2 - S(96), S(36));
        _browseButton.SetBounds(_pathField.Right + S(8), _pathField.Top, S(88), S(36));
        _desktopSwitch.SetBounds(S(24), S(308), S(660) - S(48), S(52));
        _launchSwitch.SetBounds(S(24), S(236), S(660) - S(48), S(56));

        var y = BottomButtonY;
        _cancelButton.SetBounds(S(660) - S(24) - S(92), y, S(92), S(34));
        _installButton.SetBounds(S(660) - S(24) - S(92), y, S(92), S(34));
        _openFolderButton.SetBounds(S(24), y, S(120), S(34));

        switch (_step)
        {
            case Step.Configure:
                _cancelButton.SetBounds(_installButton.Left - S(10) - S(92), y, S(92), S(34));
                break;
            case Step.Done:
                // 完成页：左侧「打开文件夹」，右侧「完成」
                break;
        }
    }

    private void ApplyStep(Step step)
    {
        _step = step;
        var configuring = step == Step.Configure;
        _pathField.Visible = configuring;
        _browseButton.Visible = configuring;
        _desktopSwitch.Visible = configuring;
        _launchSwitch.Visible = step == Step.Done;
        _openFolderButton.Visible = step == Step.Done;
        _cancelButton.Visible = configuring;
        _installButton.Text = step == Step.Done ? "完成" : "安装";
        _installButton.Visible = step != Step.Working;
        _closeButton.Enabled = step != Step.Working;

        if (step == Step.Working) _tick.Start();
        else _tick.Stop();

        LayoutControls();
        Invalidate();
    }

    private void ShowBanner(string text, BannerKind kind)
    {
        _banner = text;
        _bannerKind = kind;
        Invalidate(new Rectangle(0, S(118), ClientSize.Width, S(56)));
    }

    private void ClearBanner()
    {
        _banner = "";
        _bannerKind = BannerKind.Info;
    }

    private void RequestClose()
    {
        if (_step == Step.Working) return;   // 安装中不允许中途关闭
        DialogResult = DialogResult.Cancel;
        Close();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowEffects.Apply(this, _theme.Dark);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var width = ClientSize.Width;
        var height = ClientSize.Height;

        // 背景：上浅下深的轻渐变，模仿 Mica 的柔和底
        using (var brush = new LinearGradientBrush(
                   new Rectangle(0, 0, width, height),
                   _theme.WindowTint, _theme.Window, LinearGradientMode.Vertical))
        {
            g.FillRectangle(brush, ClientRectangle);
        }

        DrawCaption(g, width);
        switch (_step)
        {
            case Step.Configure:
                DrawHero(g, width);
                DrawInfoBar(g, width);
                DrawPathCard(g, width);
                DrawHint(g, width);
                break;
            case Step.Working:
                DrawWorking(g, width);
                break;
            case Step.Done:
                DrawDone(g, width);
                break;
        }
        DrawFooterLine(g, width, height);
    }

    private void DrawCaption(Graphics g, int width)
    {
        // 品牌小方块：Accent 圆角底 + 白色首字母，比 exe 图标更干净
        var markRect = new RectangleF(S(24), S(13), S(22), S(22));
        Draw.FillRound(g, markRect, S(6), _theme.Accent);
        using (var markFont = UiFonts.Get(10f, FontStyle.Bold))
        {
            TextRenderer.DrawText(g, "S", markFont,
                Rectangle.Round(markRect), _theme.OnAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        using var titleFont = UiFonts.Get(9.5f);
        var titleRect = new Rectangle(S(54), 0, width - S(54) - S(60), S(CaptionHeight));
        TextRenderer.DrawText(g, "STJ Media Viewer 安装程序", titleFont, titleRect, _theme.TextSubtle,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    private void DrawHero(Graphics g, int width)
    {
        DrawHeroText(g, width, _elevated ? "安装 STJ Media Viewer（管理员）" : "安装 STJ Media Viewer",
            "素材管理与 AI 分类工作台 · 安装到当前用户目录，不需要管理员权限。");
    }

    private void DrawHeroText(Graphics g, int width, string title, string subtitle)
    {
        using var heroFont = UiFonts.Get(21f, FontStyle.Bold, display: true);
        var heroRect = new Rectangle(S(24), S(62), width - S(48), S(34));
        TextRenderer.DrawText(g, title, heroFont, heroRect, _theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        using var subFont = UiFonts.Get(10f);
        var subRect = new Rectangle(S(24), S(96), width - S(48), S(20));
        TextRenderer.DrawText(g, subtitle, subFont, subRect, _theme.TextSubtle,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    private void DrawInfoBar(Graphics g, int width)
    {
        var hasBanner = !string.IsNullOrEmpty(_banner);
        var kind = hasBanner ? _bannerKind : BannerKind.Info;

        var background = kind switch
        {
            BannerKind.Warning => _theme.WarningBackground,
            BannerKind.Error => _theme.ErrorBackground,
            BannerKind.Success => _theme.SuccessBackground,
            _ => _theme.InfoBackground,
        };
        var stroke = kind switch
        {
            BannerKind.Warning => _theme.Warning,
            BannerKind.Error => _theme.Error,
            BannerKind.Success => _theme.Success,
            _ => _theme.InfoStroke,
        };
        var glyph = kind switch
        {
            BannerKind.Warning => "\uE7BA",   // Warning
            BannerKind.Error => "\uEA39",    // ErrorBadge
            BannerKind.Success => "\uE930",  // Completed / check
            _ => "\uE946",                   // Info
        };
        var textColor = kind switch
        {
            BannerKind.Warning => _theme.WarningText,
            BannerKind.Error => _theme.ErrorText,
            BannerKind.Success => _theme.SuccessText,
            _ => _theme.InfoText,
        };

        var rect = new RectangleF(S(24), S(122), width - S(48), hasBanner ? S(56) : S(44));
        Draw.FillRoundStroke(g, rect, S(6), background, stroke);

        using var glyphFont = UiFonts.Glyphs(13f);
        var glyphRect = new Rectangle((int)rect.X + S(12), (int)rect.Y, S(22), (int)rect.Height);
        TextRenderer.DrawText(g, glyph, glyphFont, glyphRect,
            kind == BannerKind.Info ? (_elevated ? _theme.Success : _theme.Accent) : stroke,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        var text = hasBanner
            ? _banner
            : _elevated
                ? "当前以管理员身份运行：可安装到 Program Files 等受保护目录，快捷方式装给所有用户。"
                : "当前为普通权限：默认装到你的用户目录（不需要 UAC）。选到受保护目录时会在安装前请求管理员授权。";

        using var textFont = UiFonts.Get(9.5f);
        var textRect = new Rectangle((int)rect.X + S(40), (int)rect.Y,
            (int)rect.Width - S(52), (int)rect.Height);
        TextRenderer.DrawText(g, text, textFont, textRect, textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak |
            TextFormatFlags.NoPadding);
    }

    private void DrawPathCard(Graphics g, int width)
    {
        var rect = new RectangleF(S(24), S(180), width - S(48), S(118));
        Draw.FillRoundStroke(g, rect, S(8), _theme.Surface, _theme.Stroke);

        using var labelFont = UiFonts.Get(10f, FontStyle.Bold);
        var labelRect = new Rectangle(S(24) + S(18), S(180) + S(12), width - S(48) - S(36), S(20));
        TextRenderer.DrawText(g, "安装位置", labelFont, labelRect, _theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding);

        if (!string.IsNullOrEmpty(_finalHint))
        {
            var isOk = _finalHint.StartsWith("✓", StringComparison.Ordinal);
            using var hintFont = UiFonts.Get(9f);
            var hintRect = new Rectangle(S(24) + S(20), S(180) + S(84), width - S(48) - S(40), S(18));
            TextRenderer.DrawText(g, _finalHint, hintFont, hintRect,
                isOk ? _theme.Success : _theme.TextSubtle,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    private void DrawHint(Graphics g, int width)
    {
        using var hintFont = UiFonts.Get(9f);
        var rect = new Rectangle(S(26), S(368), width - S(52), S(40));
        TextRenderer.DrawText(g,
            "卸载：Windows 设置 → 应用 → 已安装的应用（或再次运行本安装程序 → /uninstall）。" +
            Environment.NewLine +
            "用户数据（索引库、缩略图缓存、设置）保存在 %LOCALAPPDATA%\\StjMediaViewer，卸载不会删除。",
            hintFont, rect, _theme.TextSubtle,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
    }

    private void DrawWorking(Graphics g, int width)
    {
        DrawHeroText(g, width, "正在安装 STJ Media Viewer", "正在释放程序文件，请稍候，不要关闭窗口。");

        var barRect = new RectangleF(S(24), S(170), width - S(48), S(6));
        Draw.FillRound(g, barRect, S(3), _theme.SurfaceAlt);

        if (_progress > 0.001)
        {
            var fill = new RectangleF(barRect.X, barRect.Y, (float)(barRect.Width * Math.Min(1.0, _progress)), barRect.Height);
            if (fill.Width > 1) Draw.FillRound(g, fill, S(3), _theme.Accent);
        }
        else
        {
            // 不确定进度：一条来回移动的高亮带，避免看起来卡住
            var bandW = barRect.Width * 0.28f;
            var x = barRect.X + (float)((barRect.Width + bandW) * _marquee) - bandW;
            var visibleX = Math.Max(barRect.X, x);
            var visibleW = Math.Min(barRect.Right, x + bandW) - visibleX;
            if (visibleW > 1)
                Draw.FillRound(g, new RectangleF(visibleX, barRect.Y, visibleW, barRect.Height), S(3), _theme.Accent);
        }

        using var statusFont = UiFonts.Get(10f);
        var statusRect = new Rectangle(S(24), S(192), width - S(160), S(24));
        TextRenderer.DrawText(g, string.IsNullOrEmpty(_status) ? "准备安装…" : _status, statusFont,
            statusRect, _theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        if (_progress > 0.001)
        {
            using var pctFont = UiFonts.Get(10f, FontStyle.Bold);
            var pctRect = new Rectangle(width - S(24) - S(120), S(192), S(120), S(24));
            TextRenderer.DrawText(g, $"{Math.Round(_progress * 100)}%", pctFont, pctRect,
                _theme.TextSubtle,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPadding);
        }

        using var destFont = UiFonts.Get(9f);
        var destRect = new Rectangle(S(24), S(226), width - S(48), S(40));
        TextRenderer.DrawText(g, "安装到：" + Environment.NewLine + _installedDir, destFont, destRect,
            _theme.TextSubtle,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
    }

    private void DrawDone(Graphics g, int width)
    {
        // 成功徽标：Accent 圆 + 对勾
        var badge = new RectangleF(S(24), S(66), S(40), S(40));
        Draw.FillRound(g, badge, S(20), _theme.Accent);
        using (var glyphFont = UiFonts.Glyphs(17f))
        {
            TextRenderer.DrawText(g, "\uE73E", glyphFont, Rectangle.Round(badge), _theme.OnAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        using var heroFont = UiFonts.Get(21f, FontStyle.Bold, display: true);
        var heroRect = new Rectangle(S(76), S(66), width - S(100), S(40));
        TextRenderer.DrawText(g, "安装完成", heroFont, heroRect, _theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding);

        using var subFont = UiFonts.Get(10f);
        var subRect = new Rectangle(S(24), S(116), width - S(48), S(20));
        TextRenderer.DrawText(g, "已安装到下面的位置，快捷方式已就绪。", subFont, subRect, _theme.TextSubtle,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        var card = new RectangleF(S(24), S(146), width - S(48), S(62));
        Draw.FillRoundStroke(g, card, S(8), _theme.Surface, _theme.Stroke);
        using var pathFont = UiFonts.Get(9.5f);
        TextRenderer.DrawText(g, _installedDir, pathFont,
            new Rectangle((int)card.X + S(16), (int)card.Y, (int)card.Width - S(32), (int)card.Height),
            _theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak |
            TextFormatFlags.NoPadding);

        using var noteFont = UiFonts.Get(9f);
        var noteRect = new Rectangle(S(26), S(300), width - S(52), S(56));
        TextRenderer.DrawText(g,
            "首次启动会建立素材索引，可以在「设置 → 素材库」里添加文件夹。" + Environment.NewLine +
            "用户数据保存在 %LOCALAPPDATA%\\StjMediaViewer，卸载不会删除。",
            noteFont, noteRect, _theme.TextSubtle,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
    }

    private void DrawFooterLine(Graphics g, int width, int height)
    {
        var y = height - S(56);
        using var pen = new Pen(_theme.Stroke);
        g.DrawLine(pen, S(0), y, width, y);
    }

    private void InvalidateProgress()
    {
        Invalidate(new Rectangle(S(20), S(160), ClientSize.Width - S(40), S(40)));
    }

    /// <summary>把「所选目录 → 实际安装目录」实时显示出来，避免用户以为文件会直接堆在选择的那层。</summary>
    private void UpdateFinalPathHint()
    {
        var selected = SelectedDirectory;
        if (string.IsNullOrWhiteSpace(selected))
        {
            _finalHint = "";
            Invalidate();
            return;
        }

        try
        {
            var final = NormalizeInstallDirectory(selected);
            _finalHint = string.Equals(final, Path.GetFullPath(selected), StringComparison.OrdinalIgnoreCase)
                ? "✓ 直接装进这个目录"
                : $"✓ 会先创建自己的子目录：{final}";
        }
        catch
        {
            _finalHint = "";
        }
        Invalidate(new Rectangle(S(24), S(180) + S(84), ClientSize.Width - S(48), S(24)));
    }

    // =====================================================================
    //  主流程：安装确认 / 提权确认 / 完成页都在窗口内
    // =====================================================================

    private async Task PrimaryActionAsync()
    {
        switch (_step)
        {
            case Step.Done:
                Finish();
                return;
            case Step.Working:
                return;
            default:
                await StartInstallAsync();
                return;
        }
    }

    private async Task StartInstallAsync()
    {
        var dir = SelectedDirectory;
        if (string.IsNullOrWhiteSpace(dir))
        {
            ShowBanner("请先选择安装位置。", BannerKind.Error);
            return;
        }

        string full;
        try
        {
            // 兜底：用户手输的目录也要补上自己的子目录（`D:\Apps` → `D:\Apps\STJ Media Viewer`）
            full = NormalizeInstallDirectory(dir);
        }
        catch (Exception ex)
        {
            ShowBanner("安装路径无效：" + ex.Message, BannerKind.Error);
            return;
        }

        if (full.Length > 180)
        {
            ShowBanner("路径太长，请换一个短一点的目录。", BannerKind.Error);
            return;
        }
        if (full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                StringComparison.OrdinalIgnoreCase))
        {
            ShowBanner("不要把程序装进 Windows 目录，请换一个位置。", BannerKind.Error);
            return;
        }

        _pathField.Box.Text = full;

        // 提权确认（在窗口内点一次「以管理员身份安装」，随后只剩系统 UAC 授权框）
        if (_elevateConfirmed)
        {
            _elevateConfirmed = false;
            var started = ElevateHandler?.Invoke(full, _desktopSwitch.Checked) ?? false;
            if (!started)
            {
                _installButton.Text = "安装";
                ShowBanner("已取消管理员授权，安装没有进行。可以换一个不需要管理员权限的目录。",
                    BannerKind.Warning);
                return;
            }
            // 提权后的安装器会自己完成安装，本窗口退出即可
            DialogResult = DialogResult.Cancel;
            Close();
            return;
        }

        // 覆盖确认：同一次会话里点第二次才真的覆盖
        if (!_overwriteConfirmed && Directory.Exists(full) &&
            Directory.EnumerateFileSystemEntries(full).Any())
        {
            _overwriteConfirmed = true;
            _installButton.Text = "覆盖并安装";
            ShowBanner($"目标目录已有文件，继续会覆盖其中的同名文件：{full}", BannerKind.Warning);
            return;
        }

        if (InstallAsyncHandler is null)
        {
            ShowBanner("安装器初始化失败，请重新运行安装包。", BannerKind.Error);
            return;
        }

        _installedDir = full;
        _status = "准备安装…";
        _progress = 0;
        ClearBanner();
        ApplyStep(Step.Working);

        var progress = new Progress<(string Phase, double Fraction)>(p =>
        {
            _status = p.Phase;
            if (p.Fraction > _progress) _progress = Math.Min(1.0, p.Fraction);
            InvalidateProgress();
            Invalidate(new Rectangle(S(24), S(186), ClientSize.Width - S(48), S(36)));
        });

        InstallOutcome outcome;
        try
        {
            outcome = await InstallAsyncHandler(full, _desktopSwitch.Checked, progress);
        }
        catch (Exception ex)
        {
            outcome = new InstallOutcome { Ok = false, Message = ex.Message };
        }

        if (outcome.Ok)
        {
            _installedDir = string.IsNullOrEmpty(outcome.TargetDir) ? full : outcome.TargetDir;
            _progress = 1;
            ApplyStep(Step.Done);
            return;
        }

        ApplyStep(Step.Configure);
        if (outcome.NeedElevation)
        {
            _elevateConfirmed = true;
            _installButton.Text = "以管理员身份安装";
            ShowBanner("这个目录需要管理员权限才能写入。点「以管理员身份安装」继续（会弹出 UAC 授权框）。",
                BannerKind.Warning);
        }
        else
        {
            ShowBanner(string.IsNullOrEmpty(outcome.Message) ? "安装失败，请重试或换一个目录。" : outcome.Message,
                BannerKind.Error);
        }
    }

    private void Finish()
    {
        if (_launchSwitch.Checked)
        {
            try { StartHandler?.Invoke(_installedDir); }
            catch (Exception ex) { Trace.WriteLine("start failed: " + ex); }
        }
        DialogResult = DialogResult.OK;
        Close();
    }

    private void OpenInstalledFolder()
    {
        try
        {
            if (!string.IsNullOrEmpty(_installedDir) && Directory.Exists(_installedDir))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_installedDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Trace.WriteLine("open folder failed: " + ex);
        }
    }

    private bool _browsingFolder;
    private long _folderDialogClosedTick;

    private void BrowseForFolder()
    {
        // 防止同一次点击/双击的重复 MouseUp 或弹窗关闭后的余波再次触发，导致连续弹出两次目录选择。
        if (_browsingFolder) return;
        if (Environment.TickCount64 - _folderDialogClosedTick < 600) return;
        _browsingFolder = true;
        try
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "选择安装位置（程序会装进这个目录下的「STJ Media Viewer」子目录）",
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(SelectedDirectory)
                    ? SelectedDirectory
                    : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                ShowNewFolderButton = true,
            };

            if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
            {
                // 选的是"上级目录"：自动补上自己的目录名，不把文件直接堆在用户选的目录里
                _pathField.Box.Text = NormalizeInstallDirectory(dialog.SelectedPath);
            }
        }
        finally
        {
            _folderDialogClosedTick = Environment.TickCount64;
            _browsingFolder = false;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            _ = PrimaryActionAsync();
            return;
        }
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            RequestClose();
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _pathField.Box.SelectAll();
        _pathField.Box.Focus();
        CaptureIfRequested();
        if (AutoStart)
        {
            // 提权后的窗口直接开始安装，安装确认已经在同一个窗口里给过了
            AutoStart = false;
            BeginInvoke(new Action(() => _ = StartInstallAsync()));
        }
    }

    /// <summary>调试用：设置 STJ_INSTALLER_CAPTURE=&lt;png&gt; 时把界面画到图上再退出，方便验证高 DPI 下的布局。</summary>
    private void CaptureIfRequested()
    {
        var path = Environment.GetEnvironmentVariable("STJ_INSTALLER_CAPTURE");
        if (string.IsNullOrWhiteSpace(path)) return;

        // 调试用：STJ_INSTALLER_CAPTURE_STEP=working|done 直接把窗口切到对应步骤再截图
        switch (Environment.GetEnvironmentVariable("STJ_INSTALLER_CAPTURE_STEP"))
        {
            case "working":
                _installedDir = SelectedDirectory;
                _status = "释放程序文件…";
                _progress = 0.42;
                ApplyStep(Step.Working);
                break;
            case "done":
                _installedDir = SelectedDirectory;
                ApplyStep(Step.Done);
                break;
        }

        try
        {
            using var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        catch (Exception ex)
        {
            Trace.WriteLine("capture failed: " + ex);
        }

        BeginInvoke(new Action(Close));
    }

    // 无边框窗口拖动：在标题栏区域按住左键即拖动（走系统的 HTCAPTION，移动跟手且支持多屏）
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.Y < S(CaptionHeight))
        {
            ReleaseCapture();
            SendMessage(Handle, WmNcLButtonDown, HtCaption, IntPtr.Zero);
            return;
        }
        base.OnMouseDown(e);
    }
}