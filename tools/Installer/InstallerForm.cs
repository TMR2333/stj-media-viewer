using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StjMediaViewer.Installer;

/// <summary>安装界面：WinUI 3 / Gallery 风格的选目录 + 是否创建桌面快捷方式。纯代码布局，不依赖 designer。</summary>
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

    private const int CaptionHeight = 46;

    private readonly FluentTheme _theme;
    private readonly float _s;
    private readonly FluentField _pathField;
    private readonly FluentSwitch _desktopSwitch;
    private readonly FluentButton _browseButton;
    private readonly FluentButton _installButton;
    private readonly FluentButton _cancelButton;
    private readonly FluentButton _closeButton;

    private readonly bool _elevated;
    private string _finalHint = "";

    public string SelectedDirectory => _pathField.Box.Text.Trim().Trim('"');

    public bool CreateDesktopShortcut => _desktopSwitch.Checked;

    public InstallerForm(string defaultDirectory, bool elevated = false)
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
            Checked = false,
        };

        _installButton = new FluentButton(_theme)
        {
            Text = "安装",
            Kind = FluentButton.ButtonKind.Primary,
            Backdrop = _theme.Window,
            Scale = _s,
            Font = UiFonts.Get(10.5f),
        };
        _installButton.Click += (_, _) => ConfirmAndClose();

        _cancelButton = new FluentButton(_theme)
        {
            Text = "取消",
            Kind = FluentButton.ButtonKind.Secondary,
            Backdrop = _theme.Window,
            Scale = _s,
            Font = UiFonts.Get(10.5f),
        };
        _cancelButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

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
        _closeButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        Controls.AddRange(new Control[]
        {
            _pathField, _browseButton, _desktopSwitch, _installButton, _cancelButton, _closeButton,
        });

        LayoutControls();
        UpdateFinalPathHint();

        AcceptButton = null;
        CancelButton = null;
        _pathField.Box.SelectAll();
    }

    private int S(float logical) => (int)Math.Round(logical * _s);

    private void LayoutControls()
    {
        _closeButton.SetBounds(S(660) - S(46), 0, S(46), S(CaptionHeight));
        _pathField.SetBounds(S(24) + S(18), S(180) + S(38), S(660) - S(48) - S(18) * 2 - S(96), S(36));
        _browseButton.SetBounds(_pathField.Right + S(8), _pathField.Top, S(88), S(36));
        _desktopSwitch.SetBounds(S(24), S(308), S(660) - S(48), S(52));
        _cancelButton.SetBounds(S(660) - S(24) - S(92), S(470) - S(45), S(92), S(34));
        _installButton.SetBounds(_cancelButton.Left - S(10) - S(92), S(470) - S(45), S(92), S(34));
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
        DrawHero(g, width);
        DrawInfoBar(g, width);
        DrawPathCard(g, width);
        DrawHint(g, width);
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
        using var heroFont = UiFonts.Get(21f, FontStyle.Bold, display: true);
        var heroRect = new Rectangle(S(24), S(62), width - S(48), S(34));
        TextRenderer.DrawText(g, "安装 STJ Media Viewer", heroFont, heroRect, _theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        using var subFont = UiFonts.Get(10f);
        var subRect = new Rectangle(S(24), S(96), width - S(48), S(20));
        TextRenderer.DrawText(g, "素材管理与 AI 分类工作台 · 安装到当前用户目录，不需要管理员权限。",
            subFont, subRect, _theme.TextSubtle,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    private void DrawInfoBar(Graphics g, int width)
    {
        var rect = new RectangleF(S(24), S(122), width - S(48), S(44));
        Draw.FillRoundStroke(g, rect, S(6), _theme.InfoBackground, _theme.InfoStroke);

        using var glyphFont = UiFonts.Glyphs(13f);
        var glyphRect = new Rectangle((int)rect.X + S(12), (int)rect.Y, S(22), (int)rect.Height);
        TextRenderer.DrawText(g, "\uE946", glyphFont, glyphRect,
            _elevated ? _theme.Success : _theme.Accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        var text = _elevated
            ? "当前以管理员身份运行：可安装到 Program Files 等受保护目录，快捷方式装给所有用户。"
            : "当前为普通权限：默认装到你的用户目录（不需要 UAC）。选到受保护目录时会在安装前请求管理员授权。";

        using var textFont = UiFonts.Get(9.5f);
        var textRect = new Rectangle((int)rect.X + S(40), (int)rect.Y,
            (int)rect.Width - S(52), (int)rect.Height);
        TextRenderer.DrawText(g, text, textFont, textRect, _theme.InfoText,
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

    private void DrawFooterLine(Graphics g, int width, int height)
    {
        var y = height - S(56);
        using var pen = new Pen(_theme.Stroke);
        g.DrawLine(pen, S(0), y, width, y);
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            var path = Environment.ProcessPath ?? Application.ExecutablePath;
            return string.IsNullOrEmpty(path) ? null : Icon.ExtractAssociatedIcon(path);
        }
        catch
        {
            return null;
        }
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

    private void ConfirmAndClose()
    {
        var dir = SelectedDirectory;
        if (string.IsNullOrWhiteSpace(dir))
        {
            MessageBox.Show(this, "请先选择安装位置。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            // 兜底：用户手输的目录也要补上自己的子目录（`D:\Apps` → `D:\Apps\STJ Media Viewer`）
            var full = NormalizeInstallDirectory(dir);
            if (full.Length > 180)
            {
                MessageBox.Show(this, "路径太长，请换一个短一点的目录。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "不要把程序装进 Windows 目录。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _pathField.Box.Text = full;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void BrowseForFolder()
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

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            ConfirmAndClose();
            return;
        }
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            DialogResult = DialogResult.Cancel;
            Close();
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
    }

    /// <summary>调试用：设置 STJ_INSTALLER_CAPTURE=&lt;png&gt; 时把界面画到图上再退出，方便验证高 DPI 下的布局。</summary>
    private void CaptureIfRequested()
    {
        var path = Environment.GetEnvironmentVariable("STJ_INSTALLER_CAPTURE");
        if (string.IsNullOrWhiteSpace(path)) return;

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