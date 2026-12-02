using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace CIPHER.Actions;

/// <summary>
/// Native Windows PC health, resource, hung-window, disk, power, network, and Event Log
/// diagnostics backed directly by <c>kernel32.dll</c>, <c>user32.dll</c>, and OS telemetry APIs.
/// </summary>
public sealed class SystemDiagnosticsService
{
    public sealed record NativeWindowSnapshot(
        IntPtr Handle,
        string Title,
        string ProcessName,
        int ProcessId,
        bool IsForeground,
        bool IsHung,
        bool IsMinimized);

    public sealed record ProcessResourceSnapshot(
        string ProcessName,
        int ProcessId,
        double WorkingSetMiB,
        double CpuSeconds,
        bool Responding);

    public sealed record SystemHealthSnapshot(
        double CpuPercent,
        uint MemoryLoadPercent,
        double AvailableRamGiB,
        double TotalRamGiB,
        string PowerSummary,
        int ActiveNetworkAdapters,
        IReadOnlyList<string> DriveSummaries,
        IReadOnlyList<NativeWindowSnapshot> HungWindows,
        IReadOnlyList<ProcessResourceSnapshot> TopProcesses,
        IReadOnlyList<string> RecentEventErrors,
        IReadOnlyList<string> Warnings);

    public IReadOnlyList<NativeWindowSnapshot> EnumerateVisibleWindows()
    {
        var foreground = GetForegroundWindow();
        var results = new List<NativeWindowSnapshot>();

        EnumWindows((hwnd, lParam) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            var length = GetWindowTextLengthW(hwnd);
            if (length <= 0)
            {
                return true;
            }

            var sb = new StringBuilder(length + 1);
            _ = GetWindowTextW(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0 || string.Equals(title, "Program Manager", StringComparison.Ordinal))
            {
                return true;
            }

            _ = GetWindowThreadProcessId(hwnd, out var pid);
            var procName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch
            {
                // Process exited or protected.
            }

            results.Add(new NativeWindowSnapshot(
                hwnd,
                title,
                procName,
                (int)pid,
                IsForeground: hwnd == foreground,
                IsHung: IsHungAppWindow(hwnd),
                IsMinimized: IsIconic(hwnd)));
            return true;
        }, IntPtr.Zero);

        return results;
    }

    public IReadOnlyList<ProcessResourceSnapshot> GetTopResourceProcesses(int count = 8)
    {
        var list = new List<ProcessResourceSnapshot>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var ramMiB = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);
                double cpuSeconds = 0;
                try
                {
                    cpuSeconds = Math.Round(proc.TotalProcessorTime.TotalSeconds, 1);
                }
                catch
                {
                    // Elevated/system processes deny CPU time queries from standard integrity.
                }

                var responding = true;
                try
                {
                    responding = proc.Responding;
                }
                catch
                {
                    // Ignore.
                }

                list.Add(new ProcessResourceSnapshot(
                    proc.ProcessName,
                    proc.Id,
                    ramMiB,
                    cpuSeconds,
                    responding));
            }
            catch
            {
                // Process exited during enumeration.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return list
            .OrderByDescending(p => p.WorkingSetMiB)
            .ThenByDescending(p => p.CpuSeconds)
            .Take(count)
            .ToList();
    }

    public SystemHealthSnapshot CaptureHealthSnapshot(bool includeEventLogs = true)
    {
        var warnings = new List<string>();

        // 1. CPU load via GetSystemTimes over 180 ms.
        var cpuPercent = SampleCpuPercent(180);
        if (cpuPercent >= 90.0)
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"High CPU usage ({cpuPercent:F1}%)."));
        }

        // 2. Physical memory via GlobalMemoryStatusEx.
        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        uint memLoad = 0;
        double availGiB = 0;
        double totalGiB = 0;
        if (GlobalMemoryStatusEx(ref mem))
        {
            memLoad = mem.dwMemoryLoad;
            availGiB = Math.Round(mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0), 2);
            totalGiB = Math.Round(mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 2);
            if (memLoad >= 88)
            {
                warnings.Add(string.Create(CultureInfo.InvariantCulture, $"High RAM pressure ({memLoad}% used; {availGiB:F2} GiB free)."));
            }
        }

        // 3. Disk space across ready fixed volumes.
        var driveSummaries = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                {
                    continue;
                }

                var freeGiB = Math.Round(drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                var totalDriveGiB = Math.Round(drive.TotalSize / (1024.0 * 1024.0 * 1024.0), 1);
                var pctFree = drive.TotalSize > 0
                    ? Math.Round((drive.AvailableFreeSpace * 100.0) / drive.TotalSize, 1)
                    : 100.0;
                driveSummaries.Add(string.Create(CultureInfo.InvariantCulture, $"{drive.Name.TrimEnd('\\')} {freeGiB:F1}/{totalDriveGiB:F1} GiB free ({pctFree:F1}%)"));
                if (freeGiB < 5.0 || pctFree < 8.0)
                {
                    warnings.Add(string.Create(CultureInfo.InvariantCulture, $"Low disk space on {drive.Name.TrimEnd('\\')} ({freeGiB:F1} GiB / {pctFree:F1}% free)."));
                }
            }
            catch
            {
                // Skip inaccessible drives.
            }
        }

        // 4. Hung / unresponsive visible windows via IsHungAppWindow.
        var visibleWindows = EnumerateVisibleWindows();
        var hungWindows = visibleWindows.Where(w => w.IsHung).ToList();
        foreach (var hung in hungWindows)
        {
            warnings.Add($"Unresponsive window: '{hung.Title}' ({hung.ProcessName}, PID {hung.ProcessId}).");
        }

        // 5. Power & battery status via GetSystemPowerStatus.
        var powerSummary = ReadPowerSummary(warnings);

        // 6. Active network interfaces.
        var activeAdapters = 0;
        try
        {
            activeAdapters = NetworkInterface.GetAllNetworkInterfaces()
                .Count(nic =>
                    nic.OperationalStatus == OperationalStatus.Up &&
                    nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                    nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel);
        }
        catch
        {
            // Ignore restricted network query errors.
        }

        // 7. Top resource consumers + recent Event Log errors.
        var topProcesses = GetTopResourceProcesses(5);
        var recentErrors = includeEventLogs ? QueryRecentEventLogErrors(maxEvents: 4) : Array.Empty<string>();

        return new SystemHealthSnapshot(
            CpuPercent: cpuPercent,
            MemoryLoadPercent: memLoad,
            AvailableRamGiB: availGiB,
            TotalRamGiB: totalGiB,
            PowerSummary: powerSummary,
            ActiveNetworkAdapters: activeAdapters,
            DriveSummaries: driveSummaries,
            HungWindows: hungWindows,
            TopProcesses: topProcesses,
            RecentEventErrors: recentErrors,
            Warnings: warnings);
    }

    public (bool Terminated, bool FoundButResponsive, string Message) TerminateFrozenApplication(string query)
    {
        var currentPid = Environment.ProcessId;
        var normalized = query.Trim().ToLowerInvariant();

        var windows = EnumerateVisibleWindows()
            .Where(w => !(w.ProcessId == currentPid && string.Equals(w.Title, "CIPHER", StringComparison.OrdinalIgnoreCase)) &&
                        (w.Title.Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
                         w.ProcessName.Contains(normalized, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var hungWindow = windows.FirstOrDefault(w => w.IsHung);
        if (hungWindow is not null)
        {
            if (hungWindow.ProcessId == currentPid)
            {
                return (false, false, "CIPHER will not terminate its own host process.");
            }

            try
            {
                using var proc = Process.GetProcessById(hungWindow.ProcessId);
                proc.Kill(entireProcessTree: false);
                var exited = proc.WaitForExit(3000);
                return (
                    exited,
                    false,
                    exited
                        ? $"Terminated unresponsive application '{hungWindow.Title}' (PID {hungWindow.ProcessId}) and verified exit."
                        : $"Sent termination signal to unresponsive application '{hungWindow.Title}' (PID {hungWindow.ProcessId}).");
            }
            catch (Exception ex)
            {
                return (false, false, $"Could not terminate '{hungWindow.Title}': {ex.Message}");
            }
        }

        // Also check processes directly for Responding == false.
        var matchingProcs = Process.GetProcesses()
            .Where(p =>
            {
                try
                {
                    return p.Id != currentPid &&
                           p.ProcessName.Contains(normalized, StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    return false;
                }
            })
            .ToList();

        try
        {
            foreach (var proc in matchingProcs)
            {
                var isResponding = true;
                try
                {
                    isResponding = proc.Responding;
                }
                catch
                {
                    continue;
                }

                if (!isResponding)
                {
                    var name = proc.ProcessName;
                    var pid = proc.Id;
                    proc.Kill(entireProcessTree: false);
                    var exited = proc.WaitForExit(3000);
                    return (exited, false, $"Terminated frozen process '{name}' (PID {pid}).");
                }
            }

            if (windows.Count > 0 || matchingProcs.Count > 0)
            {
                return (
                    false,
                    true,
                    $"'{query}' is currently responding normally, so CIPHER refused to force-kill it (use 'close {query}' for a safe graceful close).");
            }

            return (false, false, $"No running window or process matching '{query}' was found.");
        }
        finally
        {
            foreach (var proc in matchingProcs)
            {
                proc.Dispose();
            }
        }
    }

    private static double SampleCpuPercent(int delayMs)
    {
        if (!GetSystemTimes(out var idle1, out var kernel1, out var user1))
        {
            return 0;
        }

        Thread.Sleep(delayMs);
        if (!GetSystemTimes(out var idle2, out var kernel2, out var user2))
        {
            return 0;
        }

        var idleDelta = FileTimeToUInt64(idle2) - FileTimeToUInt64(idle1);
        var kernelDelta = FileTimeToUInt64(kernel2) - FileTimeToUInt64(kernel1);
        var userDelta = FileTimeToUInt64(user2) - FileTimeToUInt64(user1);
        var totalSystem = kernelDelta + userDelta;
        if (totalSystem == 0 || totalSystem < idleDelta)
        {
            return 0;
        }

        return Math.Round(((totalSystem - idleDelta) * 100.0) / totalSystem, 1);
    }

    private static string ReadPowerSummary(List<string> warnings)
    {
        if (!GetSystemPowerStatus(out var power))
        {
            return "Unknown power state";
        }

        if ((power.BatteryFlag & 128) != 0 || power.BatteryLifePercent == 255)
        {
            return "AC desktop power (no battery)";
        }

        var acText = power.ACLineStatus == 1 ? "Charging/AC" : "On battery";
        if (power.ACLineStatus == 0 && power.BatteryLifePercent <= 15)
        {
            warnings.Add($"Low battery ({power.BatteryLifePercent}% remaining on battery power).");
        }

        return $"{power.BatteryLifePercent}% ({acText})";
    }

    private static IReadOnlyList<string> QueryRecentEventLogErrors(int maxEvents)
    {
        var items = new List<string>();
        const string xPath = "*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 86400000]]]";

        foreach (var logName in new[] { "Application", "System" })
        {
            try
            {
                var query = new EventLogQuery(logName, PathType.LogName, xPath)
                {
                    ReverseDirection = true
                };
                using var reader = new EventLogReader(query);
                var readForLog = 0;
                while (readForLog < 2 && items.Count < maxEvents)
                {
                    using var record = reader.ReadEvent();
                    if (record is null)
                    {
                        break;
                    }

                    var provider = record.ProviderName ?? logName;
                    var time = record.TimeCreated?.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) ?? "recent";
                    string desc;
                    try
                    {
                        desc = (record.FormatDescription() ?? string.Empty)
                            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .FirstOrDefault() ?? $"Event ID {record.Id}";
                    }
                    catch
                    {
                        desc = $"Event ID {record.Id}";
                    }

                    if (desc.Length > 110)
                    {
                        desc = desc[..110] + "…";
                    }

                    items.Add($"[{logName} {time}] {provider}: {desc}");
                    readForLog++;
                }
            }
            catch
            {
                // Standard users or stripped containers may restrict certain channels; never fail health check.
            }
        }

        return items;
    }

    private static ulong FileTimeToUInt64(FileTime ft)
        => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime lpIdleTime, out FileTime lpKernelTime, out FileTime lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsHungAppWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
