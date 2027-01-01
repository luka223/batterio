using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Batterio.Core;
using Color = System.Drawing.Color;
using Font = System.Drawing.Font;
using PointF = System.Drawing.PointF;
using SizeF = System.Drawing.SizeF;

namespace Batterio.App.Windows;

/// <summary>
/// Renders the on-screen CAPS badge into a premultiplied 32bpp bitmap with per-pixel alpha
/// and computes its corner position within a monitor's work area.
/// </summary>
internal static class CapsLockOverlayRenderer
{
    internal const string LabelText = "CAPS";
    internal const double MarginAtDefaultDpi = 16;

    private const double FontSize = 13;
    private const double HorizontalPadding = 12;
    private const double VerticalPadding = 6;
    private const double CornerRadius = 6;

    internal static readonly Color DarkBackground = Color.FromArgb(228, 0x20, 0x20, 0x20);
    internal static readonly Color DarkBorder = Color.FromArgb(120, 0xFF, 0xFF, 0xFF);
    internal static readonly Color DarkText = Color.White;

    internal static readonly Color LightBackground = Color.FromArgb(236, 0xF3, 0xF3, 0xF3);
    internal static readonly Color LightBorder = Color.FromArgb(90, 0x00, 0x00, 0x00);
    internal static readonly Color LightText = Color.FromArgb(0x1A, 0x1A, 0x1A);

    private static readonly string[] TextFontCandidates =
        ["Segoe UI Variable Text Semibold", "Segoe UI Semibold", "Segoe UI"];

    private static readonly Lazy<HashSet<string>> InstalledFamilies = new(() =>
    {
        using var collection = new InstalledFontCollection();
        return new HashSet<string>(collection.Families.Select(family => family.Name), StringComparer.OrdinalIgnoreCase);
    });

    public static Bitmap Render(double scale, bool lightTheme)
    {
        var effectiveScale = scale > 0 ? scale : 1d;
        var fontFamily = ResolveFamily(TextFontCandidates);
        using var font = new Font(fontFamily, (float)(FontSize * effectiveScale), FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = CreateFormat();

        SizeF textSize;
        using (var measure = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
        using (var measureGraphics = Graphics.FromImage(measure))
        {
            measureGraphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            textSize = measureGraphics.MeasureString(LabelText, font, PointF.Empty, format);
        }

        var padX = (float)Math.Round(HorizontalPadding * effectiveScale);
        var padY = (float)Math.Round(VerticalPadding * effectiveScale);
        var width = Math.Max(1, (int)Math.Ceiling(textSize.Width + padX * 2));
        var height = Math.Max(1, (int)Math.Ceiling(textSize.Height + padY * 2));

        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.Transparent);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            var radius = (float)(CornerRadius * effectiveScale);
            var borderWidth = Math.Max(1f, (float)Math.Round(effectiveScale));
            var inset = borderWidth / 2f;
            var rect = new RectangleF(inset, inset, width - borderWidth, height - borderWidth);

            using var path = CreateRoundedRectangle(rect, radius);
            using var fillBrush = new SolidBrush(lightTheme ? LightBackground : DarkBackground);
            using var borderPen = new Pen(lightTheme ? LightBorder : DarkBorder, borderWidth);
            using var textBrush = new SolidBrush(lightTheme ? LightText : DarkText);

            graphics.FillPath(fillBrush, path);
            graphics.DrawPath(borderPen, path);
            graphics.DrawString(LabelText, font, textBrush, new RectangleF(0, 0, width, height), format);

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public static (int X, int Y) CalculatePosition(
        Win32Native.Rect workArea,
        int width,
        int height,
        CapsLockOverlayCorner corner,
        double scale)
    {
        var effectiveScale = scale > 0 ? scale : 1d;
        var margin = (int)Math.Round(MarginAtDefaultDpi * effectiveScale);

        var x = corner is CapsLockOverlayCorner.TopLeft or CapsLockOverlayCorner.BottomLeft
            ? workArea.Left + margin
            : workArea.Right - width - margin;

        var y = corner is CapsLockOverlayCorner.TopLeft or CapsLockOverlayCorner.TopRight
            ? workArea.Top + margin
            : workArea.Bottom - height - margin;

        var maxX = Math.Max(workArea.Left, workArea.Right - width);
        var maxY = Math.Max(workArea.Top, workArea.Bottom - height);
        return (Math.Clamp(x, workArea.Left, maxX), Math.Clamp(y, workArea.Top, maxY));
    }

    private static GraphicsPath CreateRoundedRectangle(RectangleF rect, float radius)
    {
        var diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        var path = new GraphicsPath();
        if (diameter <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.Left, rect.Top, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Top, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static StringFormat CreateFormat()
    {
        var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
        return format;
    }

    private static string ResolveFamily(string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (InstalledFamilies.Value.Contains(candidate))
            {
                return candidate;
            }
        }

        return candidates[^1];
    }
}
