using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows.Forms;
using CIPHER.Actions;
using CIPHER.Brain;
using CIPHER.Core;
using CIPHER.Vision;

namespace CIPHER.BrainTest;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    public static async Task<int> Main()
    {
        Console.WriteLine("=== CIPHER Stage 13 Live Harness: Local AI Brain + Windows Native Operator APIs ===");

        var tempDir = Path.Combine(Path.GetTempPath(), $"cipher-stage13-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        using var windowHost = StaTestWindowHost.Start(
            "CIPHER Stage13 Operator Target",
            "Jarvis live screen inspection verified");

        try
        {
            var catalog = new InstalledAppCatalog();
            var diagnostics = new SystemDiagnosticsService();
            var desktop = new NativeDesktopService();
            var audio = new NativeAudioService();
            var executor = new WindowsActionExecutor(
                new WindowService(),
                new InputService(),
                visionService: new WindowsOcrVisionService(),
                installedAppCatalog: catalog,
                audioService: audio,
                diagnosticsService: diagnostics,
                desktopService: desktop,
                lastExternalWindowProvider: () => "CIPHER Stage13 Operator Target");

            var parser = new DeterministicCommandParser(new WakeWordDetector("Hey CIPHER"));
            var policy = new DefaultActionPolicy(catalog);
            var engine = new TaskEngine(
                parser,
                policy,
                new IActionExecutor[] { new BuiltInActionExecutor(), executor },
                new AutoApproveConfirmationService());

            var ctx = CommandContext.Current with { WorkingDirectory = tempDir };

            // 1. InstalledAppCatalog live discovery
            var listApps = await engine.ExecuteTextAsync("list installed apps", ctx, CancellationToken.None);
            var appCount = listApps.ActionResult?.Data is { } appData &&
                           appData.TryGetValue("count", out var rawCount) &&
                           int.TryParse(rawCount, out var parsedCount)
                ? parsedCount
                : 0;
            Check(
                "1. InstalledAppCatalog discovers real Windows apps",
                listApps.Status == CipherTaskStatus.Succeeded && appCount >= 10,
                $"status={listApps.Status}, count={appCount}");

            // 2. Native Win32 PC health & top processes
            var health = await engine.ExecuteTextAsync("check system health", ctx, CancellationToken.None);
            var topProcs = await engine.ExecuteTextAsync("list top processes", ctx, CancellationToken.None);
            var hasMem = health.ActionResult?.Data is { } hData &&
                         hData.TryGetValue("memoryLoadPercent", out var memPct) &&
                         uint.TryParse(memPct, out var memVal) && memVal > 0;
            Check(
                "2. SystemDiagnosticsService Win32 CPU/RAM/Disk/Process telemetry",
                health.Status == CipherTaskStatus.Succeeded && hasMem && topProcs.Status == CipherTaskStatus.Succeeded,
                $"health={health.Status}, topProcs={topProcs.Status}");

            // 3. Native Win32 window enumeration, screen inspection, and layout control
            var openWins = await engine.ExecuteTextAsync("list open windows", ctx, CancellationToken.None);
            var inspect = await engine.ExecuteTextAsync("what is on my screen", ctx, CancellationToken.None);
            var maximize = await engine.ExecuteTextAsync("maximize \"CIPHER Stage13 Operator Target\"", ctx, CancellationToken.None);
            var snapLeft = await engine.ExecuteTextAsync("snap \"CIPHER Stage13 Operator Target\" left", ctx, CancellationToken.None);
            var minimize = await engine.ExecuteTextAsync("minimize \"CIPHER Stage13 Operator Target\"", ctx, CancellationToken.None);
            var restore = await engine.ExecuteTextAsync("restore window \"CIPHER Stage13 Operator Target\"", ctx, CancellationToken.None);
            Check(
                "3. Screen inspection & Win32 maximize/snap/minimize/restore verification",
                openWins.Status == CipherTaskStatus.Succeeded &&
                (openWins.ActionResult?.Message.Contains("CIPHER Stage13 Operator Target", StringComparison.OrdinalIgnoreCase) ?? false) &&
                inspect.Status == CipherTaskStatus.Succeeded &&
                (inspect.ActionResult?.Message.Contains("Jarvis live screen inspection verified", StringComparison.OrdinalIgnoreCase) ?? false) &&
                maximize.Status is CipherTaskStatus.Succeeded or CipherTaskStatus.SucceededUnverified &&
                snapLeft.Status is CipherTaskStatus.Succeeded or CipherTaskStatus.SucceededUnverified &&
                minimize.Status == CipherTaskStatus.Succeeded &&
                restore.Status is CipherTaskStatus.Succeeded or CipherTaskStatus.SucceededUnverified,
                $"inspect={inspect.Status}, min={minimize.Status}, snap={snapLeft.Status}");

            // 4. Native GDI desktop screenshot PNG capture
            var shotPath = Path.Combine(tempDir, "desktop-capture.png");
            var shot = await engine.ExecuteTextAsync($"take screenshot to \"{shotPath}\"", ctx, CancellationToken.None);
            var pngValid = File.Exists(shotPath) && new FileInfo(shotPath).Length > 256 && HasPngMagic(shotPath);
            Check(
                "4. Native GDI desktop PNG screenshot capture & header verification",
                shot.Status == CipherTaskStatus.Succeeded && pngValid,
                $"status={shot.Status}, pngValid={pngValid}");

            // 5. Native STA Clipboard read/write round-trip
            var clipToken = $"cipher-clip-{Guid.NewGuid():N}";
            var writeClip = await engine.ExecuteTextAsync($"copy {clipToken} to clipboard", ctx, CancellationToken.None);
            var readClip = await engine.ExecuteTextAsync("read clipboard", ctx, CancellationToken.None);
            Check(
                "5. Native STA Windows Clipboard write & verified read-back",
                writeClip.Status == CipherTaskStatus.Succeeded &&
                readClip.Status == CipherTaskStatus.Succeeded &&
                (readClip.ActionResult?.Message.Contains(clipToken, StringComparison.Ordinal) ?? false),
                $"write={writeClip.Status}, read={readClip.Status}");

            // 6. Smart file search, UTF-8 text read, bare-name executable spoof block, and secret-path block
            var notePath = Path.Combine(tempDir, "cipher-stage13-note.txt");
            await File.WriteAllTextAsync(notePath, "Offline operator file read verified.");
            var spoofScript = Path.Combine(tempDir, "spoofed-report.bat");
            await File.WriteAllTextAsync(spoofScript, "@echo off\r\necho should-not-run\r\n");

            var findRes = await engine.ExecuteTextAsync($"find file cipher-stage13-note.txt in \"{tempDir}\"", ctx, CancellationToken.None);
            var readRes = await engine.ExecuteTextAsync($"read file \"{notePath}\"", ctx, CancellationToken.None);
            var spoofRes = await engine.ExecuteTextAsync($"find and open spoofed-report in \"{tempDir}\"", ctx, CancellationToken.None);
            var secretAuditPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CIPHER",
                "audit.jsonl");
            var secretBlock = await engine.ExecuteTextAsync($"read file \"{secretAuditPath}\"", ctx, CancellationToken.None);

            Check(
                "6. Smart file search, text read, bare-name executable block & secret-path block",
                findRes.Status == CipherTaskStatus.Succeeded &&
                readRes.Status == CipherTaskStatus.Succeeded &&
                (readRes.ActionResult?.Message.Contains("Offline operator file read verified.", StringComparison.Ordinal) ?? false) &&
                spoofRes.Status == CipherTaskStatus.Failed &&
                spoofRes.ActionResult?.ErrorCode == "EXECUTABLE_MATCH_BLOCKED" &&
                secretBlock.Status == CipherTaskStatus.Blocked,
                $"find={findRes.Status}, read={readRes.Status}, spoofErr={spoofRes.ActionResult?.ErrorCode}, secret={secretBlock.Status}");

            // 7. CloseUnresponsiveApp refuses to force-kill a healthy responsive window
            var refuseHealthyKill = await engine.ExecuteTextAsync(
                "close unresponsive \"CIPHER Stage13 Operator Target\"",
                ctx,
                CancellationToken.None);
            Check(
                "7. CloseUnresponsiveApp refuses to force-kill healthy responsive window",
                refuseHealthyKill.Status == CipherTaskStatus.Failed &&
                refuseHealthyKill.ActionResult?.ErrorCode == "APPLICATION_STILL_RESPONSIVE",
                $"status={refuseHealthyKill.Status}, err={refuseHealthyKill.ActionResult?.ErrorCode}");

            // 8. Windows CoreAudio COM volume probe (live mixer or clean headless-VM status)
            var audioProbe = await engine.ExecuteTextAsync("what is the volume", ctx, CancellationToken.None);
            var audioClean = audioProbe.Status == CipherTaskStatus.Succeeded ||
                             (audioProbe.Status == CipherTaskStatus.Failed &&
                              audioProbe.ActionResult?.ErrorCode == "AUDIO_ENDPOINT_UNAVAILABLE");
            Check(
                "8. NativeAudioService CoreAudio COM probe (live endpoint or clean headless status)",
                audioClean,
                $"status={audioProbe.Status}, msg={audioProbe.ActionResult?.Message}");

            // 9. End-to-end wake-word + HybridLocalBrain (EmbeddedNLU) compound workflow execution
            await using var embeddedBrain = new HybridLocalBrain(
                () => (true, "http://127.0.0.1:65530/v1", "local-slm"),
                parser: parser);

            var wakeDetector = new WakeWordDetector("Hey CIPHER");
            var rawVoice = "Hey Jarvis, copy embedded brain verified to clipboard and then check system health";
            var wakeRes = wakeDetector.Process(rawVoice);
            var brainPlan = await embeddedBrain.ResolveAsync(
                wakeRes.CommandText,
                ctx,
                new BrainContext("CIPHER Stage13 Operator Target", "CIPHER.BrainTest"),
                CancellationToken.None);
            var hasWorkflow = WorkflowSyntax.TryParseSteps(brainPlan.ResolvedCommandText ?? string.Empty, out var wfSteps);
            var wfOutcome = hasWorkflow
                ? await new WorkflowRunner(engine).ExecuteAsync(wfSteps, ctx, CancellationToken.None)
                : null;
            Check(
                "9. Voice 'Hey Jarvis' + HybridLocalBrain compound workflow execution",
                wakeRes.Detected &&
                brainPlan.Kind == BrainResolutionKind.Workflow &&
                wfOutcome?.Status == CipherTaskStatus.Succeeded &&
                desktop.ReadClipboardText() == "embedded brain verified",
                $"engine={brainPlan.EngineName}, cmd={brainPlan.ResolvedCommandText}, wfStatus={wfOutcome?.Status}");

            // 10. End-to-end loopback Local SLM HTTP server (127.0.0.1) -> HybridLocalBrain -> TaskEngine
            using var loopbackSlm = EphemeralLoopbackSlmServer.Start(
                "COMMAND: copy loopback slm verified to clipboard");
            await using var slmBrain = new HybridLocalBrain(
                () => (true, loopbackSlm.BaseUrl, "qwen2.5:0.5b"),
                parser: parser);

            var slmResolution = await slmBrain.ResolveAsync(
                "jarvis execute alpha-seven protocol",
                ctx,
                new BrainContext(),
                CancellationToken.None);
            var slmExec = slmResolution.Kind == BrainResolutionKind.SingleCommand && slmResolution.ResolvedCommandText is not null
                ? await engine.ExecuteTextAsync(slmResolution.ResolvedCommandText, ctx, CancellationToken.None)
                : null;
            Check(
                "10. Live 127.0.0.1 loopback SLM inference -> policy-validated Windows execution",
                slmResolution.EngineName == "LocalSLM" &&
                slmExec?.Status == CipherTaskStatus.Succeeded &&
                desktop.ReadClipboardText() == "loopback slm verified",
                $"engine={slmResolution.EngineName}, exec={slmExec?.Status}");
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup race.
            }
        }

        Console.WriteLine($"::notice title=CIPHER Stage 13 Brain & Native Operator::Passed {_passed}/{_passed + _failed} live checks.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Check(string name, bool condition, string detail)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"[PASS] {name} ({detail})");
        }
        else
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name} ({detail})");
            Console.WriteLine($"::error title=Stage13 Check Failed::{name} ({detail})");
        }
    }

    private static bool HasPngMagic(string filePath)
    {
        Span<byte> header = stackalloc byte[8];
        using var fs = File.OpenRead(filePath);
        if (fs.Read(header) < 8)
        {
            return false;
        }

        return header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47;
    }

    private sealed class AutoApproveConfirmationService : IConfirmationService
    {
        public Task<bool> ConfirmAsync(ParsedCommand command, PolicyDecision decision, CancellationToken cancellationToken)
            => Task.FromResult(true);
    }

    private sealed class StaTestWindowHost : IDisposable
    {
        private readonly Thread _thread;
        private Form? _form;

        private StaTestWindowHost(string title, string textContent)
        {
            using var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() =>
            {
                _form = new Form
                {
                    Text = title,
                    Width = 520,
                    Height = 320,
                    StartPosition = FormStartPosition.Manual,
                    Left = 80,
                    Top = 80,
                    ShowInTaskbar = true
                };
                var box = new TextBox
                {
                    Multiline = true,
                    Dock = DockStyle.Fill,
                    Text = textContent
                };
                _form.Controls.Add(box);
                _form.Shown += (_, _) => ready.Set();
                Application.Run(_form);
            });
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.IsBackground = true;
            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
            Thread.Sleep(150);
        }

        public static StaTestWindowHost Start(string title, string textContent) => new(title, textContent);

        public void Dispose()
        {
            try
            {
                if (_form is { IsHandleCreated: true })
                {
                    _form.Invoke(new Action(() => _form.Close()));
                }
            }
            catch
            {
                // Ignore shutdown race.
            }

            _thread.Join(2000);
        }
    }

    private sealed class EphemeralLoopbackSlmServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();

        private EphemeralLoopbackSlmServer(string assistantText)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}/v1";
            _ = Task.Run(() => AcceptLoopAsync(assistantText, _cts.Token));
        }

        public string BaseUrl { get; }

        public static EphemeralLoopbackSlmServer Start(string assistantText) => new(assistantText);

        private async Task AcceptLoopAsync(string assistantText, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    {
                        var buf = new byte[4096];
                        _ = await stream.ReadAsync(buf, token).ConfigureAwait(false);

                        var escaped = assistantText.Replace("\\", "\\\\").Replace("\"", "\\\"");
                        var payload = $"{{\"choices\":[{{\"message\":{{\"content\":\"{escaped}\"}}}}]}}";
                        var bodyBytes = Encoding.UTF8.GetBytes(payload);
                        var header =
                            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                        var headerBytes = Encoding.ASCII.GetBytes(header);
                        await stream.WriteAsync(headerBytes, token).ConfigureAwait(false);
                        await stream.WriteAsync(bodyBytes, token).ConfigureAwait(false);
                    }
                }, token);
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }
}
