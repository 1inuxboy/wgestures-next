using System;
using System.Drawing;
using WGestures.Common.OsSpecific.Windows;
using WGestures.Core.Impl.Windows;
using WGestures.View.Impl.Windows;
using Xunit;

namespace WGestures.Tests
{
    public class PerMonitorDpiTests
    {
        [Theory]
        [InlineData(96, 1.0f)]
        [InlineData(120, 1.25f)]
        [InlineData(144, 1.5f)]
        [InlineData(192, 2.0f)]
        [InlineData(240, 2.5f)]
        public void CalculateDpiFactor_ReturnsExpectedScaleForStandardDpis(int dpi, float expected)
        {
            Assert.Equal(expected, DpiHelper.CalculateDpiFactor(dpi), 3);
        }

        [Theory]
        [InlineData(0, 1.0f)]
        [InlineData(-96, 1.0f)]
        [InlineData(24, DpiHelper.MinDpiFactor)]
        [InlineData(960, DpiHelper.MaxDpiFactor)]
        public void CalculateDpiFactor_ClampsAndFallsBackOnAbnormalDpiValues(int dpi, float expected)
        {
            Assert.Equal(expected, DpiHelper.CalculateDpiFactor(dpi), 3);
        }

        [Theory]
        [InlineData(float.NaN, 1.0f)]
        [InlineData(float.PositiveInfinity, 1.0f)]
        [InlineData(float.NegativeInfinity, 1.0f)]
        [InlineData(0f, 1.0f)]
        [InlineData(-2.0f, 1.0f)]
        [InlineData(0.1f, DpiHelper.MinDpiFactor)]
        [InlineData(10.0f, DpiHelper.MaxDpiFactor)]
        [InlineData(1.5f, 1.5f)]
        public void ClampDpiFactor_HandlesInvalidAndOutOfRangeValues(float input, float expected)
        {
            Assert.Equal(expected, DpiHelper.ClampDpiFactor(input), 3);
        }

        [Fact]
        public void ResolveDpiFactor_UsesMonitorProviderAndFallsBackSafely()
        {
            // Primary monitor 150% (144 DPI), secondary monitor 100% (96 DPI)
            Assert.Equal(1.5f, DpiHelper.ResolveDpiFactor(() => 144, () => 96), 3);
            Assert.Equal(1.0f, DpiHelper.ResolveDpiFactor(() => 96, () => 144), 3);

            // Monitor API unavailable (e.g. Win7 without shcore.dll) -> fallback to system DPI
            Assert.Equal(1.25f, DpiHelper.ResolveDpiFactor(
                () => throw new DllNotFoundException("shcore.dll"),
                () => 120), 3);

            // Monitor provider returns 0 -> fallback to system DPI
            Assert.Equal(1.5f, DpiHelper.ResolveDpiFactor(() => 0, () => 144), 3);

            // Both providers fail -> safe 1.0f (96 DPI)
            Assert.Equal(1.0f, DpiHelper.ResolveDpiFactor(
                () => throw new EntryPointNotFoundException(),
                () => -1), 3);
        }

        [Fact]
        public void ScaleByDpi_ScalesLogicalValuesAcrossMixedDpiMonitors()
        {
            Assert.Equal(10, DpiHelper.ScaleByDpi(10, 1.0f));
            Assert.Equal(15, DpiHelper.ScaleByDpi(10, 1.5f));
            Assert.Equal(20, DpiHelper.ScaleByDpi(10, 2.0f));
            Assert.Equal(3, DpiHelper.ScaleByDpi(1, 0.5f, minValue: 3));
            Assert.Equal(10, DpiHelper.ScaleByDpi(10, float.NaN));
        }

        [Fact]
        public void TrackerThresholds_ScaleConsistentlyAcrossMixedDpiScreens()
        {
            // InitialValidMove configured as 4 (logical px at 96 DPI)
            Assert.Equal(4, Win32MousePathTracker2.CalculateInitialValidMove(4, 1.0f));
            Assert.Equal(6, Win32MousePathTracker2.CalculateInitialValidMove(4, 1.5f));
            Assert.Equal(8, Win32MousePathTracker2.CalculateInitialValidMove(4, 2.0f));
            Assert.Equal(0, Win32MousePathTracker2.CalculateInitialValidMove(0, 1.5f));
            Assert.Equal(0, Win32MousePathTracker2.CalculateInitialValidMove(-5, 1.5f));

            // EffectiveMove across mixed monitors:
            // Secondary 1920x1080 @ 100% -> 48px; Primary 2560x1440 @ 150% -> 64px; 4K 3840x2160 @ 200% -> 96px
            Assert.Equal(48, Win32MousePathTracker2.CalculateEffectiveMove(1920, 1.0f, stepSize: 3));
            Assert.Equal(64, Win32MousePathTracker2.CalculateEffectiveMove(2560, 1.5f, stepSize: 3));
            Assert.Equal(96, Win32MousePathTracker2.CalculateEffectiveMove(3840, 2.0f, stepSize: 3));

            // Portrait 1080px monitor @ 200% DPI: DPI floor (40px) beats width-based (27px)
            Assert.Equal(40, Win32MousePathTracker2.CalculateEffectiveMove(1080, 2.0f, stepSize: 3));

            // Invalid/zero screen width never falls below stepSize
            Assert.True(Win32MousePathTracker2.CalculateEffectiveMove(0, 1.0f, stepSize: 5) >= 5);
            Assert.True(Win32MousePathTracker2.CalculateEffectiveMove(100, float.NaN, stepSize: 25) >= 25);
        }

        [Fact]
        public void GestureViewMetrics_ScaleStrokeAndLabelFontByMonitorDpi()
        {
            Assert.Equal(3.0f, CanvasWindowGestureView.CalculateStrokeWidthBase(1.0f), 3);
            Assert.Equal(4.0f, CanvasWindowGestureView.CalculateStrokeWidthBase(1.5f), 3);
            Assert.Equal(5.0f, CanvasWindowGestureView.CalculateStrokeWidthBase(2.0f), 3);
            Assert.Equal(3.0f, CanvasWindowGestureView.CalculateStrokeWidthBase(-1.0f), 3);

            Assert.Equal(40.0f, CanvasWindowGestureView.CalculateLabelFontSize(40.0f, 1.0f), 3);
            Assert.Equal(60.0f, CanvasWindowGestureView.CalculateLabelFontSize(40.0f, 1.5f), 3);
            Assert.Equal(80.0f, CanvasWindowGestureView.CalculateLabelFontSize(40.0f, 2.0f), 3);

            // Mixed DPI label position: 150% primary vs 100% secondary keeps label inside each monitor's working area
            var primaryBounds = new Rectangle(0, 0, 2560, 1440);
            var primaryWork = new Rectangle(0, 0, 2560, 1380);
            var secondaryBounds = new Rectangle(2560, 0, 1920, 1080);
            var secondaryWork = new Rectangle(2560, 0, 1920, 1040);

            var primaryPos = CanvasWindowGestureView.CalculateLabelPosition(primaryBounds, primaryWork, new SizeF(300f, 90f), 1.5f);
            var secondaryPos = CanvasWindowGestureView.CalculateLabelPosition(secondaryBounds, secondaryWork, new SizeF(200f, 60f), 1.0f);

            Assert.InRange(primaryPos.X, 0f, 2560f - 300f);
            Assert.InRange(primaryPos.Y, 0f, 1380f - 90f);
            Assert.InRange(secondaryPos.X, 0f, 1920f - 200f);
            Assert.InRange(secondaryPos.Y, 0f, 1040f - 60f);
        }

        [Fact]
        public void ScreenEdgeDetector_CalculateDistToEdge_UsesLocalHeightForVerticallyStackedMonitors()
        {
            // Secondary monitor stacked below primary (Y = 1440..2520, Height = 1080)
            var lowerMonitor = new Rectangle(0, 1440, 1920, 1080);
            // Cursor 30px above bottom edge in screen-local coordinates (local Y = 1050)
            var localNearBottom = new Point(500, 1050);
            Assert.Equal(30, EdgeInteractDetector.CalculateDistToEdge(
                WGestures.Core.ScreenEdge.Bottom,
                localNearBottom,
                lowerMonitor));

            // Secondary monitor stacked above primary (Y = -1080..0, Height = 1080)
            var upperMonitor = new Rectangle(0, -1080, 1920, 1080);
            Assert.Equal(30, EdgeInteractDetector.CalculateDistToEdge(
                WGestures.Core.ScreenEdge.Bottom,
                localNearBottom,
                upperMonitor));

            Assert.Equal(20, EdgeInteractDetector.CalculateDistToEdge(WGestures.Core.ScreenEdge.Left, new Point(20, 500), lowerMonitor));
            Assert.Equal(25, EdgeInteractDetector.CalculateDistToEdge(WGestures.Core.ScreenEdge.Right, new Point(1895, 500), lowerMonitor));
            Assert.Equal(15, EdgeInteractDetector.CalculateDistToEdge(WGestures.Core.ScreenEdge.Top, new Point(500, 15), lowerMonitor));
        }

        [Fact]
        public void DiBitmap_DisposeIsIdempotentAndZeroesHandle()
        {
            var bmp = new DiBitmap(new Size(16, 16));
            Assert.NotEqual(IntPtr.Zero, bmp.HBitmap);

            bmp.Dispose();
            Assert.Equal(IntPtr.Zero, bmp.HBitmap);

            // Second Dispose and EndDraw after Dispose must be safe no-ops
            bmp.Dispose();
            bmp.EndDraw();
            Assert.Equal(IntPtr.Zero, bmp.HBitmap);
        }
    }
}
