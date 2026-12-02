using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CIPHER.Actions;

namespace CIPHER.App.Services;

/// <summary>
/// Tracks the user's last external foreground window (so deictic commands like
/// "minimize active window" or "what is on my screen" inspect the user's target app
/// rather than CIPHER's Dynamic Island) and provides opt-in background watching for
/// frozen windows and critical memory/disk pressure.
/// </summary>
public sealed class ScreenWatchService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan AlertCooldown = TimeSpan.FromMinutes(3);

    private readonly SystemDiagnosticsService _diagnostics;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _recentAlerts = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _watchCts;
    private string? _lastExternalWindowTitle;
    private string? _lastExternalProcessName;
    private bool _disposed;

    public ScreenWatchService(SystemDiagnosticsService diagnostics)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    }

    public event EventHandler<string>? ProactiveAlertRaised;

    public event EventHandler<bool>? ActiveStateChanged;

    public bool IsWatching
    {
        get
        {
            lock (_gate)
            {
                return _watchCts is not null;
            }
        }
    }

    public string? LastExternalWindowTitle
    {
        get
        {
            SampleCurrentForegroundWindow();
            lock (_gate)
            {
                return _lastExternalWindowTitle;
            }
        }
    }

    public string? LastExternalProcessName
    {
        get
        {
            SampleCurrentForegroundWindow();
            lock (_gate)
            {
                return _lastExternalProcessName;
            }
        }
    }

    /// <summary>
    /// Passively checks the current foreground window and remembers it if it belongs
    /// to an external process (not CIPHER itself).
    /// </summary>
    public void SampleCurrentForegroundWindow()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || (int)pid == Environment.ProcessId)
        {
            return;
        }

        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0)
        {
            return;
        }

        var sb = new StringBuilder(length + 1);
        _ = GetWindowTextW(hwnd, sb, sb.Capacity);
        var title = sb.ToString().Trim();
        if (title.Length == 0 || string.Equals(title, "Program Manager", StringComparison.Ordinal))
        {
            return;
        }

        var procName = string.Empty;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            procName = proc.ProcessName;
        }
        catch
        {
            // Ignore transient process exit.
        }

        lock (_gate)
        {
            _lastExternalWindowTitle = title;
            _lastExternalProcessName = procName;
        }
    }

    public (bool Success, string Message) SetActiveTracking(bool enable)
    {
        if (enable && App.IsSafeMode)
        {
            return (false, "Live screen tracking is disabled while CIPHER is running in --safe-mode.");
        }

        var changed = false;
        lock (_gate)
        {
            if (_disposed)
            {
                return (false, "ScreenWatchService has been disposed.");
            }

            if (enable)
            {
                if (_watchCts is not null)
                {
                    return (true, "Live screen and system tracking is already active.");
                }

                _watchCts = new CancellationTokenSource();
                var token = _watchCts.Token;
                _ = Task.Run(() => RunWatchLoopAsync(token), token);
                changed = true;
            }
            else
            {
                if (_watchCts is null)
                {
                    return (true, "Live screen tracking is already off.");
                }

                _watchCts.Cancel();
                _watchCts.Dispose();
                _watchCts = null;
                changed = true;
            }
        }

        if (changed)
        {
            ActiveStateChanged?.Invoke(this, enable);
        }

        return enable
            ? (true, "Live screen and PC health tracking enabled. CIPHER is monitoring active window changes, frozen apps, and critical resource pressure.")
            : (true, "Live screen tracking stopped.");
    }

    private async Task RunWatchLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                SampleCurrentForegroundWindow();
                InspectForProactiveIssues();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
    }

    private void InspectForProactiveIssues()
    {
        try
        {
            var currentPid = Environment.ProcessId;
            var windows = _diagnostics.EnumerateVisibleWindows();
            foreach (var hung in windows.Where(w => w.IsHung && w.ProcessId != currentPid))
            {
                RaiseIfCooledDown(
                    $"hung:{hung.ProcessId}",
                    $"Screen watch alert: '{hung.Title}' ({hung.ProcessName}) is not responding. Say 'close unresponsive {hung.ProcessName}' if you want me to terminate it after confirmation.");
            }

            var snapshot = _diagnostics.CaptureHealthSnapshot(includeEventLogs: false);
            if (snapshot.MemoryLoadPercent >= 93)
            {
                var culprit = snapshot.TopProcesses.FirstOrDefault();
                var culpritNote = culprit is null ? string.Empty : $" Top consumer: {culprit.ProcessName} ({culprit.WorkingSetMiB:F0} MiB).";
                RaiseIfCooledDown(
                    "ram:critical",
                    $"System watch alert: Physical RAM is at {snapshot.MemoryLoadPercent}% ({snapshot.AvailableRamGiB:F2} GiB free).{culpritNote}");
            }
        }
        catch
        {
            // Background screen watching must never fault the host app.
        }
    }

    private void RaiseIfCooledDown(string key, string message)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (_recentAlerts.TryGetValue(key, out var last) && (now - last) < AlertCooldown)
            {
                return;
            }

            _recentAlerts[key] = now;
        }

        ProactiveAlertRaised?.Invoke(this, message);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _watchCts?.Cancel();
            _watchCts?.Dispose();
            _watchCts = null;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
