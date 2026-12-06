using System.Drawing;
using System.Drawing.Drawing2D;
using FixScreenshotHDR.Capture;

namespace FixScreenshotHDR.UI;

public enum NavTab
{
    Overview = 0,
    Displays = 1,
    Settings = 2
}

public enum MetricGlyph
{
    Monitors,
    Scale,
    Tone
}

public enum VioletButtonStyle
{
    PrimaryViolet,
    OutlinePill,
    DangerOutline
}

public sealed class NavRailControl : Control
{
    private NavTab _selectedTab = NavTab.Overview;
    private int _hoveredIndex = -1; // 0..2 = tabs, 3 = quit
    private bool _fixActive = true;
    private Bitmap? _logoActive;
    private Bitmap? _logoPaused;

    private readonly RectangleF[] _tabHitRects = new RectangleF[3];
    private RectangleF _quitHitRect;

    public event Action<NavTab>? TabSelected;
    public event Action? QuitRequested;

    public NavRailControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        DoubleBuffered = true;
        BackColor = ThemePalette.RailBg;
        Width = 64;
    }

    public NavTab SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (_selectedTab == value) return;
            _selectedTab = value;
            Invalidate();
        }
    }

    public bool FixActive
    {
        get => _fixActive;
        set
        {
            if (_fixActive == value) return;
            _fixActive = value;
            Invalidate();
        }
    }

    private int S(float px) => (int)Math.Round(px * (DeviceDpi / 96.0f));
    private float Sf(float px) => px * (DeviceDpi / 96.0f);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int next = HitTestIndex(e.Location);
        if (_hoveredIndex != next)
        {
            _hoveredIndex = next;
            Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoveredIndex != -1)
        {
            _hoveredIndex = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            int idx = HitTestIndex(e.Location);
            if (idx is >= 0 and <= 2)
            {
                var tab = (NavTab)idx;
                if (_selectedTab != tab)
                {
                    _selectedTab = tab;
                    Invalidate();
                }
                TabSelected?.Invoke(tab);
            }
            else if (idx == 3)
            {
                QuitRequested?.Invoke();
            }
        }
        base.OnMouseDown(e);
    }

    private int HitTestIndex(Point p)
    {
        for (int i = 0; i < 3; i++)
        {
            if (_tabHitRects[i].Contains(p)) return i;
        }
        if (_quitHitRect.Contains(p)) return 3;
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(ThemePalette.RailBg);

        // Right hairline divider
        using (var divPen = new Pen(ThemePalette.Divider, 1f))
        {
            g.DrawLine(divPen, Width - 1, 0, Width - 1, Height);
        }

        // Top brand logo
        _logoActive ??= ThemePalette.CreateBrandLogoBitmap(64, active: true);
        _logoPaused ??= ThemePalette.CreateBrandLogoBitmap(64, active: false);
        float logoSize = Sf(34);
        var logoRect = new RectangleF((Width - logoSize) / 2f, Sf(18), logoSize, logoSize);
        g.DrawImage(_fixActive ? _logoActive : _logoPaused, logoRect);

        // 3 nav tabs
        float itemSize = Sf(42);
        float startY = Sf(84);
        float gap = Sf(10);

        for (int i = 0; i < 3; i++)
        {
            float y = startY + i * (itemSize + gap);
            var itemRect = new RectangleF((Width - itemSize) / 2f, y, itemSize, itemSize);
            _tabHitRects[i] = itemRect;

            bool isSelected = (int)_selectedTab == i;
            bool isHovered = _hoveredIndex == i;

            if (isSelected)
            {
                using GraphicsPath pill = ThemePalette.CreateRoundedRect(itemRect, Sf(11));
                using var fill = new SolidBrush(Color.FromArgb(44, 44, 51));
                g.FillPath(fill, pill);

                // Left 3px vertical Yellow-to-Green indicator bar
                float indH = Sf(20);
                var indRect = new RectangleF(0f, y + (itemSize - indH) / 2f, Sf(3.5f), indH);
                using GraphicsPath indPath = ThemePalette.CreateRoundedRect(indRect, Sf(2));
                using var indBrush = ThemePalette.CreateYellowGreenBrush(indRect, 90f);
                g.FillPath(indBrush, indPath);
            }
            else if (isHovered)
            {
                using GraphicsPath pill = ThemePalette.CreateRoundedRect(itemRect, Sf(11));
                using var fill = new SolidBrush(Color.FromArgb(36, 36, 42));
                g.FillPath(fill, pill);
            }

            Color iconColor = isSelected
                ? Color.White
                : (isHovered ? Color.FromArgb(228, 228, 232) : Color.FromArgb(142, 142, 152));

            DrawNavGlyph(g, (NavTab)i, itemRect, iconColor);
        }

        // Bottom quit power button
        _quitHitRect = new RectangleF((Width - itemSize) / 2f, Height - itemSize - Sf(16), itemSize, itemSize);
        if (_hoveredIndex == 3)
        {
            using GraphicsPath qPill = ThemePalette.CreateRoundedRect(_quitHitRect, Sf(11));
            using var qFill = new SolidBrush(ThemePalette.DangerBg);
            g.FillPath(qFill, qPill);
        }

        Color quitColor = _hoveredIndex == 3 ? ThemePalette.DangerSoft : Color.FromArgb(142, 142, 152);
        DrawPowerGlyph(g, _quitHitRect, quitColor);
    }

    private void DrawNavGlyph(Graphics g, NavTab tab, RectangleF rect, Color color)
    {
        float cx = rect.X + rect.Width / 2f;
        float cy = rect.Y + rect.Height / 2f;
        using var pen = new Pen(color, Sf(1.75f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        switch (tab)
        {
            case NavTab.Overview:
                // 2x2 rounded bento grid
                float q = Sf(6.5f);
                float gap = Sf(2.2f);
                float half = q - gap * 0.5f;
                var tl = new RectangleF(cx - q, cy - q, half, half);
                var tr = new RectangleF(cx + gap * 0.5f, cy - q, half, half);
                var bl = new RectangleF(cx - q, cy + gap * 0.5f, half, half);
                var br = new RectangleF(cx + gap * 0.5f, cy + gap * 0.5f, half, half);
                using (var p1 = ThemePalette.CreateRoundedRect(tl, Sf(1.5f)))
                using (var p2 = ThemePalette.CreateRoundedRect(tr, Sf(1.5f)))
                using (var p3 = ThemePalette.CreateRoundedRect(bl, Sf(1.5f)))
                using (var p4 = ThemePalette.CreateRoundedRect(br, Sf(1.5f)))
                {
                    g.DrawPath(pen, p1);
                    g.DrawPath(pen, p2);
                    g.DrawPath(pen, p3);
                    g.DrawPath(pen, p4);
                }
                break;

            case NavTab.Displays:
                float mw = Sf(15f);
                float mh = Sf(10.5f);
                var monRect = new RectangleF(cx - mw / 2f, cy - mh / 2f - Sf(1.5f), mw, mh);
                using (var monPath = ThemePalette.CreateRoundedRect(monRect, Sf(2.2f)))
                {
                    g.DrawPath(pen, monPath);
                }
                g.DrawLine(pen, cx, monRect.Bottom, cx, monRect.Bottom + Sf(3f));
                g.DrawLine(pen, cx - Sf(4f), monRect.Bottom + Sf(3f), cx + Sf(4f), monRect.Bottom + Sf(3f));
                break;

            case NavTab.Settings:
                // 2 horizontal equalizer sliders
                float lx = cx - Sf(7.5f);
                float rx = cx + Sf(7.5f);
                float y1 = cy - Sf(3.5f);
                float y2 = cy + Sf(3.5f);
                g.DrawLine(pen, lx, y1, rx, y1);
                g.DrawLine(pen, lx, y2, rx, y2);
                float kr = Sf(2.2f);
                using (var kBrush = new SolidBrush(ThemePalette.RailBg))
                {
                    g.FillEllipse(kBrush, cx + Sf(2f) - kr, y1 - kr, kr * 2f, kr * 2f);
                    g.DrawEllipse(pen, cx + Sf(2f) - kr, y1 - kr, kr * 2f, kr * 2f);
                    g.FillEllipse(kBrush, cx - Sf(3f) - kr, y2 - kr, kr * 2f, kr * 2f);
                    g.DrawEllipse(pen, cx - Sf(3f) - kr, y2 - kr, kr * 2f, kr * 2f);
                }
                break;
        }
    }

    private void DrawPowerGlyph(Graphics g, RectangleF rect, Color color)
    {
        float cx = rect.X + rect.Width / 2f;
        float cy = rect.Y + rect.Height / 2f;
        float r = Sf(6.2f);
        using var pen = new Pen(color, Sf(1.75f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawArc(pen, cx - r, cy - r, r * 2f, r * 2f, -55f, 290f);
        g.DrawLine(pen, cx, cy - r - Sf(1.5f), cx, cy - Sf(0.5f));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _logoActive?.Dispose();
            _logoPaused?.Dispose();
        }
        base.Dispose(disposing);
    }
}

public sealed class SoftCardPanel : Panel
{
    private bool _showAccentBar;
    private Color _accentTopColor = ThemePalette.AccentYellow;
    private Color _accentBottomColor = ThemePalette.AccentGreen;
    private int _cornerRadius = 14;

    public SoftCardPanel()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        DoubleBuffered = true;
        BackColor = ThemePalette.CardBg;
    }

    public bool ShowAccentBar
    {
        get => _showAccentBar;
        set { _showAccentBar = value; Invalidate(); }
    }

    public Color AccentTopColor
    {
        get => _accentTopColor;
        set { _accentTopColor = value; Invalidate(); }
    }

    public Color AccentBottomColor
    {
        get => _accentBottomColor;
        set { _accentBottomColor = value; Invalidate(); }
    }

    public int CornerRadius
    {
        get => _cornerRadius;
        set { _cornerRadius = Math.Max(4, value); Invalidate(); }
    }

    private float Sf(float px) => px * (DeviceDpi / 96.0f);

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? ThemePalette.CanvasBg);

        float pad = Sf(3f);
        float bottomPad = Sf(5f);
        var cardRect = new RectangleF(pad, 1f, Math.Max(4f, Width - pad * 2f), Math.Max(4f, Height - bottomPad - 1f));
        float r = Sf(_cornerRadius);

        ThemePalette.DrawSoftCardShadow(g, cardRect, r);

        using GraphicsPath path = ThemePalette.CreateRoundedRect(cardRect, r);
        using (var bgBrush = new SolidBrush(ThemePalette.CardBg))
        using (var borderPen = new Pen(ThemePalette.CardBorderHairline, 1f))
        {
            g.FillPath(bgBrush, path);
            g.DrawPath(borderPen, path);
        }

        if (_showAccentBar)
        {
            float barPadY = Sf(14f);
            float barX = cardRect.X + Sf(12f);
            var barRect = new RectangleF(barX, cardRect.Y + barPadY, Sf(3f), Math.Max(8f, cardRect.Height - barPadY * 2f));
            using GraphicsPath barPath = ThemePalette.CreateRoundedRect(barRect, Sf(1.5f));
            using var barBrush = new LinearGradientBrush(barRect, _accentTopColor, _accentBottomColor, 90f);
            g.FillPath(barBrush, barPath);
        }
    }
}

public sealed class MetricAccentCard : Control
{
    private string _labelText = "Metric";
    private string _valueText = "—";
    private string _subText = "";
    private Color _subTextColor = ThemePalette.AccentGreenSoft;
    private Color _accentTop = ThemePalette.AccentYellow;
    private Color _accentBottom = ThemePalette.AccentGreen;
    private MetricGlyph _glyph = MetricGlyph.Monitors;
    private bool _clickable;
    private bool _hovered;

    public MetricAccentCard()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        DoubleBuffered = true;
        Size = new Size(138, 86);
    }

    public string LabelText { get => _labelText; set { _labelText = value; Invalidate(); } }
    public string ValueText { get => _valueText; set { _valueText = value; Invalidate(); } }
    public string SubText { get => _subText; set { _subText = value; Invalidate(); } }
    public Color SubTextColor { get => _subTextColor; set { _subTextColor = value; Invalidate(); } }
    public Color AccentTop { get => _accentTop; set { _accentTop = value; Invalidate(); } }
    public Color AccentBottom { get => _accentBottom; set { _accentBottom = value; Invalidate(); } }
    public MetricGlyph Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }

    public bool Clickable
    {
        get => _clickable;
        set
        {
            _clickable = value;
            Cursor = value ? Cursors.Hand : Cursors.Default;
        }
    }

    private float Sf(float px) => px * (DeviceDpi / 96.0f);

    protected override void OnMouseEnter(EventArgs e)
    {
        if (_clickable)
        {
            _hovered = true;
            Invalidate();
        }
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hovered)
        {
            _hovered = false;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? ThemePalette.CanvasBg);

        float pad = Sf(3f);
        float bottomPad = Sf(5f);
        var cardRect = new RectangleF(pad, 1f, Math.Max(4f, Width - pad * 2f), Math.Max(4f, Height - bottomPad - 1f));
        float r = Sf(13f);

        ThemePalette.DrawSoftCardShadow(g, cardRect, r);

        using GraphicsPath cardPath = ThemePalette.CreateRoundedRect(cardRect, r);
        Color fill = _hovered ? ThemePalette.CardBgAlt : ThemePalette.CardBg;
        using (var bg = new SolidBrush(fill))
        using (var border = new Pen(ThemePalette.CardBorderHairline, 1f))
        {
            g.FillPath(bg, cardPath);
            g.DrawPath(border, cardPath);
        }

        // Left vertical 3px gradient bar (directly from Image 1 & 2)
        float barX = cardRect.X + Sf(11f);
        float barTop = cardRect.Y + Sf(12f);
        var barRect = new RectangleF(barX, barTop, Sf(3f), Math.Max(10f, cardRect.Height - Sf(24f)));
        using (GraphicsPath barPath = ThemePalette.CreateRoundedRect(barRect, Sf(1.5f)))
        using (var barBrush = new LinearGradientBrush(barRect, _accentTop, _accentBottom, 90f))
        {
            g.FillPath(barBrush, barPath);
        }

        // Top-right circular icon well
        float wellSize = Sf(22f);
        var wellRect = new RectangleF(cardRect.Right - wellSize - Sf(10f), cardRect.Y + Sf(10f), wellSize, wellSize);
        using (var wellBrush = new SolidBrush(Color.FromArgb(44, 44, 50)))
        {
            g.FillEllipse(wellBrush, wellRect);
        }
        DrawGlyph(g, wellRect);

        float textLeft = barRect.Right + Sf(9f);
        float textWidth = Math.Max(20f, cardRect.Right - textLeft - Sf(8f));

        using var lblFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.0f);
        using var valFont = ThemePalette.ResolveFont("Segoe UI Variable Display Semib", 11.75f, FontStyle.Bold);
        using var subFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 7.75f);

        TextRenderer.DrawText(
            g,
            _labelText,
            lblFont,
            Rectangle.Round(new RectangleF(textLeft, cardRect.Y + Sf(10f), textWidth - wellSize, Sf(16f))),
            ThemePalette.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            _valueText,
            valFont,
            Rectangle.Round(new RectangleF(textLeft, cardRect.Y + Sf(29f), textWidth, Sf(24f))),
            ThemePalette.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            _subText,
            subFont,
            Rectangle.Round(new RectangleF(textLeft, cardRect.Y + Sf(54f), textWidth, Sf(16f))),
            _subTextColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void DrawGlyph(Graphics g, RectangleF wellRect)
    {
        float cx = wellRect.X + wellRect.Width / 2f;
        float cy = wellRect.Y + wellRect.Height / 2f;
        using var pen = new Pen(ThemePalette.TextSecondary, Sf(1.3f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        switch (_glyph)
        {
            case MetricGlyph.Monitors:
                var mr = new RectangleF(cx - Sf(4.5f), cy - Sf(3.5f), Sf(9f), Sf(6f));
                g.DrawRectangle(pen, mr.X, mr.Y, mr.Width, mr.Height);
                g.DrawLine(pen, cx - Sf(2.5f), mr.Bottom + Sf(2f), cx + Sf(2.5f), mr.Bottom + Sf(2f));
                break;

            case MetricGlyph.Scale:
                g.DrawEllipse(pen, cx - Sf(4.5f), cy - Sf(4.5f), Sf(9f), Sf(9f));
                g.DrawLine(pen, cx, cy - Sf(2.5f), cx, cy + Sf(2.5f));
                g.DrawLine(pen, cx - Sf(2.5f), cy, cx + Sf(2.5f), cy);
                break;

            case MetricGlyph.Tone:
                float r = Sf(4.5f);
                g.DrawEllipse(pen, cx - r, cy - r, r * 2f, r * 2f);
                using (var halfBrush = new SolidBrush(ThemePalette.AccentYellow))
                {
                    g.FillPie(halfBrush, cx - r, cy - r, r * 2f, r * 2f, -90f, 180f);
                }
                break;
        }
    }
}

public sealed class HeroPowerCard : Control
{
    private bool _isEnabled = true;
    private bool _canEditLast;
    private string _shortcutSummary = "Intercepting Win+Shift+S · PrintScreen · Ctrl+Shift+S";
    private int _hoveredElement = -1; // 0 = toggle, 1 = snip, 2 = edit

    private RectangleF _toggleRect;
    private RectangleF _snipRect;
    private RectangleF _editRect;

    public event Action<bool>? PowerToggled;
    public event Action? SnipClicked;
    public event Action? EditLastClicked;

    public HeroPowerCard()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        DoubleBuffered = true;
        Size = new Size(432, 168);
    }

    public bool IsFixEnabled
    {
        get => _isEnabled;
        set { _isEnabled = value; Invalidate(); }
    }

    public bool CanEditLast
    {
        get => _canEditLast;
        set { _canEditLast = value; Invalidate(); }
    }

    public string ShortcutSummary
    {
        get => _shortcutSummary;
        set { _shortcutSummary = value; Invalidate(); }
    }

    public string StatusText => _isEnabled ? "Active" : "Inactive";

    private float Sf(float px) => px * (DeviceDpi / 96.0f);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int next = HitTest(e.Location);
        if (_hoveredElement != next)
        {
            _hoveredElement = next;
            Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoveredElement != -1)
        {
            _hoveredElement = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            int hit = HitTest(e.Location);
            if (hit == 0)
            {
                _isEnabled = !_isEnabled;
                Invalidate();
                PowerToggled?.Invoke(_isEnabled);
            }
            else if (hit == 1)
            {
                SnipClicked?.Invoke();
            }
            else if (hit == 2 && _canEditLast)
            {
                EditLastClicked?.Invoke();
            }
        }
        base.OnMouseDown(e);
    }

    private int HitTest(Point p)
    {
        if (_toggleRect.Contains(p)) return 0;
        if (_snipRect.Contains(p)) return 1;
        if (_canEditLast && _editRect.Contains(p)) return 2;
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? ThemePalette.CanvasBg);

        float pad = Sf(3f);
        float bottomPad = Sf(5f);
        var cardRect = new RectangleF(pad, 1f, Math.Max(8f, Width - pad * 2f), Math.Max(8f, Height - bottomPad - 1f));
        float r = Sf(16f);

        ThemePalette.DrawSoftCardShadow(g, cardRect, r);

        using GraphicsPath cardPath = ThemePalette.CreateRoundedRect(cardRect, r);
        GraphicsState savedState = g.Save();
        g.SetClip(cardPath);

        if (_isEnabled)
        {
            // Dark charcoal base gradient + warm yellow-lime & emerald green ambient radial glows
            using (var baseBrush = new LinearGradientBrush(
                cardRect,
                Color.FromArgb(36, 36, 41),
                Color.FromArgb(28, 28, 32),
                28f))
            {
                g.FillRectangle(baseBrush, cardRect);
            }

            // Orb 1: Warm yellow-lime bottom-left ambient glow
            DrawRadialOrb(
                g,
                new RectangleF(cardRect.X - cardRect.Width * 0.08f, cardRect.Y + cardRect.Height * 0.25f, cardRect.Width * 0.85f, cardRect.Height * 1.15f),
                Color.FromArgb(88, 250, 204, 21),
                Color.FromArgb(38, 163, 230, 53));

            // Orb 2: Rich emerald-green top-right ambient glow
            DrawRadialOrb(
                g,
                new RectangleF(cardRect.X + cardRect.Width * 0.42f, cardRect.Y - cardRect.Height * 0.35f, cardRect.Width * 0.78f, cardRect.Height * 1.15f),
                Color.FromArgb(95, 34, 197, 94),
                Color.FromArgb(38, 132, 204, 22));

            // Subtle readability scrim so crisp white typography stays effortlessly legible
            using var scrim = new LinearGradientBrush(
                cardRect,
                Color.FromArgb(115, 16, 16, 19),
                Color.FromArgb(40, 16, 16, 19),
                0f);
            g.FillRectangle(scrim, cardRect);
        }
        else
        {
            using var offBg = new SolidBrush(ThemePalette.CardBg);
            g.FillRectangle(offBg, cardRect);
        }

        g.Restore(savedState);

        // Soft border highlight
        Color borderColor = _isEnabled
            ? Color.FromArgb(72, 163, 230, 53)
            : ThemePalette.CardBorderHairline;
        using (var borderPen = new Pen(borderColor, 1f))
        {
            g.DrawPath(borderPen, cardPath);
        }

        // Top-right large tactile ON/OFF pill switch (redundant "ACTIVE" pill badge removed)
        float swW = Sf(58f);
        float swH = Sf(30f);
        _toggleRect = new RectangleF(cardRect.Right - swW - Sf(18f), cardRect.Y + Sf(18f), swW, swH);
        DrawHeroPowerSwitch(g, _toggleRect, _isEnabled, _hoveredElement == 0);

        // Headline & shortcut subtitle aligned cleanly beside the master toggle
        using var titleFont = ThemePalette.ResolveFont("Segoe UI Variable Display Semib", 15.5f, FontStyle.Bold);
        using var subFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.75f);

        float textLeft = cardRect.X + Sf(18f);
        float textWidth = cardRect.Width - Sf(36f);
        float headlineWidth = Math.Max(40f, _toggleRect.Left - textLeft - Sf(12f));

        TextRenderer.DrawText(
            g,
            _isEnabled ? "HDR Screenshot Fix is Active" : "HDR Screenshot Fix is Inactive",
            titleFont,
            Rectangle.Round(new RectangleF(textLeft, cardRect.Y + Sf(18f), headlineWidth, Sf(30f))),
            _isEnabled ? Color.White : ThemePalette.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            _isEnabled ? _shortcutSummary : "Paused — Windows default Snipping Tool is active.",
            subFont,
            Rectangle.Round(new RectangleF(textLeft, cardRect.Y + Sf(54f), textWidth, Sf(20f))),
            _isEnabled ? Color.FromArgb(228, 232, 224) : ThemePalette.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Bottom pill CTAs
        float btnY = cardRect.Bottom - Sf(50f);
        float btnH = Sf(34f);
        _snipRect = new RectangleF(textLeft, btnY, Sf(168f), btnH);
        _editRect = new RectangleF(_snipRect.Right + Sf(10f), btnY, Sf(134f), btnH);

        using var btnFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.75f, FontStyle.Bold);

        // Primary CTA pill
        using (GraphicsPath snipPath = ThemePalette.CreateCapsule(_snipRect))
        {
            if (_isEnabled)
            {
                Color snipBg = _hoveredElement == 1 ? Color.FromArgb(242, 247, 234) : Color.White;
                using var sb = new SolidBrush(snipBg);
                g.FillPath(sb, snipPath);
            }
            else
            {
                using var yGrad = ThemePalette.CreateYellowGreenBrush(_snipRect, 0f);
                g.FillPath(yGrad, snipPath);
                if (_hoveredElement == 1)
                {
                    using var hoverOverlay = new SolidBrush(Color.FromArgb(32, 255, 255, 255));
                    g.FillPath(hoverOverlay, snipPath);
                }
            }

            TextRenderer.DrawText(
                g,
                "Take Screenshot",
                btnFont,
                Rectangle.Round(_snipRect),
                ThemePalette.TextOnAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        // Secondary Edit Last Snip pill
        using (GraphicsPath editPath = ThemePalette.CreateCapsule(_editRect))
        {
            Color editBg = !_canEditLast
                ? Color.FromArgb(24, 255, 255, 255)
                : (_hoveredElement == 2 ? Color.FromArgb(58, 255, 255, 255) : Color.FromArgb(38, 255, 255, 255));
            Color editBorder = _canEditLast
                ? Color.FromArgb(85, 255, 255, 255)
                : Color.FromArgb(36, 255, 255, 255);
            Color editFg = _canEditLast ? Color.White : Color.FromArgb(145, 255, 255, 255);

            using var eb = new SolidBrush(editBg);
            using var ep = new Pen(editBorder, 1f);
            g.FillPath(eb, editPath);
            g.DrawPath(ep, editPath);

            TextRenderer.DrawText(
                g,
                "Edit Last Snip",
                btnFont,
                Rectangle.Round(_editRect),
                editFg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private void DrawHeroPowerSwitch(Graphics g, RectangleF rect, bool on, bool hovered)
    {
        using GraphicsPath trackPath = ThemePalette.CreateCapsule(rect);
        if (on)
        {
            using var grad = ThemePalette.CreateYellowGreenBrush(rect, 0f);
            g.FillPath(grad, trackPath);
            using var glowPen = new Pen(Color.FromArgb(hovered ? 210 : 120, 255, 255, 255), 1.2f);
            g.DrawPath(glowPen, trackPath);
        }
        else
        {
            Color offFill = hovered ? Color.FromArgb(58, 58, 66) : Color.FromArgb(46, 46, 53);
            using var offBrush = new SolidBrush(offFill);
            using var offPen = new Pen(Color.FromArgb(78, 255, 255, 255), 1f);
            g.FillPath(offBrush, trackPath);
            g.DrawPath(offPen, trackPath);
        }

        float m = Sf(3.5f);
        float d = rect.Height - m * 2f;
        float kx = on ? rect.Right - m - d : rect.Left + m;
        var knobRect = new RectangleF(kx, rect.Y + m, d, d);
        using var shadow = new SolidBrush(Color.FromArgb(65, 0, 0, 0));
        g.FillEllipse(shadow, knobRect.X, knobRect.Y + Sf(1f), knobRect.Width, knobRect.Height);
        using var knobBrush = new SolidBrush(on ? Color.White : Color.FromArgb(196, 196, 204));
        g.FillEllipse(knobBrush, knobRect);
    }

    private static void DrawRadialOrb(Graphics g, RectangleF bounds, Color centerColor, Color midColor)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(bounds);
        using var pgb = new PathGradientBrush(path)
        {
            CenterColor = centerColor,
            SurroundColors = [Color.Transparent]
        };
        pgb.InterpolationColors = new ColorBlend
        {
            Colors = [Color.Transparent, midColor, centerColor],
            Positions = [0f, 0.55f, 1f]
        };
        g.FillEllipse(pgb, bounds);
    }
}

public sealed class GradientToggleSwitch : Control
{
    private bool _checked;
    private bool _hovered;

    public event EventHandler? CheckedChanged;

    public GradientToggleSwitch()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        Size = new Size(44, 24);
    }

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

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnClick(EventArgs e)
    {
        Checked = !Checked;
        base.OnClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            Checked = !Checked;
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? ThemePalette.CardBg);

        float pad = 1.5f;
        var rect = new RectangleF(pad, pad, Math.Max(8f, Width - pad * 2f), Math.Max(8f, Height - pad * 2f));
        using GraphicsPath path = ThemePalette.CreateCapsule(rect);

        if (_checked)
        {
            using var grad = ThemePalette.CreateYellowGreenBrush(rect, 0f);
            g.FillPath(grad, path);
            if (_hovered)
            {
                using var glow = new Pen(Color.FromArgb(160, 255, 255, 255), 1f);
                g.DrawPath(glow, path);
            }
        }
        else
        {
            Color bg = _hovered ? Color.FromArgb(58, 58, 66) : Color.FromArgb(46, 46, 53);
            using var bgBrush = new SolidBrush(bg);
            using var border = new Pen(ThemePalette.CardBorderHairline, 1f);
            g.FillPath(bgBrush, path);
            g.DrawPath(border, path);
        }

        float m = Math.Max(2.5f, rect.Height * 0.14f);
        float d = rect.Height - m * 2f;
        float kx = _checked ? rect.Right - m - d : rect.Left + m;
        var knob = new RectangleF(kx, rect.Y + m, d, d);
        using var kShadow = new SolidBrush(Color.FromArgb(55, 0, 0, 0));
        g.FillEllipse(kShadow, knob.X, knob.Y + 1f, knob.Width, knob.Height);
        using var kBrush = new SolidBrush(_checked ? Color.White : Color.FromArgb(192, 192, 200));
        g.FillEllipse(kBrush, knob);
    }
}

public sealed class GradientSegmentControl : Control
{
    private readonly string[] _options = ["SDR-Exact (1:1)", "HDR Roll-Off"];
    private int _selectedIndex;
    private int _hoveredIndex = -1;

    public event EventHandler? SelectedIndexChanged;

    public GradientSegmentControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.75f);
        Size = new Size(400, 36);
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int clamped = Math.Clamp(value, 0, _options.Length - 1);
            if (_selectedIndex == clamped) return;
            _selectedIndex = clamped;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private float Sf(float px) => px * (DeviceDpi / 96.0f);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int next = e.X < Width / 2 ? 0 : 1;
        if (_hoveredIndex != next)
        {
            _hoveredIndex = next;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoveredIndex = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            SelectedIndex = e.X < Width / 2 ? 0 : 1;
        }
        base.OnMouseDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) { SelectedIndex = 0; e.Handled = true; }
        else if (e.KeyCode == Keys.Right) { SelectedIndex = 1; e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? ThemePalette.CardBg);

        var trackRect = new RectangleF(0.5f, 0.5f, Math.Max(4f, Width - 1.5f), Math.Max(4f, Height - 1.5f));
        float r = Sf(10f);
        using GraphicsPath trackPath = ThemePalette.CreateRoundedRect(trackRect, r);
        using (var trackBrush = new SolidBrush(Color.FromArgb(22, 22, 25)))
        using (var trackPen = new Pen(ThemePalette.CardBorderHairline, 1f))
        {
            g.FillPath(trackBrush, trackPath);
            g.DrawPath(trackPen, trackPath);
        }

        float pad = Sf(3f);
        float halfW = (Width - pad * 3f) / 2f;
        float segH = Height - pad * 2f;

        for (int i = 0; i < _options.Length; i++)
        {
            float sx = pad + i * (halfW + pad);
            var segRect = new RectangleF(sx, pad, halfW, segH);
            bool selected = i == _selectedIndex;
            bool hovered = i == _hoveredIndex;

            if (selected)
            {
                using GraphicsPath segPath = ThemePalette.CreateRoundedRect(segRect, Sf(8f));
                using var grad = ThemePalette.CreateYellowGreenBrush(segRect, 0f);
                g.FillPath(grad, segPath);
            }
            else if (hovered)
            {
                using GraphicsPath segPath = ThemePalette.CreateRoundedRect(segRect, Sf(8f));
                using var hoverBrush = new SolidBrush(Color.FromArgb(42, 42, 48));
                g.FillPath(hoverBrush, segPath);
            }

            Color fg = selected ? ThemePalette.TextOnAccent : (hovered ? ThemePalette.TextPrimary : ThemePalette.TextSecondary);
            using var fnt = new Font(Font, selected ? FontStyle.Bold : FontStyle.Regular);
            TextRenderer.DrawText(
                g,
                _options[i],
                fnt,
                Rectangle.Round(segRect),
                fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}

public sealed class VioletPillButton : Button
{
    private VioletButtonStyle _buttonStyle = VioletButtonStyle.OutlinePill;
    private bool _hovered;
    private bool _pressed;
    private int _cornerRadius = 10;

    public VioletPillButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        DoubleBuffered = true;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Font = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.5f, FontStyle.Bold);
    }

    public VioletButtonStyle ButtonStyle
    {
        get => _buttonStyle;
        set { _buttonStyle = value; Invalidate(); }
    }

    public int CornerRadius
    {
        get => _cornerRadius;
        set { _cornerRadius = Math.Max(4, value); Invalidate(); }
    }

    private float Sf(float px) => px * (DeviceDpi / 96.0f);

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs mevent) { _pressed = true; Invalidate(); base.OnMouseDown(mevent); }
    protected override void OnMouseUp(MouseEventArgs mevent) { _pressed = false; Invalidate(); base.OnMouseUp(mevent); }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        Graphics g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? ThemePalette.CanvasBg);

        Color bg = Color.Transparent;
        Color border = Color.Transparent;
        Color fg;
        bool useGradient = false;

        if (!Enabled)
        {
            bg = Color.FromArgb(28, 28, 32);
            border = ThemePalette.Divider;
            fg = ThemePalette.TextMuted;
        }
        else
        {
            switch (_buttonStyle)
            {
                case VioletButtonStyle.PrimaryViolet:
                    useGradient = true;
                    border = Color.Transparent;
                    fg = ThemePalette.TextOnAccent;
                    break;
                case VioletButtonStyle.DangerOutline:
                    bg = _pressed ? Color.FromArgb(64, 34, 40) : (_hovered ? ThemePalette.DangerBg : Color.FromArgb(32, 28, 30));
                    border = _hovered ? ThemePalette.DangerSoft : Color.FromArgb(95, 255, 107, 122);
                    fg = ThemePalette.DangerSoft;
                    break;
                default:
                    bg = _pressed ? Color.FromArgb(52, 52, 60) : (_hovered ? ThemePalette.CardBgAlt : Color.FromArgb(36, 36, 42));
                    border = _hovered ? Color.FromArgb(110, 161, 161, 170) : Color.FromArgb(68, 68, 78);
                    fg = ThemePalette.TextPrimary;
                    break;
            }
        }

        var rect = new RectangleF(0.5f, 0.5f, Math.Max(4f, Width - 1.5f), Math.Max(4f, Height - 1.5f));
        using GraphicsPath path = ThemePalette.CreateRoundedRect(rect, Sf(_cornerRadius));
        if (useGradient)
        {
            using var gradBrush = ThemePalette.CreateYellowGreenBrush(rect, 0f);
            g.FillPath(gradBrush, path);
            if (_pressed)
            {
                using var pressOverlay = new SolidBrush(Color.FromArgb(28, 0, 0, 0));
                g.FillPath(pressOverlay, path);
            }
            else if (_hovered)
            {
                using var hoverOverlay = new SolidBrush(Color.FromArgb(28, 255, 255, 255));
                g.FillPath(hoverOverlay, path);
            }
        }
        else
        {
            using var bgBrush = new SolidBrush(bg);
            g.FillPath(bgBrush, path);
        }

        if (border != Color.Transparent)
        {
            using var pen = new Pen(border, 1f);
            g.DrawPath(pen, path);
        }

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            ClientRectangle,
            fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

public sealed class DisplayMeterCard : Control
{
    private readonly CapturedMonitorInfo _info;

    public DisplayMeterCard(CapturedMonitorInfo info)
    {
        _info = info;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        DoubleBuffered = true;
        Size = new Size(716, 108);
    }

    private float Sf(float px) => px * (DeviceDpi / 96.0f);

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? ThemePalette.CanvasBg);

        float pad = Sf(3f);
        float bottomPad = Sf(5f);
        var cardRect = new RectangleF(pad, 1f, Math.Max(8f, Width - pad * 2f), Math.Max(8f, Height - bottomPad - 1f));
        float r = Sf(14f);

        ThemePalette.DrawSoftCardShadow(g, cardRect, r);

        using GraphicsPath cardPath = ThemePalette.CreateRoundedRect(cardRect, r);
        using (var bg = new SolidBrush(ThemePalette.CardBg))
        using (var border = new Pen(ThemePalette.CardBorderHairline, 1f))
        {
            g.FillPath(bg, cardPath);
            g.DrawPath(border, cardPath);
        }

        // Left 3px vertical Yellow-to-Green bar
        var barRect = new RectangleF(cardRect.X + Sf(14f), cardRect.Y + Sf(14f), Sf(3f), cardRect.Height - Sf(28f));
        using (GraphicsPath barPath = ThemePalette.CreateRoundedRect(barRect, Sf(1.5f)))
        using (var barBrush = ThemePalette.CreateYellowGreenBrush(barRect, 90f))
        {
            g.FillPath(barBrush, barPath);
        }

        float contentLeft = barRect.Right + Sf(14f);
        float contentRight = cardRect.Right - Sf(18f);

        using var titleFont = ThemePalette.ResolveFont("Segoe UI Variable Display Semib", 11.0f, FontStyle.Bold);
        using var metaFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.5f);
        using var badgeFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 7.75f, FontStyle.Bold);

        // Title + device path
        TextRenderer.DrawText(
            g,
            $"{_info.FriendlyName}   •   {_info.Bounds.Width} × {_info.Bounds.Height}   •   {_info.BitsPerColor}-bit",
            titleFont,
            Rectangle.Round(new RectangleF(contentLeft, cardRect.Y + Sf(14f), contentRight - contentLeft - Sf(80f), Sf(22f))),
            ThemePalette.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Right badge: HDR or SDR
        float badgeW = Sf(46f);
        float badgeH = Sf(22f);
        var badgeRect = new RectangleF(contentRight - badgeW, cardRect.Y + Sf(14f), badgeW, badgeH);
        using (GraphicsPath bPath = ThemePalette.CreateCapsule(badgeRect))
        {
            if (_info.AdvancedColorEnabled)
            {
                using var bGrad = ThemePalette.CreateYellowGreenBrush(badgeRect, 0f);
                g.FillPath(bGrad, bPath);
            }
            else
            {
                using var bBg = new SolidBrush(Color.FromArgb(46, 46, 53));
                g.FillPath(bBg, bPath);
            }
        }
        TextRenderer.DrawText(
            g,
            _info.AdvancedColorEnabled ? "HDR" : "SDR",
            badgeFont,
            Rectangle.Round(badgeRect),
            _info.AdvancedColorEnabled ? ThemePalette.TextOnAccent : ThemePalette.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        // Horizontal Yellow-to-Green Luminance Bar
        float meterY = cardRect.Y + Sf(48f);
        float meterH = Sf(6f);
        var trackRect = new RectangleF(contentLeft, meterY, contentRight - contentLeft, meterH);
        using (GraphicsPath trackPath = ThemePalette.CreateCapsule(trackRect))
        using (var trackBg = new SolidBrush(ThemePalette.CanvasBg))
        {
            g.FillPath(trackBg, trackPath);
        }

        float peakLum = Math.Max(80f, _info.MaxLuminance > 0 ? _info.MaxLuminance : 400f);
        float ratio = _info.AdvancedColorEnabled
            ? Math.Clamp(_info.SdrWhiteNits / peakLum, 0.10f, 0.96f)
            : 0.25f;
        float fillW = Math.Max(Sf(18f), trackRect.Width * ratio);
        var fillRect = new RectangleF(trackRect.X, trackRect.Y, fillW, meterH);

        using (GraphicsPath fillPath = ThemePalette.CreateCapsule(fillRect))
        using (var fillBrush = _info.AdvancedColorEnabled
            ? (Brush)ThemePalette.CreateYellowGreenBrush(trackRect, 0f)
            : new SolidBrush(ThemePalette.TextMuted))
        {
            g.FillPath(fillBrush, fillPath);
        }

        // White indicator knob on meter
        float knobD = Sf(13f);
        float knobX = Math.Clamp(fillRect.Right - knobD / 2f, trackRect.X, trackRect.Right - knobD);
        var knobRect = new RectangleF(knobX, meterY + (meterH - knobD) / 2f, knobD, knobD);
        using (var knobShadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
        {
            g.FillEllipse(knobShadow, knobRect.X, knobRect.Y + 1f, knobRect.Width, knobRect.Height);
        }
        using (var knobBrush = new SolidBrush(Color.White))
        {
            g.FillEllipse(knobBrush, knobRect);
        }

        // Bottom telemetry row
        string leftLabel = _info.AdvancedColorEnabled
            ? $"SDR White Level: {_info.WhiteScale:F2}× ({_info.SdrWhiteNits:F0} nits)"
            : "Standard Dynamic Range (1.00× pass-through)";
        string rightLabel = _info.AdvancedColorEnabled
            ? $"Peak Panel: {peakLum:F0} nits  •  {_info.DeviceName}"
            : _info.DeviceName;

        TextRenderer.DrawText(
            g,
            leftLabel,
            metaFont,
            Rectangle.Round(new RectangleF(contentLeft, cardRect.Y + Sf(68f), (contentRight - contentLeft) * 0.56f, Sf(20f))),
            _info.AdvancedColorEnabled ? ThemePalette.AccentGreenSoft : ThemePalette.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            rightLabel,
            metaFont,
            Rectangle.Round(new RectangleF(contentLeft + (contentRight - contentLeft) * 0.56f, cardRect.Y + Sf(68f), (contentRight - contentLeft) * 0.44f, Sf(20f))),
            ThemePalette.TextSecondary,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

public sealed class RecentCaptureRow : Control
{
    private readonly string _filePath;
    private readonly string _title;
    private readonly string _subtitle;
    private readonly Bitmap? _thumb;
    private bool _hovered;

    public event Action<string>? EditClicked;

    public RecentCaptureRow(string filePath, string title, string subtitle, Bitmap? thumb)
    {
        _filePath = filePath;
        _title = title;
        _subtitle = subtitle;
        _thumb = thumb;

        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        Size = new Size(264, 52);
    }

    private float Sf(float px) => px * (DeviceDpi / 96.0f);

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnClick(EventArgs e) { EditClicked?.Invoke(_filePath); base.OnClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Parent?.BackColor ?? ThemePalette.CanvasBg);

        var rect = new RectangleF(1f, 1f, Math.Max(4f, Width - 2f), Math.Max(4f, Height - 2f));
        using (GraphicsPath path = ThemePalette.CreateRoundedRect(rect, Sf(10f)))
        using (var bg = new SolidBrush(_hovered ? ThemePalette.CardBgAlt : ThemePalette.CardBg))
        using (var border = new Pen(ThemePalette.CardBorderHairline, 1f))
        {
            g.FillPath(bg, path);
            g.DrawPath(border, path);
        }

        float thumbSize = Sf(36f);
        var thumbRect = new RectangleF(rect.X + Sf(8f), rect.Y + (rect.Height - thumbSize) / 2f, thumbSize, thumbSize);
        using (GraphicsPath tPath = ThemePalette.CreateRoundedRect(thumbRect, Sf(8f)))
        {
            if (_thumb is not null)
            {
                GraphicsState st = g.Save();
                g.SetClip(tPath);
                g.DrawImage(_thumb, thumbRect);
                g.Restore(st);
            }
            else
            {
                using var tGrad = ThemePalette.CreateYellowGreenBrush(thumbRect, 45f);
                g.FillPath(tGrad, tPath);
            }
        }

        float textLeft = thumbRect.Right + Sf(10f);
        float actionW = Sf(46f);
        float textW = Math.Max(20f, rect.Right - textLeft - actionW - Sf(10f));

        using var titleFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.5f, FontStyle.Bold);
        using var subFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 7.75f);

        TextRenderer.DrawText(
            g,
            _title,
            titleFont,
            Rectangle.Round(new RectangleF(textLeft, rect.Y + Sf(8f), textW, Sf(18f))),
            ThemePalette.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            _subtitle,
            subFont,
            Rectangle.Round(new RectangleF(textLeft, rect.Y + Sf(27f), textW, Sf(16f))),
            ThemePalette.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            "Edit →",
            subFont,
            Rectangle.Round(new RectangleF(rect.Right - actionW - Sf(8f), rect.Y, actionW, rect.Height)),
            _hovered ? ThemePalette.AccentGreenSoft : ThemePalette.AccentYellowSoft,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _thumb?.Dispose();
        }
        base.Dispose(disposing);
    }
}

public sealed class QuickChipToggle : Control
{
    private bool _checked = true;
    private bool _hovered;
    private string _title = "";
    private string _caption = "";

    public event EventHandler? CheckedChanged;

    public QuickChipToggle()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        Size = new Size(126, 46);
    }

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

    public string ChipTitle { get => _title; set { _title = value; Invalidate(); } }
    public string ChipCaption { get => _caption; set { _caption = value; Invalidate(); } }

    private float Sf(float px) => px * (DeviceDpi / 96.0f);

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            Checked = !Checked;
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? ThemePalette.CardBg);

        var rect = new RectangleF(0.5f, 0.5f, Math.Max(4f, Width - 1.5f), Math.Max(4f, Height - 1.5f));
        Color bg = _checked
            ? (_hovered ? Color.FromArgb(46, 46, 52) : Color.FromArgb(39, 39, 44))
            : (_hovered ? Color.FromArgb(34, 34, 39) : ThemePalette.RailBg);
        Color border = _checked
            ? Color.FromArgb(120, 163, 230, 53)
            : ThemePalette.CardBorderHairline;

        using (GraphicsPath path = ThemePalette.CreateRoundedRect(rect, Sf(10f)))
        using (var bgBrush = new SolidBrush(bg))
        using (var borderPen = new Pen(border, 1f))
        {
            g.FillPath(bgBrush, path);
            g.DrawPath(borderPen, path);
        }

        float dotD = Sf(6.5f);
        float dotX = rect.X + Sf(10f);
        float dotY = rect.Y + Sf(11f);
        var dotRect = new RectangleF(dotX, dotY, dotD, dotD);
        if (_checked)
        {
            using var dotBrush = ThemePalette.CreateYellowGreenBrush(dotRect, 45f);
            g.FillEllipse(dotBrush, dotRect);
        }
        else
        {
            using var dotBrush = new SolidBrush(ThemePalette.TextMuted);
            g.FillEllipse(dotBrush, dotRect);
        }

        using var tFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 8.0f, FontStyle.Bold);
        using var cFont = ThemePalette.ResolveFont("Segoe UI Variable Text", 7.25f);

        TextRenderer.DrawText(
            g,
            _title,
            tFont,
            Rectangle.Round(new RectangleF(dotX + dotD + Sf(5f), rect.Y + Sf(5f), rect.Right - (dotX + dotD + Sf(10f)), Sf(18f))),
            _checked ? ThemePalette.TextPrimary : ThemePalette.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(
            g,
            string.IsNullOrEmpty(_caption) ? (_checked ? "Enabled" : "Off") : _caption,
            cFont,
            Rectangle.Round(new RectangleF(dotX, rect.Y + Sf(23f), rect.Width - Sf(16f), Sf(16f))),
            _checked ? ThemePalette.AccentLime : ThemePalette.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}
