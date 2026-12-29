// WGestures Next — Added 2026-12-29: Per-Monitor V2 DPI query and scaling helpers.
// Licensed under GNU GPL v2.0 (see LICENSE).

using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Win32;

namespace WGestures.Common.OsSpecific.Windows
{
    /// <summary>
    /// Per-Monitor DPI query helper with safe fallbacks for older Windows versions and error conditions.
    /// </summary>
    public static class DpiHelper
    {
        public const int StandardDpi = 96;
        public const float MinDpiFactor = 0.5f;
        public const float MaxDpiFactor = 5.0f;

        private const int MONITOR_DEFAULTTONEAREST = 2;

        private enum MonitorDpiType
        {
            EffectiveDpi = 0,
            AngularDpi = 1,
            RawDpi = 2
        }

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(
            IntPtr hmonitor,
            MonitorDpiType dpiType,
            out uint dpiX,
            out uint dpiY);

        /// <summary>
        /// Gets the effective DPI for a given monitor handle, falling back to system DPI or 96 DPI.
        /// </summary>
        public static int GetDpiForMonitor(IntPtr hMonitor)
        {
            if (hMonitor != IntPtr.Zero)
            {
                try
                {
                    uint dpiX;
                    uint dpiY;
                    int hr = GetDpiForMonitor(hMonitor, MonitorDpiType.EffectiveDpi, out dpiX, out dpiY);
                    if (hr == 0 && dpiX > 0)
                    {
                        return (int)dpiX;
                    }
                }
                catch (DllNotFoundException)
                {
                    // Windows 7 / older OS without shcore.dll
                }
                catch (EntryPointNotFoundException)
                {
                    // Older shcore.dll without GetDpiForMonitor
                }
                catch (Exception)
                {
                    // Fallback safely
                }
            }

            return GetSystemDpiFallback();
        }

        /// <summary>
        /// Gets the effective DPI of the monitor containing (or nearest to) the specified screen point.
        /// </summary>
        public static int GetDpiForPoint(Point point)
        {
            try
            {
                IntPtr hMonitor = User32.MonitorFromPoint(new User32.POINT(point.X, point.Y), MONITOR_DEFAULTTONEAREST);
                return GetDpiForMonitor(hMonitor);
            }
            catch (Exception)
            {
                return GetSystemDpiFallback();
            }
        }

        /// <summary>
        /// Gets the effective DPI of the monitor containing (or nearest to) the specified window handle.
        /// </summary>
        public static int GetDpiForWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero)
            {
                return GetSystemDpiFallback();
            }

            try
            {
                IntPtr hMonitor = User32.MonitorFromWindow(new HandleRef(null, hWnd), MONITOR_DEFAULTTONEAREST);
                return GetDpiForMonitor(hMonitor);
            }
            catch (Exception)
            {
                return GetSystemDpiFallback();
            }
        }

        /// <summary>
        /// Gets the clamped DPI scale factor (relative to 96 DPI) for the monitor at the specified screen point.
        /// </summary>
        public static float GetDpiFactorForPoint(Point point)
        {
            return CalculateDpiFactor(GetDpiForPoint(point));
        }

        /// <summary>
        /// Gets the clamped DPI scale factor (relative to 96 DPI) for the monitor containing the specified window.
        /// </summary>
        public static float GetDpiFactorForWindow(IntPtr hWnd)
        {
            return CalculateDpiFactor(GetDpiForWindow(hWnd));
        }

        /// <summary>
        /// Gets the clamped DPI scale factor for the primary monitor.
        /// </summary>
        public static float GetPrimaryDpiFactor()
        {
            return GetDpiFactorForPoint(Point.Empty);
        }

        /// <summary>
        /// Pure calculation of clamped DPI scale factor from a raw DPI integer value.
        /// Non-positive values fall back to 1.0f (96 DPI).
        /// </summary>
        public static float CalculateDpiFactor(int dpi)
        {
            if (dpi <= 0)
            {
                return 1.0f;
            }

            return ClampDpiFactor(dpi / (float)StandardDpi);
        }

        /// <summary>
        /// Pure clamping of a DPI scale factor, guarding against NaN, Infinity, non-positive, and extreme values.
        /// </summary>
        public static float ClampDpiFactor(float dpiFactor)
        {
            if (float.IsNaN(dpiFactor) || float.IsInfinity(dpiFactor) || dpiFactor <= 0f)
            {
                return 1.0f;
            }

            if (dpiFactor < MinDpiFactor)
            {
                return MinDpiFactor;
            }

            if (dpiFactor > MaxDpiFactor)
            {
                return MaxDpiFactor;
            }

            return dpiFactor;
        }

        /// <summary>
        /// Pure testable resolver: tries monitorDpiProvider, falls back to fallbackDpiProvider, then StandardDpi.
        /// </summary>
        public static float ResolveDpiFactor(Func<int> monitorDpiProvider, Func<int> fallbackDpiProvider = null)
        {
            int dpi = TryInvokeDpiProvider(monitorDpiProvider);
            if (dpi <= 0 && fallbackDpiProvider != null)
            {
                dpi = TryInvokeDpiProvider(fallbackDpiProvider);
            }

            return dpi > 0 ? CalculateDpiFactor(dpi) : 1.0f;
        }

        /// <summary>
        /// Scales a 96-DPI logical integer value by the clamped DPI factor, enforcing a lower bound.
        /// </summary>
        public static int ScaleByDpi(int logicalValueAt96Dpi, float dpiFactor, int minValue = 1)
        {
            var scaled = (int)Math.Round(logicalValueAt96Dpi * ClampDpiFactor(dpiFactor));
            return scaled < minValue ? minValue : scaled;
        }

        /// <summary>
        /// Scales a 96-DPI logical floating-point value by the clamped DPI factor, enforcing a lower bound.
        /// </summary>
        public static float ScaleByDpi(float logicalValueAt96Dpi, float dpiFactor, float minValue = 0f)
        {
            var scaled = logicalValueAt96Dpi * ClampDpiFactor(dpiFactor);
            return scaled < minValue ? minValue : scaled;
        }

        private static int TryInvokeDpiProvider(Func<int> provider)
        {
            if (provider == null) return 0;

            try
            {
                return provider();
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static int GetSystemDpiFallback()
        {
            try
            {
                int dpi = Native.GetScreenDpi();
                return dpi > 0 ? dpi : StandardDpi;
            }
            catch (Exception)
            {
                return StandardDpi;
            }
        }
    }
}
