using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace CIPHER.Vision;

/// <summary>
/// Captures a target window's rendered pixels in memory (never touching disk and never
/// interacting with secure desktops). Used lazily when UI Automation exposes no readable
/// text pattern on a custom-rendered window.
/// </summary>
public static class WindowBitmapCapture
{
    private const uint PwRenderFullContent = 0x00000002;
    private const int Srccopy = 0x00CC0020;
    private const int MaxDimension = 4096;

    public static byte[]? CapturePngBytes(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !IsWindow(windowHandle))
        {
            return null;
        }

        if (!GetWindowRect(windowHandle, out var rect))
        {
            return null;
        }

        var rawWidth = rect.Right - rect.Left;
        var rawHeight = rect.Bottom - rect.Top;
        if (rawWidth <= 4 || rawHeight <= 4)
        {
            return null;
        }

        var width = Math.Min(rawWidth, MaxDimension);
        var height = Math.Min(rawHeight, MaxDimension);

        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);

        // Strategy 1: DWM / full-content PrintWindow (captures hardware-accelerated and occluded windows).
        var captured = TryPrintWindow(windowHandle, bitmap, PwRenderFullContent) && HasDistinctPixels(bitmap);

        // Strategy 2: Classic WM_PRINT PrintWindow (reliable in non-interactive / GDI windows).
        if (!captured)
        {
            captured = TryPrintWindow(windowHandle, bitmap, 0) && HasDistinctPixels(bitmap);
        }

        // Strategy 3: Window DC BitBlt fallback.
        if (!captured)
        {
            captured = TryBitBltWindow(windowHandle, bitmap, width, height) && HasDistinctPixels(bitmap);
        }

        if (!captured)
        {
            return null;
        }

        using var memory = new MemoryStream();
        bitmap.Save(memory, ImageFormat.Png);
        return memory.ToArray();
    }

    private static bool TryPrintWindow(IntPtr windowHandle, Bitmap destination, uint flags)
    {
        using var graphics = Graphics.FromImage(destination);
        graphics.Clear(Color.White);
        var hdc = graphics.GetHdc();
        try
        {
            return PrintWindow(windowHandle, hdc, flags);
        }
        finally
        {
            graphics.ReleaseHdc(hdc);
        }
    }

    private static bool TryBitBltWindow(IntPtr windowHandle, Bitmap destination, int width, int height)
    {
        var windowDc = GetWindowDC(windowHandle);
        if (windowDc == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            using var graphics = Graphics.FromImage(destination);
            var destDc = graphics.GetHdc();
            try
            {
                return BitBlt(destDc, 0, 0, width, height, windowDc, 0, 0, Srccopy);
            }
            finally
            {
                graphics.ReleaseHdc(destDc);
            }
        }
        finally
        {
            _ = ReleaseDC(windowHandle, windowDc);
        }
    }

    private static bool HasDistinctPixels(Bitmap bitmap)
    {
        var stepX = Math.Max(1, bitmap.Width / 12);
        var stepY = Math.Max(1, bitmap.Height / 12);
        int? firstRgb = null;

        for (var y = stepY / 2; y < bitmap.Height; y += stepY)
        {
            for (var x = stepX / 2; x < bitmap.Width; x += stepX)
            {
                var rgb = bitmap.GetPixel(x, y).ToArgb() & 0x00FFFFFF;
                if (firstRgb is null)
                {
                    firstRgb = rgb;
                }
                else if (rgb != firstRgb.Value)
                {
                    return true;
                }
            }
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        IntPtr hdcDest,
        int nXDest,
        int nYDest,
        int nWidth,
        int nHeight,
        IntPtr hdcSrc,
        int nXSrc,
        int nYSrc,
        int dwRop);
}
