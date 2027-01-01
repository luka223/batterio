using System.Drawing;
using Batterio.App.Windows;
using Batterio.Core;

namespace Batterio.Windows.Tests;

public sealed class CapsLockOverlayRendererTests
{
    [Fact]
    public void RenderedBitmapScalesWithDisplayDpi()
    {
        using var standard = CapsLockOverlayRenderer.Render(1.0, lightTheme: false);
        using var scaled = CapsLockOverlayRenderer.Render(1.5, lightTheme: false);

        Assert.True(standard.Width > 0 && standard.Height > 0);
        Assert.True(scaled.Width > standard.Width);
        Assert.True(scaled.Height > standard.Height);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenderedBitmapHasOpaqueBadgeAndTransparentOuterCorners(bool lightTheme)
    {
        using var bitmap = CapsLockOverlayRenderer.Render(1.0, lightTheme);

        // Rounded outer corner pixel should remain transparent.
        Assert.Equal(0, bitmap.GetPixel(0, 0).A);
        // Center area of the badge should be substantially opaque.
        Assert.True(bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2).A >= 200);
    }

    [Fact]
    public void CalculatePositionPlacesBadgeInEachOfTheFourCorners()
    {
        var workArea = new Win32Native.Rect { Left = 0, Top = 0, Right = 1920, Bottom = 1032 };
        const int width = 64;
        const int height = 30;
        const double scale = 1.0;
        var margin = (int)CapsLockOverlayRenderer.MarginAtDefaultDpi;

        Assert.Equal(
            (1920 - width - margin, margin),
            CapsLockOverlayRenderer.CalculatePosition(workArea, width, height, CapsLockOverlayCorner.TopRight, scale));
        Assert.Equal(
            (margin, margin),
            CapsLockOverlayRenderer.CalculatePosition(workArea, width, height, CapsLockOverlayCorner.TopLeft, scale));
        Assert.Equal(
            (1920 - width - margin, 1032 - height - margin),
            CapsLockOverlayRenderer.CalculatePosition(workArea, width, height, CapsLockOverlayCorner.BottomRight, scale));
        Assert.Equal(
            (margin, 1032 - height - margin),
            CapsLockOverlayRenderer.CalculatePosition(workArea, width, height, CapsLockOverlayCorner.BottomLeft, scale));
    }

    [Fact]
    public void CalculatePositionRespectsWorkAreaOffsetsAndDpiScale()
    {
        var workArea = new Win32Native.Rect { Left = 80, Top = 40, Right = 2000, Bottom = 1100 };
        var (x, y) = CapsLockOverlayRenderer.CalculatePosition(
            workArea, width: 96, height: 44, CapsLockOverlayCorner.TopLeft, scale: 1.5);

        Assert.Equal(80 + 24, x);
        Assert.Equal(40 + 24, y);
    }
}
