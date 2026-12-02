using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CIPHER.Core;
using CIPHER.Memory;

namespace CIPHER.Benchmark;

/// <summary>
/// Stage 11 performance and resource footprint harness. Measures real latencies, memory
/// footprint, SQLite retrieval, audit-chain verification, optional WPF shell startup/idle
/// RAM/CPU, and optional MSI artifact size/install timings. Never invents numbers.
/// </summary>
internal static class Program
{
    private static readonly string[] SampleCommands =
    {
        "open Notepad",
        "Hey CIPHER, what time is it?",
        "switch to Calculator",
        "click Save button in Notepad",
        "type Hello from CIPHER into Search field in Notepad",
        "go to https://example.com/docs",
        "browser fill Shipping address with 221B Baker Street",
        "browser new tab https://learn.microsoft.com",
        "create folder in C:\\Temp called CIPHER-Bench",
        "copy C:\\Temp\\a.txt to C:\\Temp\\b.txt",
        "restore report.txt",
        "ask ai summarize offline architecture"
    };

    private static readonly string[] SimpleInformationalCommands =
    {
        "what time is it",
        "what is the date",
        "system info",
        "help"
    };

    private static async Task<int> Main(string[] args)
    {
        Console.WriteLine("CIPHER Stage 11 performance & footprint benchmark");
        Console.WriteLine();

        var appPath = GetArgumentValue(args, "--app");
        var msiPath = GetArgumentValue(args, "--msi");
        var markdownPath = GetArgumentValue(args, "--markdown");
        var jsonPath = GetArgumentValue(args, "--json");
        var installMs = ParseOptionalDouble(GetArgumentValue(args, "--install-ms"));
        var uninstallMs = ParseOptionalDouble(GetArgumentValue(args, "--uninstall-ms"));

        var workDirectory = Path.Combine(Path.GetTempPath(), $"cipher-bench-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDirectory);

        try
        {
            var managedBeforeBytes = GC.GetTotalMemory(forceFullCollection: true);

            var parser = new DeterministicCommandParser();
            var policy = new DefaultActionPolicy();
            var context = new CommandContext(
                workDirectory,
                Environment.UserName,
                Environment.MachineName,
                DateTimeOffset.UtcNow);
            var builtInExecutor = new BuiltInActionExecutor();
            var statelessEngine = new TaskEngine(parser, policy, new IActionExecutor[] { builtInExecutor });

            var dbPath = Path.Combine(workDirectory, "bench-memory.db");
            using var memoryStore = new SqliteMemoryStore(dbPath);
            await memoryStore.InitializeAsync();
            var journaledEngine = new TaskEngine(
                parser,
                policy,
                new IActionExecutor[] { builtInExecutor },
                confirmationService: null,
                memoryStore: memoryStore);

            var auditPath = Path.Combine(workDirectory, "bench-audit.log");
            var auditLog = new AuditLog(auditPath);

            // Seed realistic local state before measuring retrieval.
            for (var i = 0; i < 50; i++)
            {
                await memoryStore.SetAliasAsync($"workflow {i}", $"open Notepad");
            }

            for (var i = 0; i < 25; i++)
            {
                await memoryStore.SetAppPathAsync($"tool {i}", $"C:\\Tools\\tool-{i}.exe");
            }

            for (var i = 0; i < 100; i++)
            {
                await memoryStore.AddHistoryAsync($"command {i}", "Succeeded", "Completed.");
            }

            // JIT warmup.
            for (var i = 0; i < 30; i++)
            {
                var parsed = parser.Parse(SampleCommands[i % SampleCommands.Length], context);
                _ = policy.Evaluate(parsed, context);
                _ = await statelessEngine.ExecuteTextAsync("what time is it", context);
            }

            _ = await journaledEngine.ExecuteTextAsync("what time is it", context);
            _ = await memoryStore.GetAliasExpansionAsync("workflow 25");
            _ = await memoryStore.GetAppPathAsync("tool 12");
            _ = await memoryStore.GetRecentHistoryAsync(20);

            var managedAfterInitBytes = GC.GetTotalMemory(forceFullCollection: true);
            using var selfProcess = Process.GetCurrentProcess();
            var harnessWorkingSetMiB = BytesToMiB(selfProcess.WorkingSet64);
            var harnessPrivateMiB = BytesToMiB(selfProcess.PrivateMemorySize64);

            // 1. Parser latency.
            var parsedSamples = SampleCommands.Select(cmd => parser.Parse(cmd, context)).ToArray();
            var parserStats = MeasureMicroseconds(2_000, index =>
            {
                _ = parser.Parse(SampleCommands[index % SampleCommands.Length], context);
            });

            // 2. Policy evaluation latency.
            var policyStats = MeasureMicroseconds(2_000, index =>
            {
                _ = policy.Evaluate(parsedSamples[index % parsedSamples.Length], context);
            });

            // 3. Stateless simple command latency.
            var simpleAllSucceeded = true;
            var statelessEngineStats = await MeasureMillisecondsAsync(300, async index =>
            {
                var cmd = SimpleInformationalCommands[index % SimpleInformationalCommands.Length];
                var outcome = await statelessEngine.ExecuteTextAsync(cmd, context);
                if (outcome.Status != CipherTaskStatus.Succeeded)
                {
                    simpleAllSucceeded = false;
                }
            });

            // 4. Journaled simple command latency (SQLite WAL task + history).
            var journaledEngineStats = await MeasureMillisecondsAsync(100, async index =>
            {
                var cmd = SimpleInformationalCommands[index % SimpleInformationalCommands.Length];
                var outcome = await journaledEngine.ExecuteTextAsync(cmd, context);
                if (outcome.Status != CipherTaskStatus.Succeeded)
                {
                    simpleAllSucceeded = false;
                }
            });

            // 5. SQLite memory retrieval latencies.
            var aliasLookupStats = await MeasureMillisecondsAsync(200, async index =>
            {
                _ = await memoryStore.GetAliasExpansionAsync($"workflow {index % 50}");
            });

            var appPathLookupStats = await MeasureMillisecondsAsync(200, async index =>
            {
                _ = await memoryStore.GetAppPathAsync($"tool {index % 25}");
            });

            var historyRetrievalStats = await MeasureMillisecondsAsync(200, async _iteration =>
            {
                _ = await memoryStore.GetRecentHistoryAsync(20);
            });

            // 6. Audit log append + 100-entry chain verification.
            var auditAppendStats = MeasureMilliseconds(100, index =>
            {
                auditLog.Append("bench.event", $"iteration={index} api_key=sk-redactprobe123456");
            });

            var auditValid = true;
            var auditVerifyStats = MeasureMilliseconds(50, _iteration =>
            {
                var verify = AuditLog.Verify(auditPath);
                if (!verify.IsValid || verify.EntryCount != 100)
                {
                    auditValid = false;
                }
            });

            // 7. Optional WPF shell cold-start & idle RAM/CPU measurement.
            AppShellMeasurement? appMeasurement = null;
            if (!string.IsNullOrWhiteSpace(appPath))
            {
                var resolvedAppPath = Path.GetFullPath(appPath);
                if (File.Exists(resolvedAppPath))
                {
                    appMeasurement = await MeasureAppShellAsync(resolvedAppPath);
                }
                else
                {
                    Console.WriteLine($"NOTE: --app '{resolvedAppPath}' was not found; skipping WPF shell measurement.");
                }
            }

            // 8. Optional MSI package measurement.
            InstallerMeasurement? msiMeasurement = null;
            if (!string.IsNullOrWhiteSpace(msiPath))
            {
                var resolvedMsiPath = Path.GetFullPath(msiPath);
                if (File.Exists(resolvedMsiPath))
                {
                    msiMeasurement = MeasureInstaller(resolvedMsiPath, installMs, uninstallMs);
                }
                else
                {
                    Console.WriteLine($"NOTE: --msi '{resolvedMsiPath}' was not found; skipping MSI measurement.");
                }
            }

            var report = new BenchmarkReport(
                GeneratedUtc: DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                OperatingSystem: RuntimeInformation.OSDescription,
                Architecture: RuntimeInformation.OSArchitecture.ToString(),
                DotNetVersion: Environment.Version.ToString(),
                ProcessorCount: Environment.ProcessorCount,
                ManagedHeapBeforeInitMiB: BytesToMiB(managedBeforeBytes),
                ManagedHeapAfterInitMiB: BytesToMiB(managedAfterInitBytes),
                ManagedInitDeltaKiB: Math.Round((managedAfterInitBytes - managedBeforeBytes) / 1024.0, 2),
                HarnessWorkingSetMiB: harnessWorkingSetMiB,
                HarnessPrivateMemoryMiB: harnessPrivateMiB,
                LatencyMetrics: new[]
                {
                    parserStats.ToMetric("Deterministic parser (12 command forms)", "µs"),
                    policyStats.ToMetric("Action policy evaluation", "µs"),
                    statelessEngineStats.ToMetric("Simple command via TaskEngine (stateless)", "ms"),
                    journaledEngineStats.ToMetric("Simple command via TaskEngine (SQLite WAL journaled)", "ms"),
                    aliasLookupStats.ToMetric("SQLite alias lookup (50 stored aliases)", "ms"),
                    appPathLookupStats.ToMetric("SQLite learned app-path lookup (25 stored apps)", "ms"),
                    historyRetrievalStats.ToMetric("SQLite recent history retrieval (top 20 of 100)", "ms"),
                    auditAppendStats.ToMetric("Audit log redacted SHA-256 append", "ms"),
                    auditVerifyStats.ToMetric("Audit log full chain verify (100 entries)", "ms")
                },
                AppShell: appMeasurement,
                Installer: msiMeasurement);

            var markdown = RenderMarkdown(report);
            Console.WriteLine(markdown);

            if (!string.IsNullOrWhiteSpace(markdownPath))
            {
                WriteOutputFile(markdownPath, markdown);
                Console.WriteLine($"Saved Markdown benchmark report to {Path.GetFullPath(markdownPath)}");
            }

            if (!string.IsNullOrWhiteSpace(jsonPath))
            {
                var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
                WriteOutputFile(jsonPath, json);
                Console.WriteLine($"Saved JSON benchmark report to {Path.GetFullPath(jsonPath)}");
            }

            var gatesPassed =
                simpleAllSucceeded &&
                auditValid &&
                statelessEngineStats.P50 < 25.0 &&
                aliasLookupStats.P50 < 50.0 &&
                auditVerifyStats.P50 < 250.0;

            Console.WriteLine();
            Console.WriteLine($"STAGE11 BENCHMARK RESULT: {(gatesPassed ? "PASS" : "FAIL")}");
            var summaryNotice = string.Create(
                CultureInfo.InvariantCulture,
                $"os={report.OperatingSystem}; dotnet={report.DotNetVersion}; cpus={report.ProcessorCount}; " +
                $"heapDeltaKiB={report.ManagedInitDeltaKiB:F2}; " +
                $"parserP50us={parserStats.P50:F3}/p95={parserStats.P95:F3}; " +
                $"policyP50us={policyStats.P50:F3}/p95={policyStats.P95:F3}; " +
                $"engineStatelessP50ms={statelessEngineStats.P50:F3}/p95={statelessEngineStats.P95:F3}; " +
                $"engineSqliteP50ms={journaledEngineStats.P50:F3}/p95={journaledEngineStats.P95:F3}; " +
                $"aliasP50ms={aliasLookupStats.P50:F3}/p95={aliasLookupStats.P95:F3}; " +
                $"appPathP50ms={appPathLookupStats.P50:F3}/p95={appPathLookupStats.P95:F3}; " +
                $"historyP50ms={historyRetrievalStats.P50:F3}/p95={historyRetrievalStats.P95:F3}; " +
                $"auditAppendP50ms={auditAppendStats.P50:F3}; auditVerify100P50ms={auditVerifyStats.P50:F3}; " +
                $"appStartMs={(appMeasurement?.StartupMilliseconds ?? -1):F1}; " +
                $"appIdleRamMiB={(appMeasurement?.IdleWorkingSetMiB ?? -1):F2}; " +
                $"appPrivMiB={(appMeasurement?.IdlePrivateMemoryMiB ?? -1):F2}; " +
                $"appPeakMiB={(appMeasurement?.PeakWorkingSetMiB ?? -1):F2}; " +
                $"appIdleCpuPct={(appMeasurement?.IdleCpuPercent ?? -1):F3}; " +
                $"msiMiB={(msiMeasurement?.SizeMiB ?? -1):F2}; msiBytes={msiMeasurement?.SizeBytes ?? -1}; " +
                $"installMs={(msiMeasurement?.InstallMilliseconds ?? -1):F0}; " +
                $"uninstallMs={(msiMeasurement?.UninstallMilliseconds ?? -1):F0}");
            Console.WriteLine(gatesPassed
                ? $"::notice title=CIPHER Stage 11 Benchmark::PASS | {summaryNotice}"
                : $"::error title=CIPHER Stage 11 Benchmark::FAIL | {summaryNotice}");
            return gatesPassed ? 0 : 1;
        }
        finally
        {
            SqliteConnectionClearPoolsSafely();
            try
            {
                Directory.Delete(workDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort temporary cleanup.
            }
        }
    }

    private static async Task<AppShellMeasurement?> MeasureAppShellAsync(string appExecutablePath)
    {
        // Ensure no stale CIPHER process is holding the single-instance mutex before measuring.
        foreach (var stale in Process.GetProcessesByName("CIPHER"))
        {
            try
            {
                stale.Kill(entireProcessTree: false);
                stale.WaitForExit(2_000);
            }
            catch (Exception)
            {
                // Ignore inaccessible processes.
            }
            finally
            {
                stale.Dispose();
            }
        }

        var launchWatch = Stopwatch.StartNew();
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = appExecutablePath,
            Arguments = "--safe-mode",
            WorkingDirectory = Path.GetDirectoryName(appExecutablePath) ?? Environment.CurrentDirectory,
            UseShellExecute = false
        });

        if (process is null)
        {
            return null;
        }

        try
        {
            var windowDetected = false;
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(8) && !process.HasExited)
            {
                process.Refresh();
                if (process.MainWindowHandle != IntPtr.Zero)
                {
                    windowDetected = true;
                    break;
                }

                await Task.Delay(50);
            }

            var startupMilliseconds = Math.Round(launchWatch.Elapsed.TotalMilliseconds, 2);
            if (process.HasExited)
            {
                return new AppShellMeasurement(
                    ExecutablePath: appExecutablePath,
                    StartupMilliseconds: startupMilliseconds,
                    MainWindowObserved: false,
                    IdleWorkingSetMiB: 0,
                    IdlePrivateMemoryMiB: 0,
                    PeakWorkingSetMiB: 0,
                    IdleCpuPercent: 0,
                    Note: $"Process exited early (exit code {process.ExitCode}); interactive desktop may be unavailable.");
            }

            // Settle after startup, then sample a 3-second idle window.
            await Task.Delay(1_000);
            process.Refresh();
            var cpuBefore = process.TotalProcessorTime;
            var sampleWall = Stopwatch.StartNew();
            await Task.Delay(3_000);
            sampleWall.Stop();
            process.Refresh();

            var cpuDeltaMs = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds;
            var totalAvailableCpuMs = sampleWall.Elapsed.TotalMilliseconds * Math.Max(1, Environment.ProcessorCount);
            var idleCpuPercent = Math.Round(Math.Max(0, (cpuDeltaMs / totalAvailableCpuMs) * 100.0), 3);

            return new AppShellMeasurement(
                ExecutablePath: appExecutablePath,
                StartupMilliseconds: startupMilliseconds,
                MainWindowObserved: windowDetected,
                IdleWorkingSetMiB: BytesToMiB(process.WorkingSet64),
                IdlePrivateMemoryMiB: BytesToMiB(process.PrivateMemorySize64),
                PeakWorkingSetMiB: BytesToMiB(process.PeakWorkingSet64),
                IdleCpuPercent: idleCpuPercent,
                Note: windowDetected
                    ? "Main window handle observed; sampled over a 3 s idle window in --safe-mode."
                    : "Sampled over a 3 s idle window in --safe-mode (non-interactive session; no window handle).");
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: false);
                    process.WaitForExit(3_000);
                }
            }
            catch (Exception)
            {
                // Best-effort cleanup.
            }
        }
    }

    private static InstallerMeasurement MeasureInstaller(string msiPath, double? installMs, double? uninstallMs)
    {
        var info = new FileInfo(msiPath);
        using var stream = File.OpenRead(msiPath);
        var sha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return new InstallerMeasurement(
            MsiPath: Path.GetFileName(msiPath),
            SizeBytes: info.Length,
            SizeMiB: BytesToMiB(info.Length),
            Sha256: sha256,
            InstallMilliseconds: installMs is null ? null : Math.Round(installMs.Value, 1),
            UninstallMilliseconds: uninstallMs is null ? null : Math.Round(uninstallMs.Value, 1));
    }

    private static SampleStats MeasureMicroseconds(int iterations, Action<int> action)
    {
        var samples = new double[iterations];
        for (var i = 0; i < iterations; i++)
        {
            var start = Stopwatch.GetTimestamp();
            action(i);
            var elapsed = Stopwatch.GetElapsedTime(start);
            samples[i] = elapsed.TotalMicroseconds;
        }

        return ComputeStats(samples);
    }

    private static SampleStats MeasureMilliseconds(int iterations, Action<int> action)
    {
        var samples = new double[iterations];
        for (var i = 0; i < iterations; i++)
        {
            var start = Stopwatch.GetTimestamp();
            action(i);
            var elapsed = Stopwatch.GetElapsedTime(start);
            samples[i] = elapsed.TotalMilliseconds;
        }

        return ComputeStats(samples);
    }

    private static async Task<SampleStats> MeasureMillisecondsAsync(int iterations, Func<int, Task> action)
    {
        var samples = new double[iterations];
        for (var i = 0; i < iterations; i++)
        {
            var start = Stopwatch.GetTimestamp();
            await action(i);
            var elapsed = Stopwatch.GetElapsedTime(start);
            samples[i] = elapsed.TotalMilliseconds;
        }

        return ComputeStats(samples);
    }

    private static SampleStats ComputeStats(double[] samples)
    {
        Array.Sort(samples);
        return new SampleStats(
            Iterations: samples.Length,
            Min: Math.Round(samples[0], 3),
            P50: Math.Round(Percentile(samples, 0.50), 3),
            P95: Math.Round(Percentile(samples, 0.95), 3),
            P99: Math.Round(Percentile(samples, 0.99), 3),
            Mean: Math.Round(samples.Average(), 3));
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        var index = (int)Math.Ceiling(percentile * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    private static double BytesToMiB(long bytes) => Math.Round(bytes / (1024.0 * 1024.0), 2);

    private static string RenderMarkdown(BenchmarkReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## CIPHER Stage 11 Performance & Footprint Report");
        sb.AppendLine();
        sb.AppendLine($"- **Measured UTC:** `{report.GeneratedUtc}`");
        sb.AppendLine($"- **Environment:** `{report.OperatingSystem}` (`{report.Architecture}`, {report.ProcessorCount} logical CPUs, .NET `{report.DotNetVersion}`)");
        sb.AppendLine($"- **Core + SQLite + Audit managed heap delta:** `{report.ManagedInitDeltaKiB} KiB` (`{report.ManagedHeapBeforeInitMiB} MiB` → `{report.ManagedHeapAfterInitMiB} MiB`)");
        sb.AppendLine($"- **Benchmark runner footprint:** `{report.HarnessWorkingSetMiB} MiB` working set (`{report.HarnessPrivateMemoryMiB} MiB` private)");
        sb.AppendLine();
        sb.AppendLine("### Command, Memory & Security Kernel Latencies");
        sb.AppendLine();
        sb.AppendLine("| Operation | Samples | Min | p50 | p95 | p99 | Mean | Unit |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |");
        foreach (var metric in report.LatencyMetrics)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {metric.Name} | {metric.Iterations} | {metric.Min:F3} | **{metric.P50:F3}** | {metric.P95:F3} | {metric.P99:F3} | {metric.Mean:F3} | {metric.Unit} |"));
        }

        if (report.AppShell is { } app)
        {
            sb.AppendLine();
            sb.AppendLine("### WPF Desktop Shell (`CIPHER.exe`) Startup & Idle Footprint");
            sb.AppendLine();
            sb.AppendLine("| Metric | Measured Value |");
            sb.AppendLine("| --- | ---: |");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Cold launch to window ready | `{app.StartupMilliseconds:F1} ms` |"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Idle working set RAM | `{app.IdleWorkingSetMiB:F2} MiB` |"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Idle private memory | `{app.IdlePrivateMemoryMiB:F2} MiB` |"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Peak working set RAM | `{app.PeakWorkingSetMiB:F2} MiB` |"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Idle CPU (3 s window) | `{app.IdleCpuPercent:F3}%` |"));
            sb.AppendLine();
            sb.AppendLine($"_{app.Note}_");
        }

        if (report.Installer is { } installer)
        {
            sb.AppendLine();
            sb.AppendLine("### Offline MSI Installer (`CIPHER.msi`)");
            sb.AppendLine();
            sb.AppendLine("| Metric | Measured Value |");
            sb.AppendLine("| --- | ---: |");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Package size | `{installer.SizeMiB:F2} MiB` (`{installer.SizeBytes:N0}` bytes) |"));
            sb.AppendLine($"| SHA-256 | `{installer.Sha256}` |");
            if (installer.InstallMilliseconds is { } installMs)
            {
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Per-user silent install (`msiexec /i`) | `{installMs:F0} ms` (`{installMs / 1000.0:F2} s`) |"));
            }

            if (installer.UninstallMilliseconds is { } uninstallMs)
            {
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Per-user silent uninstall (`msiexec /x`) | `{uninstallMs:F0} ms` (`{uninstallMs / 1000.0:F2} s`) |"));
            }
        }

        return sb.ToString();
    }

    private static void WriteOutputFile(string path, string content)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, content, Encoding.UTF8);
    }

    private static void SqliteConnectionClearPoolsSafely()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        catch (Exception)
        {
            // Best-effort pool cleanup.
        }
    }

    private static string? GetArgumentValue(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static double? ParseOptionalDouble(string? text)
    {
        return !string.IsNullOrWhiteSpace(text) &&
               double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private readonly record struct SampleStats(
        int Iterations,
        double Min,
        double P50,
        double P95,
        double P99,
        double Mean)
    {
        public LatencyMetric ToMetric(string name, string unit) =>
            new(name, Iterations, Min, P50, P95, P99, Mean, unit);
    }

    private sealed record LatencyMetric(
        string Name,
        int Iterations,
        double Min,
        double P50,
        double P95,
        double P99,
        double Mean,
        string Unit);

    private sealed record AppShellMeasurement(
        string ExecutablePath,
        double StartupMilliseconds,
        bool MainWindowObserved,
        double IdleWorkingSetMiB,
        double IdlePrivateMemoryMiB,
        double PeakWorkingSetMiB,
        double IdleCpuPercent,
        string Note);

    private sealed record InstallerMeasurement(
        string MsiPath,
        long SizeBytes,
        double SizeMiB,
        string Sha256,
        double? InstallMilliseconds,
        double? UninstallMilliseconds);

    private sealed record BenchmarkReport(
        string GeneratedUtc,
        string OperatingSystem,
        string Architecture,
        string DotNetVersion,
        int ProcessorCount,
        double ManagedHeapBeforeInitMiB,
        double ManagedHeapAfterInitMiB,
        double ManagedInitDeltaKiB,
        double HarnessWorkingSetMiB,
        double HarnessPrivateMemoryMiB,
        IReadOnlyList<LatencyMetric> LatencyMetrics,
        AppShellMeasurement? AppShell,
        InstallerMeasurement? Installer);
}
