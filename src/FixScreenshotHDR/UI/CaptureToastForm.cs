using System.Drawing;
using System.Drawing.Drawing2D;
using FixScreenshotHDR.Integration;

namespace FixScreenshotHDR.UI;

public sealed class CaptureToastForm : Form
{
    private readonly Bitmap _thumbnail;
    private readonly string _title;
    private readonly string _subtitle;
    private readonly string? _savedPath;
    private readonly bool _isTemporary;
    private readonly System.Windows.Forms.Timer _closeTimer;
    private readonly Font _titleFont = new("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly Font _subFont = new("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);

    public CaptureToastForm(
        Bitmap capturedBitmap,
        string? savedPath,
        Rectangle selectionScreenBounds,
        double captureMs,
        bool isTemporary = false)
    {
        _savedPath = savedPath;
        _isTemporary = isTemporary;
        _title = "HDR-Corrected Screenshot Copied";
        _subtitle = savedPath is not null
            ? $"{capturedBitmap.Width} × {capturedBitmap.Height} px  •  Click to edit in Snipping Tool"
            : $"{capturedBitmap.Width} × {capturedBitmap.Height} px  •  Clipboard ({captureMs:F0} ms)";

        _thumbnail = CreateThumbnail(capturedBitmap, 56, 40);

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        Size = new Size(340, 64);
        Cursor = savedPath is not null ? Cursors.Hand : Cursors.Default;

        Screen targetScreen = Screen.FromPoint(
            new Point(
                selectionScreenBounds.Left + selectionScreenBounds.Width / 2,
                selectionScreenBounds.Top + selectionScreenBounds.Height / 2));
        Rectangle wa = targetScreen.WorkingArea;
        Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);

        _closeTimer = new System.Windows.Forms.Timer { Interval = 1600 };
        _closeTimer.Tick += (_, _) => Close();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOOLWINDOW = 0x00000080;
            const int WS_EX_NOACTIVATE = 0x08000000;
            const int WS_EX_TOPMOST = 0x00000008;
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _closeTimer.Start();
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (!string.IsNullOrEmpty(_savedPath) && File.Exists(_savedPath))
        {
            SnippingToolLauncher.OpenInEditor(_savedPath, _isTemporary);
        }
        Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(ThemePalette.CardBg);

        using (var borderPen = new Pen(ThemePalette.CardBorderHairline, 1f))
        {
            g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
        }

        using (var accentBrush = ThemePalette.CreateYellowGreenBrush(new RectangleF(0, 0, 4, Height), 90f))
        {
            g.FillRectangle(accentBrush, 0, 0, 3, Height);
        }

        var thumbRect = new Rectangle(12, 12, 56, 40);
        g.DrawImage(_thumbnail, thumbRect);
        using (var thumbBorder = new Pen(Color.FromArgb(95, 250, 204, 21), 1f))
        {
            g.DrawRectangle(thumbBorder, thumbRect);
        }

        var titleRect = new Rectangle(78, 12, Width - 88, 20);
        var subRect = new Rectangle(78, 33, Width - 88, 18);

        TextRenderer.DrawText(g, _title, _titleFont, titleRect, ThemePalette.TextPrimary, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, _subtitle, _subFont, subRect, ThemePalette.AccentGreenSoft, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private static Bitmap CreateThumbnail(Bitmap source, int maxW, int maxH)
    {
        float ratio = Math.Min((float)maxW / source.Width, (float)maxH / source.Height);
        int w = Math.Max(1, (int)Math.Round(source.Width * ratio));
        int h = Math.Max(1, (int)Math.Round(source.Height * ratio));

        var canvas = new Bitmap(maxW, maxH);
        using var g = Graphics.FromImage(canvas);
        g.Clear(ThemePalette.RailBg);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(source, (maxW - w) / 2, (maxH - h) / 2, w, h);
        return canvas;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closeTimer.Stop();
            _closeTimer.Dispose();
            _thumbnail.Dispose();
            _titleFont.Dispose();
            _subFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
