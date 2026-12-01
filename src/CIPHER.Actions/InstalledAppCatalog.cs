using System.IO;
using CIPHER.Core;
using Microsoft.Win32;

namespace CIPHER.Actions;

/// <summary>
/// Discovers applications installed on the local Windows PC via the built-in catalog,
/// per-user and common Start Menu shortcuts (<c>.lnk</c>), and Windows Registry <c>App Paths</c>.
/// Results are cached in memory for 60 seconds so lookups stay sub-millisecond.
/// </summary>
public sealed class InstalledAppCatalog : IInstalledAppCatalog
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private static readonly string[] IgnoredShortcutTerms =
    {
        "uninstall", "remove ", "readme", "release notes", "documentation",
        "help", "manual", "license", "visit website", "on the web"
    };

    private static readonly HashSet<string> SensitiveAppTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "command prompt", "powershell", "pwsh", "windows powershell",
        "windowsterminal", "windows terminal", "terminal", "regedit", "registry editor",
        "taskmgr", "task manager", "mmc", "diskpart", "compmgmt", "computer management",
        "eventvwr", "services", "wsl", "bash", "git bash"
    };

    private readonly object _gate = new();
    private List<DiscoveredApplication> _cached = new();
    private DateTimeOffset _cacheExpiresUtc = DateTimeOffset.MinValue;

    public DiscoveredApplication? Resolve(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        var normalizedQuery = NormalizeName(query);
        if (normalizedQuery.Length == 0)
        {
            return null;
        }

        var apps = GetSnapshot();
        DiscoveredApplication? best = null;
        var bestScore = 0;

        foreach (var app in apps)
        {
            var score = ScoreMatch(normalizedQuery, NormalizeName(app.DisplayName), app.ProcessHint);
            if (score > bestScore)
            {
                bestScore = score;
                best = app;
            }
        }

        return bestScore >= 75 ? best : null;
    }

    public IReadOnlyList<DiscoveredApplication> Search(string? filter = null, int maxResults = 50)
    {
        var apps = GetSnapshot();
        if (string.IsNullOrWhiteSpace(filter))
        {
            return apps
                .OrderBy(app => app.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Take(maxResults)
                .ToList();
        }

        var normalizedFilter = NormalizeName(filter);
        return apps
            .Select(app => (App: app, Score: ScoreMatch(normalizedFilter, NormalizeName(app.DisplayName), app.ProcessHint)))
            .Where(entry => entry.Score >= 50)
            .OrderByDescending(entry => entry.Score)
            .ThenBy(entry => entry.App.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .Select(entry => entry.App)
            .ToList();
    }

    private List<DiscoveredApplication> GetSnapshot()
    {
        lock (_gate)
        {
            if (_cached.Count > 0 && DateTimeOffset.UtcNow < _cacheExpiresUtc)
            {
                return _cached;
            }

            var discovered = ScanSystemApplications();
            _cached = discovered;
            _cacheExpiresUtc = DateTimeOffset.UtcNow + CacheTtl;
            return _cached;
        }
    }

    private static List<DiscoveredApplication> ScanSystemApplications()
    {
        var map = new Dictionary<string, DiscoveredApplication>(StringComparer.OrdinalIgnoreCase);

        foreach (var builtIn in ApplicationCatalog.All)
        {
            map[builtIn.DisplayName] = new DiscoveredApplication(
                builtIn.DisplayName,
                builtIn.LaunchTarget,
                "BuiltInCatalog",
                builtIn.IsSensitive,
                string.IsNullOrWhiteSpace(builtIn.ProcessName) ? null : builtIn.ProcessName);
        }

        var startMenuDirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        };

        foreach (var root in startMenuDirs)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            try
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = 4
                };

                foreach (var lnkPath in Directory.EnumerateFiles(root, "*.lnk", options))
                {
                    var name = Path.GetFileNameWithoutExtension(lnkPath).Trim();
                    if (name.Length < 2 || IsIgnoredShortcut(name))
                    {
                        continue;
                    }

                    if (!map.ContainsKey(name))
                    {
                        map[name] = new DiscoveredApplication(
                            name,
                            lnkPath,
                            "StartMenu",
                            IsSensitiveName(name));
                    }
                }
            }
            catch (IOException)
            {
                // Best-effort Start Menu enumeration.
            }
        }

        ScanRegistryAppPaths(Registry.CurrentUser, map);
        ScanRegistryAppPaths(Registry.LocalMachine, map);

        return map.Values.ToList();
    }

    private static void ScanRegistryAppPaths(RegistryKey hive, Dictionary<string, DiscoveredApplication> map)
    {
        try
        {
            using var appPaths = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
            if (appPaths is null)
            {
                return;
            }

            foreach (var subKeyName in appPaths.GetSubKeyNames())
            {
                if (!subKeyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using var subKey = appPaths.OpenSubKey(subKeyName);
                var rawExe = (subKey?.GetValue(null) as string)?.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(rawExe) || !File.Exists(rawExe))
                {
                    continue;
                }

                var baseName = Path.GetFileNameWithoutExtension(subKeyName);
                if (baseName.Length < 2 || map.ContainsKey(baseName))
                {
                    continue;
                }

                map[baseName] = new DiscoveredApplication(
                    baseName,
                    rawExe,
                    "RegistryAppPaths",
                    IsSensitiveName(baseName),
                    baseName);
            }
        }
        catch (Exception)
        {
            // Registry inspection is best-effort and never fatal.
        }
    }

    private static int ScoreMatch(string query, string candidateName, string? processHint)
    {
        if (candidateName.Length == 0)
        {
            return 0;
        }

        if (string.Equals(query, candidateName, StringComparison.Ordinal))
        {
            return 100;
        }

        if (!string.IsNullOrWhiteSpace(processHint) &&
            string.Equals(query, NormalizeName(processHint), StringComparison.Ordinal))
        {
            return 96;
        }

        if (candidateName.StartsWith(query + " ", StringComparison.Ordinal) ||
            candidateName.EndsWith(" " + query, StringComparison.Ordinal))
        {
            return 88;
        }

        if (candidateName.StartsWith(query, StringComparison.Ordinal) && query.Length >= 3)
        {
            return 80;
        }

        if (candidateName.Contains(query, StringComparison.Ordinal) && query.Length >= 4)
        {
            return 65;
        }

        return 0;
    }

    private static bool IsIgnoredShortcut(string name)
    {
        var lower = name.ToLowerInvariant();
        return IgnoredShortcutTerms.Any(term => lower.Contains(term, StringComparison.Ordinal));
    }

    private static bool IsSensitiveName(string name)
    {
        var normalized = NormalizeName(name);
        return SensitiveAppTokens.Contains(normalized);
    }

    private static string NormalizeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim().Trim('"').ToLowerInvariant();
        if (trimmed.EndsWith(".exe", StringComparison.Ordinal))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed;
    }
}
