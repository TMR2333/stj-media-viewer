using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StjMediaViewer.Installer;

/// <summary>WinUI 3 / Gallery 风格的颜色与字号定义（跟随系统明暗主题）。</summary>
internal sealed class FluentTheme
{
    public bool Dark { get; }

    public Color Window { get; }
    public Color WindowTint { get; }
    public Color Surface { get; }
    public Color SurfaceAlt { get; }
    public Color Stroke { get; }
    public Color StrokeStrong { get; }
    public Color Text { get; }
    public Color TextSubtle { get; }
    public Color Accent { get; }
    public Color AccentHover { get; }
    public Color AccentPressed { get; }
    public Color OnAccent { get; }
    public Color InfoBackground { get; }
    public Color InfoStroke { get; }
    public Color InfoText { get; }
    public Color Success { get; }
    public Color SuccessBackground { get; }
    public Color SuccessText { get; }
    public Color Warning { get; }
    public Color WarningBackground { get; }
    public Color WarningText { get; }
    public Color Error { get; }
    public Color ErrorBackground { get; }
    public Color ErrorText { get; }
    public Color Hover { get; }
    public Color Pressed { get; }

    public FluentTheme(bool dark)
    {
        Dark = dark;
        if (dark)
        {
            Window = Color.FromArgb(32, 32, 32);
            WindowTint = Color.FromArgb(41, 41, 43);
            Surface = Color.FromArgb(43, 43, 43);
            SurfaceAlt = Color.FromArgb(50, 50, 52);
            Stroke = Color.FromArgb(61, 61, 63);
            StrokeStrong = Color.FromArgb(90, 90, 94);
            Text = Color.FromArgb(252, 252, 252);
            TextSubtle = Color.FromArgb(178, 178, 184);
            Accent = Color.FromArgb(76, 194, 255);
            AccentHover = Color.FromArgb(110, 205, 255);
            AccentPressed = Color.FromArgb(56, 168, 226);
            OnAccent = Color.FromArgb(12, 12, 12);
            InfoBackground = Color.FromArgb(35, 51, 66);
            InfoStroke = Color.FromArgb(48, 72, 94);
            InfoText = Color.FromArgb(199, 224, 245);
            Success = Color.FromArgb(108, 203, 95);
            SuccessBackground = Color.FromArgb(35, 51, 38);
            SuccessText = Color.FromArgb(199, 245, 204);
            Warning = Color.FromArgb(252, 209, 108);
            WarningBackground = Color.FromArgb(66, 55, 32);
            WarningText = Color.FromArgb(255, 231, 183);
            Error = Color.FromArgb(255, 153, 164);
            ErrorBackground = Color.FromArgb(66, 38, 44);
            ErrorText = Color.FromArgb(255, 201, 207);
            Hover = Color.FromArgb(55, 55, 58);
            Pressed = Color.FromArgb(38, 38, 40);
        }
        else
        {
            Window = Color.FromArgb(243, 243, 243);
            WindowTint = Color.FromArgb(250, 250, 250);
            Surface = Color.FromArgb(255, 255, 255);
            SurfaceAlt = Color.FromArgb(249, 249, 249);
            Stroke = Color.FromArgb(229, 229, 229);
            StrokeStrong = Color.FromArgb(200, 200, 204);
            Text = Color.FromArgb(27, 27, 31);
            TextSubtle = Color.FromArgb(93, 93, 102);
            Accent = Color.FromArgb(0, 95, 184);
            AccentHover = Color.FromArgb(25, 111, 196);
            AccentPressed = Color.FromArgb(0, 76, 147);
            OnAccent = Color.White;
            InfoBackground = Color.FromArgb(240, 246, 255);
            InfoStroke = Color.FromArgb(199, 224, 255);
            InfoText = Color.FromArgb(22, 66, 120);
            Success = Color.FromArgb(16, 124, 16);
            SuccessBackground = Color.FromArgb(240, 250, 240);
            SuccessText = Color.FromArgb(14, 92, 14);
            Warning = Color.FromArgb(157, 93, 0);
            WarningBackground = Color.FromArgb(255, 248, 230);
            WarningText = Color.FromArgb(122, 63, 0);
            Error = Color.FromArgb(196, 43, 28);
            ErrorBackground = Color.FromArgb(255, 240, 238);
            ErrorText = Color.FromArgb(152, 25, 15);
            Hover = Color.FromArgb(245, 245, 245);
            Pressed = Color.FromArgb(235, 235, 235);
        }
    }

    /// <summary>读注册表判断系统是深色还是浅色（读不到时按浅色）。</summary>
    public static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch
        {
            // 忽略：受限环境读不到注册表就当浅色
        }
        return false;
    }
}

/// <summary>字体选择：优先 Segoe UI Variable，其次 Segoe UI，最后雅黑。</summary>
internal static class UiFonts
{
    private static readonly HashSet<string> Families = new(StringComparer.OrdinalIgnoreCase);

    static UiFonts()
    {
        try
        {
            foreach (var family in FontFamily.Families) Families.Add(family.Name);
        }
        catch
        {
            // 忽略：枚举失败时统一走通用字体
        }
    }

    public static Font Get(float size, FontStyle style = FontStyle.Regular, bool display = false)
    {
        var candidates = display
            ? new[] { "Segoe UI Variable Display", "Segoe UI", "Microsoft YaHei UI" }
            : new[] { "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI" };

        foreach (var name in candidates)
        {
            if (!Families.Contains(name)) continue;
            try
            {
                return new Font(name, size, style, GraphicsUnit.Point);
            }
            catch
            {
                // 字体被禁用时换下一个
            }
        }
        return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Point);
    }

    /// <summary>图标字体：Win11 的 Segoe Fluent Icons，其次 Win10 的 Segoe MDL2 Assets。</summary>
    public static Font Glyphs(float size)
    {
        foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            if (!Families.Contains(name)) continue;
            try
            {
                return new Font(name, size, FontStyle.Regular, GraphicsUnit.Point);
            }
            catch
            {
                // 换下一个
            }
        }
        return Get(size);
    }
}

/// <summary>圆角绘制小工具。</summary>
internal static class Draw
{
    public static GraphicsPath Round(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        var d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRound(Graphics g, RectangleF rect, float radius, Color color)
    {
        using var path = Round(rect, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    public static void StrokeRound(Graphics g, RectangleF rect, float radius, Color color, float width = 1f)
    {
        var r = RectangleF.Inflate(rect, -width / 2f, -width / 2f);
        using var path = Round(r, radius);
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
    }

    public static void FillRoundStroke(Graphics g, RectangleF rect, float radius, Color fill, Color stroke, float width = 1f)
    {
        var r = RectangleF.Inflate(rect, -width / 2f, -width / 2f);
        using var path = Round(r, radius);
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        using var pen = new Pen(stroke, width);
        g.DrawPath(pen, path);
    }
}

/// <summary>DWM：圆角窗口 + 深色标题栏（Win11 才能生效，旧系统自动忽略）。</summary>
internal static class WindowEffects
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(Form form, bool dark)
    {
        if (!form.IsHandleCreated) return;
        try
        {
            var corner = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(form.Handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            var flag = dark ? 1 : 0;
            DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkMode, ref flag, sizeof(int));
        }
        catch
        {
            // 旧系统没有这些属性：保持直角即可
        }
    }
}

/// <summary>Fluent 按钮：主按钮（强调色实心）/ 次要按钮（描边）/ 标题栏图标按钮。</summary>
internal sealed class FluentButton : Control
{
    public enum ButtonKind { Primary, Secondary, Caption }

    private bool _hover;
    private bool _pressed;

    public ButtonKind Kind { get; set; } = ButtonKind.Secondary;
    public FluentTheme Theme { get; set; }
    public Color Backdrop { get; set; } = Color.Transparent;
    public bool CaptionClose { get; set; }
    public new float Scale { get; set; } = 1f;

    public FluentButton(FluentTheme theme)
    {
        Theme = theme;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        TabStop = true;
        Cursor = Cursors.Hand;
        Font = UiFonts.Get(10f);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _pressed = true;
            Focus();
            Invalidate();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _pressed = false;
            Invalidate();
            if (ClientRectangle.Contains(e.Location)) OnClick(EventArgs.Empty);
        }
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        var radius = Kind == ButtonKind.Caption ? 4f * Scale : 5f * Scale;

        if (Backdrop.A > 0)
        {
            using var backdrop = new SolidBrush(Backdrop);
            g.FillRectangle(backdrop, ClientRectangle);
        }

        Color bg, fg;
        Color? stroke = null;

        if (Kind == ButtonKind.Caption)
        {
            bg = _hover ? (CaptionClose ? Color.FromArgb(196, 43, 28) : Theme.Hover) : Color.Transparent;
            fg = _hover && CaptionClose ? Color.White : Theme.Text;
        }
        else if (Kind == ButtonKind.Primary)
        {
            bg = !Enabled ? Theme.SurfaceAlt : _pressed ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.Accent;
            fg = !Enabled ? Theme.TextSubtle : Theme.OnAccent;
        }
        else
        {
            bg = !Enabled ? Theme.SurfaceAlt : _pressed ? Theme.Pressed : _hover ? Theme.Hover : Theme.Surface;
            fg = !Enabled ? Theme.TextSubtle : Theme.Text;
            stroke = _hover ? Theme.StrokeStrong : Theme.Stroke;
        }

        if (bg.A > 0) Draw.FillRound(g, bounds, radius, bg);
        if (stroke is { } s) Draw.StrokeRound(g, bounds, radius, s);

        if (Focused && Kind != ButtonKind.Caption)
            Draw.StrokeRound(g, RectangleF.Inflate(bounds, -1.5f, -1.5f), radius, Theme.Accent, 1.6f * Scale);

        var textRect = new Rectangle(0, 0, Width, Height);
        TextRenderer.DrawText(g, Text, Font, textRect, fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding);
    }
}

/// <summary>Fluent 开关：左侧标题与说明，右侧 ToggleSwitch 轨道。</summary>
internal sealed class FluentSwitch : Control
{
    private bool _checked;
    private bool _hover;
    private bool _pressed;

    public FluentTheme Theme { get; set; }
    public new float Scale { get; set; } = 1f;

    public string Label { get; set; } = "";
    public string Description { get; set; } = "";

    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public FluentSwitch(FluentTheme theme)
    {
        Theme = theme;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        TabStop = true;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _pressed = true;
            Focus();
            Invalidate();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _pressed = false;
            Checked = !Checked;
            Invalidate();
        }
        base.OnMouseUp(e);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Space || keyData is Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space)
        {
            Checked = !Checked;
            e.Handled = true;
            Invalidate();
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        var trackW = 40f * Scale;
        var trackH = 20f * Scale;
        var trackX = Width - trackW - 2f;
        var trackY = (Height - trackH) / 2f;
        var track = new RectangleF(trackX, trackY, trackW, trackH);
        var radius = trackH / 2f;

        if (_checked) Draw.FillRound(g, track, radius, Theme.Accent);
        else Draw.FillRoundStroke(g, track, radius,
            _hover ? Theme.SurfaceAlt : Theme.Surface,
            _hover ? Theme.StrokeStrong : Theme.StrokeStrong, 1.3f * Scale);

        var knob = 12f * Scale;
        var knobX = _checked ? track.Right - knob - 4f * Scale : track.X + 4f * Scale;
        var knobRect = new RectangleF(knobX, trackY + (trackH - knob) / 2f, knob, knob);
        Draw.FillRound(g, knobRect, knob / 2f, _checked ? Theme.OnAccent : Theme.StrokeStrong);

        var textWidth = (int)Math.Max(0, trackX - 12f * Scale);
        var labelFont = UiFonts.Get(10.5f);
        var descFont = UiFonts.Get(9f);
        var labelRect = new Rectangle(0, (int)(10f * Scale), textWidth, (int)(22f * Scale));
        var descRect = new Rectangle(0, (int)(32f * Scale), textWidth, (int)(18f * Scale));
        TextRenderer.DrawText(g, Label, labelFont, labelRect, Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (!string.IsNullOrEmpty(Description))
            TextRenderer.DrawText(g, Description, descFont, descRect, Theme.TextSubtle,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Fluent 输入框：圆角容器 + 左侧文件夹图标 + 内嵌无边框 TextBox。</summary>
internal sealed class FluentField : Control
{
    private bool _hover;
    private bool _busy;

    public FluentTheme Theme { get; set; }
    public new float Scale { get; set; } = 1f;
    public TextBox Box { get; }

    public FluentField(FluentTheme theme)
    {
        Theme = theme;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;

        Box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = theme.Surface,
            ForeColor = theme.Text,
            Font = UiFonts.Get(10.5f),
        };
        Box.Enter += (_, _) => { _busy = true; Invalidate(); };
        Box.Leave += (_, _) => { _busy = false; Invalidate(); };
        Box.TextChanged += (_, _) => OnTextChanged(EventArgs.Empty);
        Controls.Add(Box);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (Box is null) return;
        var padding = 34f * Scale;
        var height = Box.PreferredHeight;
        Box.SetBounds((int)padding, (Height - height) / 2, Math.Max(10, Width - (int)padding - (int)(10f * Scale)), height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        var focused = Box.Focused;
        var stroke = focused ? Theme.Accent : _hover ? Theme.StrokeStrong : Theme.Stroke;
        var width = focused ? 1.6f * Scale : 1f * Scale;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Draw.FillRoundStroke(g, rect, 5f * Scale, Theme.Surface, stroke, width);

        using var glyphFont = UiFonts.Glyphs(11.5f * Scale);
        var glyphRect = new Rectangle(0, 0, (int)(30f * Scale), Height);
        TextRenderer.DrawText(g, "\uE8B7", glyphFont, glyphRect,
            focused ? Theme.Accent : Theme.TextSubtle,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}