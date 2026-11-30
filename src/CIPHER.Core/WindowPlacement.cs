namespace CIPHER.Core;

/// <summary>Logical screen work-area rectangle in WPF device-independent pixels (96 DPI).</summary>
public readonly record struct WorkAreaBounds(double Left, double Top, double Width, double Height);

/// <summary>Calculated Dynamic Island window bounds in WPF device-independent pixels (96 DPI).</summary>
public readonly record struct WindowRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>
/// Deterministic multi-DPI and multi-monitor layout geometry for CIPHER's floating Dynamic
/// Island window. Works in WPF device-independent pixels (DIPs) across 100%, 125%, 150%,
/// 175%, and 200% scaling as well as secondary displays with negative or offset origins.
/// </summary>
public static class IslandWindowPlacement
{
    public const double DefaultWidth = 780;
    public const double MinIslandWidth = 520;
    public const double CollapsedHeight = 86;
    public const double ExpandedHeight = 560;
    public const double SettingsOpenHeight = 650;
    public const double EdgeMargin = 12;

    /// <summary>
    /// Computes physical-to-DIP work area when given raw pixel bounds and a DPI scale factor,
    /// so multi-DPI placement can be verified deterministically in automated tests.
    /// </summary>
    public static WorkAreaBounds FromPhysicalPixels(
        int pixelLeft,
        int pixelTop,
        int pixelWidth,
        int pixelHeight,
        double dpiScale)
    {
        var safeScale = dpiScale <= 0 ? 1.0 : dpiScale;
        return new WorkAreaBounds(
            pixelLeft / safeScale,
            pixelTop / safeScale,
            pixelWidth / safeScale,
            pixelHeight / safeScale);
    }

    /// <summary>Calculates top-centered bounds that never clip outside <paramref name="workArea"/>.</summary>
    public static WindowRect CalculateTopCenter(
        WorkAreaBounds workArea,
        bool isExpanded,
        bool isSettingsOpen)
    {
        var desiredHeight = !isExpanded
            ? CollapsedHeight
            : isSettingsOpen
                ? SettingsOpenHeight
                : ExpandedHeight;

        var maxAvailableWidth = Math.Max(320, workArea.Width - (EdgeMargin * 2));
        var effectiveMinWidth = Math.Min(MinIslandWidth, maxAvailableWidth);
        var width = Math.Clamp(DefaultWidth, effectiveMinWidth, maxAvailableWidth);

        var maxAvailableHeight = Math.Max(CollapsedHeight, workArea.Height - (EdgeMargin * 2));
        var height = Math.Clamp(desiredHeight, CollapsedHeight, maxAvailableHeight);

        var left = workArea.Left + ((workArea.Width - width) / 2.0);
        var top = workArea.Top + EdgeMargin;

        return ClampToWorkArea(new WindowRect(left, top, width, height), workArea);
    }

    /// <summary>
    /// Clamps arbitrary window bounds (e.g. after user drag or monitor/DPI hot-plug) so the
    /// Dynamic Island remains fully visible inside <paramref name="workArea"/>.
    /// </summary>
    public static WindowRect ClampToWorkArea(WindowRect bounds, WorkAreaBounds workArea)
    {
        var maxWidth = Math.Max(320, workArea.Width - (EdgeMargin * 2));
        var maxHeight = Math.Max(CollapsedHeight, workArea.Height - (EdgeMargin * 2));
        var width = Math.Min(bounds.Width, maxWidth);
        var height = Math.Min(bounds.Height, maxHeight);

        var minLeft = workArea.Left + EdgeMargin;
        var maxLeft = Math.Max(minLeft, workArea.Left + workArea.Width - width - EdgeMargin);
        var left = Math.Clamp(bounds.Left, minLeft, maxLeft);

        var minTop = workArea.Top + EdgeMargin;
        var maxTop = Math.Max(minTop, workArea.Top + workArea.Height - height - EdgeMargin);
        var top = Math.Clamp(bounds.Top, minTop, maxTop);

        return new WindowRect(
            Math.Round(left, 2),
            Math.Round(top, 2),
            Math.Round(width, 2),
            Math.Round(height, 2));
    }
}
