using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace FixScreenshotHDR.UI;

public static class ThemePalette
{
    public static readonly Color CanvasBg = Color.FromArgb(20, 20, 22);                  // #141416
    public static readonly Color RailBg = Color.FromArgb(26, 26, 29);                    // #1A1A1D
    public static readonly Color CardBg = Color.FromArgb(32, 32, 36);                    // #202024
    public static readonly Color CardBgAlt = Color.FromArgb(41, 41, 46);                 // #29292E
    public static readonly Color CardBorderHairline = Color.FromArgb(26, 255, 255, 255); // subtle depth hairline
    public static readonly Color Divider = Color.FromArgb(46, 46, 52);                   // #2E2E34

    public static readonly Color AccentYellow = Color.FromArgb(250, 204, 21);            // #FACC15
    public static readonly Color AccentLime = Color.FromArgb(163, 230, 53);              // #A3E635
    public static readonly Color AccentGreen = Color.FromArgb(34, 197, 94);              // #22C55E
    public static readonly Color AccentYellowSoft = Color.FromArgb(253, 224, 71);        // #FDE047
    public static readonly Color AccentGreenSoft = Color.FromArgb(74, 222, 128);         // #4ADE80
    public static readonly Color TextOnAccent = Color.FromArgb(18, 20, 18);              // #121412

    public static readonly Color TextPrimary = Color.FromArgb(245, 245, 247);            // #F5F5F7
    public static readonly Color TextSecondary = Color.FromArgb(161, 161, 170);          // #A1A1AA
    public static readonly Color TextMuted = Color.FromArgb(113, 113, 122);              // #71717A
    public static readonly Color DangerSoft = Color.FromArgb(255, 107, 122);             // #FF6B7A
    public static readonly Color DangerBg = Color.FromArgb(51, 32, 36);                  // #332024

    private static readonly Lazy<HashSet<string>> InstalledFontFamilies = new(() =>
    {
        using var ifc = new InstalledFontCollection();
        return new HashSet<string>(ifc.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
    });

    public static Font ResolveFont(string preferredFamily, float size, FontStyle style = FontStyle.Regular)
    {
        var families = InstalledFontFamilies.Value;
        string chosen = preferredFamily;

        if (!families.Contains(chosen))
        {
            if (preferredFamily.Contains("Display", StringComparison.OrdinalIgnoreCase) &&
                families.Contains("Segoe UI Variable Display"))
            {
                chosen = "Segoe UI Variable Display";
            }
            else if (families.Contains("Segoe UI Variable Text"))
            {
                chosen = "Segoe UI Variable Text";
            }
            else
            {
                chosen = "Segoe UI";
            }
        }

        return new Font(chosen, size, style, GraphicsUnit.Point);
    }

    public static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        float d = Math.Max(1f, Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height)));
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static GraphicsPath CreateCapsule(RectangleF bounds)
    {
        float d = Math.Max(1f, Math.Min(bounds.Width, bounds.Height));
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 90, 180);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 180);
        path.CloseFigure();
        return path;
    }

    public static void DrawSoftCardShadow(Graphics g, RectangleF cardRect, float radius)
    {
        // Multi-pass soft shadow anchored downward for floating card depth.
        for (int i = 4; i >= 1; i--)
        {
            float spread = i * 1.4f;
            float offsetY = i * 1.6f;
            var shadowRect = new RectangleF(
                cardRect.X - spread * 0.45f,
                cardRect.Y + offsetY,
                cardRect.Width + spread * 0.9f,
                cardRect.Height + spread * 0.65f);

            int alpha = 10 * (5 - i); // 10, 20, 30, 40
            using GraphicsPath path = CreateRoundedRect(shadowRect, radius + spread * 0.5f);
            using var brush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0));
            g.FillPath(brush, path);
        }
    }

    public static LinearGradientBrush CreateYellowGreenBrush(RectangleF rect, float angle = 0f)
    {
        var safeRect = new RectangleF(rect.X, rect.Y, Math.Max(2f, rect.Width), Math.Max(2f, rect.Height));
        var brush = new LinearGradientBrush(safeRect, AccentYellow, AccentGreen, angle);
        brush.InterpolationColors = new ColorBlend
        {
            Colors = [AccentYellow, AccentLime, AccentGreen],
            Positions = [0f, 0.48f, 1f]
        };
        return brush;
    }

    public static LinearGradientBrush CreateAmberGreenBrush(RectangleF rect, float angle = 45f)
    {
        var safeRect = new RectangleF(rect.X, rect.Y, Math.Max(2f, rect.Width), Math.Max(2f, rect.Height));
        var amber = Color.FromArgb(234, 179, 8);
        var brush = new LinearGradientBrush(safeRect, amber, AccentGreen, angle);
        brush.InterpolationColors = new ColorBlend
        {
            Colors = [amber, AccentLime, AccentGreen],
            Positions = [0f, 0.5f, 1f]
        };
        return brush;
    }

    public static Bitmap CreateBrandLogoBitmap(int size, bool active = true)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        float s = size;
        float margin = Math.Max(1f, s * 0.04f);
        var rect = new RectangleF(margin, margin, s - 2f * margin, s - 2f * margin);
        using GraphicsPath bgPath = CreateRoundedRect(rect, Math.Max(3f, s * 0.24f));

        using (var bgBrush = new LinearGradientBrush(rect, RailBg, CardBgAlt, 45f))
        using (var borderPen = new Pen(Color.FromArgb(60, 255, 255, 255), Math.Max(1f, s * 0.035f)))
        {
            g.FillPath(bgBrush, bgPath);
            g.DrawPath(borderPen, bgPath);
        }

        float pad = s * 0.25f;
        float arm = s * 0.16f;
        float stroke = Math.Max(1.6f, s * 0.08f);
        float right = s - pad;
        float bottom = s - pad;

        if (active)
        {
            using var gradBrush = CreateYellowGreenBrush(rect, 45f);
            using var pen = new Pen(gradBrush, stroke)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            DrawBrackets(g, pen, pad, arm, right, bottom);
        }
        else
        {
            using var pen = new Pen(TextMuted, stroke)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            DrawBrackets(g, pen, pad, arm, right, bottom);
        }

        float dotR = Math.Max(1.6f, s * 0.085f);
        using (var dotBrush = new SolidBrush(active ? Color.White : TextSecondary))
        {
            g.FillEllipse(dotBrush, s * 0.5f - dotR, s * 0.5f - dotR, dotR * 2f, dotR * 2f);
        }

        return bmp;
    }

    private static void DrawBrackets(Graphics g, Pen pen, float pad, float arm, float right, float bottom)
    {
        g.DrawLines(pen, new[] { new PointF(pad, pad + arm), new PointF(pad, pad), new PointF(pad + arm, pad) });
        g.DrawLines(pen, new[] { new PointF(right - arm, pad), new PointF(right, pad), new PointF(right, pad + arm) });
        g.DrawLines(pen, new[] { new PointF(pad, bottom - arm), new PointF(pad, bottom), new PointF(pad + arm, bottom) });
        g.DrawLines(pen, new[] { new PointF(right - arm, bottom), new PointF(right, bottom), new PointF(right, bottom - arm) });
    }
}
