using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using CIPHER.Core;

namespace CIPHER.Actions;

/// <summary>
/// Native Win32 window layout (minimize, maximize, restore, snap left/right, minimize-all),
/// GDI desktop screenshot capture, STA clipboard access, workstation lock/sleep, <c>ms-settings:</c>
/// deep-links, bounded user-file search, and safe local text file reading.
/// </summary>
public sealed class NativeDesktopService
{
    private const int SwRestore = 9;
    private const int SwMinimize = 6;
    private const int SwMaximize = 3;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpShowWindow = 0x0040;
    private const uint MonitorDefaultToNearest = 2;
    private const int Srccopy = 0x00CC0020;
    private const int MaxReadTextBytes = 64 * 1024;

    private static readonly Dictionary<string, string> SettingsUris = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wifi"] = "ms-settings:network-wifi",
        ["wi-fi"] = "ms-settings:network-wifi",
        ["network"] = "ms-settings:network-status",
        ["bluetooth"] = "ms-settings:bluetooth",
        ["sound"] = "ms-settings:sound",
        ["audio"] = "ms-settings:sound",
        ["display"] = "ms-settings:display",
        ["screen"] = "ms-settings:display",
        ["night light"] = "ms-settings:nightlight",
        ["battery"] = "ms-settings:batterysaver",
        ["power"] = "ms-settings:powersleep",
        ["storage"] = "ms-settings:storagesense",
        ["windows update"] = "ms-settings:windowsupdate",
        ["update"] = "ms-settings:windowsupdate",
        ["installed apps"] = "ms-settings:appsfeatures",
        ["apps"] = "ms-settings:appsfeatures",
        ["privacy"] = "ms-settings:privacy",
        ["taskbar"] = "ms-settings:taskbar"
    };

    public (bool Success, bool Verified, string Message) ApplyWindowLayout(IntPtr hwnd, string windowTitle, string action)
    {
        if (hwnd == IntPtr.Zero)
        {
            return (false, false, "Target window handle is unavailable.");
        }

        switch (action.ToLowerInvariant())
        {
            case "minimize":
                _ = ShowWindow(hwnd, SwMinimize);
                Thread.Sleep(80);
                var minOk = IsIconic(hwnd);
                return (true, minOk, minOk ? $"Minimized '{windowTitle}' and verified." : $"Requested minimize for '{windowTitle}'.");

            case "maximize":
                _ = ShowWindow(hwnd, SwMaximize);
                Thread.Sleep(80);
                var maxOk = IsZoomed(hwnd);
                return (true, maxOk, maxOk ? $"Maximized '{windowTitle}' and verified." : $"Requested maximize for '{windowTitle}'.");

            case "restore":
                _ = ShowWindow(hwnd, SwRestore);
                Thread.Sleep(80);
                var restOk = !IsIconic(hwnd) && !IsZoomed(hwnd);
                return (true, restOk, $"Restored '{windowTitle}'.");

            case "snap-left":
            case "snap-right":
                var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
                {
                    return (false, false, $"Could not query monitor bounds for '{windowTitle}'.");
                }

                _ = ShowWindow(hwnd, SwRestore);
                Thread.Sleep(40);
                var workWidth = Math.Max(320, info.rcWork.Right - info.rcWork.Left);
                var workHeight = Math.Max(240, info.rcWork.Bottom - info.rcWork.Top);
                var halfWidth = workWidth / 2;
                var x = action == "snap-left" ? info.rcWork.Left : info.rcWork.Left + halfWidth;
                var y = info.rcWork.Top;

                var moved = SetWindowPos(hwnd, IntPtr.Zero, x, y, halfWidth, workHeight, SwpNoZOrder | SwpShowWindow);
                Thread.Sleep(60);
                var verifiedSnap = moved && GetWindowRect(hwnd, out var rectAfter) &&
                                   Math.Abs(rectAfter.Left - x) <= 24;
                var sideWord = action == "snap-left" ? "left" : "right";
                return (moved, verifiedSnap, moved
                    ? $"Snapped '{windowTitle}' to the {sideWord} half of the monitor."
                    : $"Windows refused repositioning '{windowTitle}'.");

            default:
                return (false, false, $"Unsupported window layout action '{action}'.");
        }
    }

    public int MinimizeAllExternalWindows(IReadOnlyList<SystemDiagnosticsService.NativeWindowSnapshot> windows)
    {
        var currentPid = Environment.ProcessId;
        var count = 0;
        foreach (var win in windows)
        {
            if (win.ProcessId == currentPid || win.IsMinimized)
            {
                continue;
            }

            if (ShowWindow(win.Handle, SwMinimize))
            {
                count++;
            }
        }

        return count;
    }

    public (bool Success, string Path, string Message) CaptureDesktopScreenshot(string? customPath, string workingDirectory)
    {
        string fullPath;
        if (string.IsNullOrWhiteSpace(customPath))
        {
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrWhiteSpace(pictures))
            {
                pictures = Path.GetTempPath();
            }

            var dir = Path.Combine(pictures, "CIPHER");
            Directory.CreateDirectory(dir);
            fullPath = Path.Combine(dir, $"screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        }
        else
        {
            fullPath = PathSafety.NormalizePath(customPath, workingDirectory);
            if (string.IsNullOrWhiteSpace(Path.GetExtension(fullPath)))
            {
                fullPath += ".png";
            }

            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }
        }

        var width = Math.Max(1, GetSystemMetrics(0 /* SM_CXSCREEN */));
        var height = Math.Max(1, GetSystemMetrics(1 /* SM_CYSCREEN */));

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return (false, fullPath, "Desktop device context is unavailable in this Windows session.");
        }

        var memoryDc = IntPtr.Zero;
        var hBitmap = IntPtr.Zero;
        var oldObj = IntPtr.Zero;

        try
        {
            memoryDc = CreateCompatibleDC(screenDc);
            hBitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memoryDc == IntPtr.Zero || hBitmap == IntPtr.Zero)
            {
                return (false, fullPath, "GDI bitmap allocation failed during screenshot capture.");
            }

            oldObj = SelectObject(memoryDc, hBitmap);
            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, 0, 0, Srccopy))
            {
                return (false, fullPath, "Screen BitBlt failed (secure desktop or headless session).");
            }

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var stream = File.Create(fullPath))
            {
                encoder.Save(stream);
            }

            var info = new FileInfo(fullPath);
            return info.Exists && info.Length > 0
                ? (true, fullPath, $"Saved desktop screenshot ({width}x{height}) to {fullPath}.")
                : (false, fullPath, "Screenshot file could not be verified on disk.");
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memoryDc != IntPtr.Zero)
            {
                _ = SelectObject(memoryDc, oldObj);
            }

            if (hBitmap != IntPtr.Zero)
            {
                _ = DeleteObject(hBitmap);
            }

            if (memoryDc != IntPtr.Zero)
            {
                _ = DeleteDC(memoryDc);
            }

            _ = ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public string? ReadClipboardText()
    {
        return RunOnStaThread(() => Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty);
    }

    public bool SetClipboardText(string text)
    {
        return RunOnStaThread(() =>
        {
            Clipboard.SetText(text);
            return Clipboard.ContainsText() && string.Equals(Clipboard.GetText(), text, StringComparison.Ordinal);
        });
    }

    public bool OpenSettingsSection(string section, out string uriUsed)
    {
        uriUsed = SettingsUris.TryGetValue(section.Trim(), out var mapped)
            ? mapped
            : "ms-settings:";

        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = uriUsed,
            UseShellExecute = true
        });
        return true;
    }

    public bool LockCurrentWorkstation() => LockWorkStation();

    public bool SuspendSystemToSleep() => SetSuspendState(false, false, false);

    public IReadOnlyList<string> SearchUserFiles(string query, string? explicitFolder, string workingDirectory)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitFolder))
        {
            var resolved = PathSafety.NormalizePath(explicitFolder, workingDirectory);
            if (Directory.Exists(resolved))
            {
                roots.Add(resolved);
            }
        }
        else
        {
            foreach (var folder in new[]
            {
                Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.UserProfile
            })
            {
                var path = Environment.GetFolderPath(folder);
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                if (folder == Environment.SpecialFolder.UserProfile)
                {
                    var downloads = Path.Combine(path, "Downloads");
                    if (Directory.Exists(downloads))
                    {
                        roots.Add(downloads);
                    }
                }
                else if (Directory.Exists(path))
                {
                    roots.Add(path);
                }
            }
        }

        var normalizedQuery = query.Trim().ToLowerInvariant();
        var tokens = normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matches = new List<(string Path, int Score)>();
        var scanned = 0;
        var deadline = Stopwatch.StartNew();

        var enumOpts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            MaxRecursionDepth = 5,
            AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint
        };

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*", enumOpts))
                {
                    scanned++;
                    if (scanned > 10_000 || deadline.ElapsedMilliseconds > 3_500)
                    {
                        break;
                    }

                    var name = Path.GetFileName(file).ToLowerInvariant();
                    var score = 0;
                    if (string.Equals(name, normalizedQuery, StringComparison.Ordinal))
                    {
                        score = 100;
                    }
                    else if (string.Equals(Path.GetFileNameWithoutExtension(name), normalizedQuery, StringComparison.Ordinal))
                    {
                        score = 95;
                    }
                    else if (name.Contains(normalizedQuery, StringComparison.Ordinal))
                    {
                        score = 80;
                    }
                    else if (tokens.Length > 1 && tokens.All(t => name.Contains(t, StringComparison.Ordinal)))
                    {
                        score = 70;
                    }

                    if (score > 0)
                    {
                        matches.Add((file, score));
                    }
                }
            }
            catch
            {
                // Best-effort folder traversal.
            }
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Path.Length)
            .Take(15)
            .Select(m => m.Path)
            .ToList();
    }

    public (bool Success, string Content, bool Truncated, string? ErrorCode) ReadLocalTextFile(string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            return (false, $"The file '{fullPath}' does not exist.", false, "FILE_NOT_FOUND");
        }

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var toRead = (int)Math.Min(stream.Length, MaxReadTextBytes);
        var buffer = new byte[toRead];
        var bytesRead = stream.Read(buffer, 0, toRead);

        // Reject binary files that contain raw NUL bytes in the first 4 KB.
        var probeLen = Math.Min(bytesRead, 4096);
        for (var i = 0; i < probeLen; i++)
        {
            if (buffer[i] == 0)
            {
                return (false, $"'{Path.GetFileName(fullPath)}' appears to be a binary file rather than readable text.", false, "BINARY_FILE_NOT_SUPPORTED");
            }
        }

        var text = Encoding.UTF8.GetString(buffer, 0, bytesRead);
        return (true, text, stream.Length > bytesRead, null);
    }

    private static T RunOnStaThread<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return action();
        }

        T result = default!;
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join(3000);
        if (captured is not null)
        {
            throw captured;
        }

        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, int rop);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool forceCritical,
        [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);
}
