using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using CIPHER.Actions;
using CIPHER.Core;
using CIPHER.Vision;

namespace CIPHER.VisionTest;

internal static class Program
{
    private static readonly List<(string Name, bool Passed)> Steps = new();

    private static async Task<int> Main()
    {
        Console.WriteLine("CIPHER Stage 12 Offline Vision / OCR acceptance harness");
        Console.WriteLine();

        var tempRoot = Path.Combine(Path.GetTempPath(), $"CIPHER-VisionTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var vision = new WindowsOcrVisionService(() => "en-US");
            Report(
                "Windows.Media.Ocr engine available",
                vision.IsAvailable,
                vision.IsAvailable ? "Offline OCR engine initialized lazily." : vision.UnavailableReason);

            if (!vision.IsAvailable)
            {
                return Finish();
            }

            var engineWithoutVision = CreateEngine(vision: null);
            var engineWithVision = CreateEngine(vision);
            var context = new CommandContext(
                tempRoot,
                Environment.UserName,
                Environment.MachineName,
                DateTimeOffset.Now);

            // 1. Offline image OCR via `ocr "<path>"`.
            var imagePath = Path.Combine(tempRoot, "cipher-banner.png");
            CreateBannerPng(imagePath, "CIPHER OFFLINE OCR 2026");

            var imageRecord = await engineWithVision.ExecuteTextAsync($"ocr \"{imagePath}\"", context);
            var imageText = GetDataValue(imageRecord, "text");
            var imageMethod = GetDataValue(imageRecord, "method");
            Report(
                "Offline PNG OCR command",
                imageRecord.Status == CipherTaskStatus.Succeeded &&
                imageRecord.ActionResult?.Verified == true &&
                imageMethod == "Windows.Media.Ocr" &&
                ContainsWords(imageText, "CIPHER", "OFFLINE", "2026"),
                $"method={imageMethod}, text='{imageText}'");

            // 2. Missing image fails closed.
            var missingRecord = await engineWithVision.ExecuteTextAsync($"ocr \"{Path.Combine(tempRoot, "missing.png")}\"", context);
            Report(
                "Missing image fails closed",
                missingRecord.Status == CipherTaskStatus.Failed &&
                missingRecord.ActionResult?.ErrorCode == "FILE_NOT_FOUND",
                missingRecord.ActionResult?.ErrorCode ?? missingRecord.Status.ToString());

            // 3. Secret/audit image path blocked by policy.
            var cipherData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CIPHER",
                "audit-events.jsonl");
            var blockedRecord = await engineWithVision.ExecuteTextAsync($"ocr \"{cipherData}\"", context);
            Report(
                "Audit/secret path blocked from OCR",
                blockedRecord.Status == CipherTaskStatus.Blocked,
                blockedRecord.Policy.Reason);

            // 4. Custom-painted window with zero UI Automation text patterns:
            //    - Without vision fallback -> TEXT_NOT_READABLE
            //    - With vision fallback -> lazy Windows.Media.Ocr succeeds and verifies!
            var windowTitle = $"CIPHERVisionTarget{Guid.NewGuid().ToString("N")[..8]}";
            await using var windowHost = await CustomPaintedWindowHost.StartAsync(
                windowTitle,
                "VISION FALLBACK 2026");

            var noVisionRead = await engineWithoutVision.ExecuteTextAsync($"read window {windowTitle}", context);
            Report(
                "UIA-only read fails honestly on owner-drawn window",
                noVisionRead.Status == CipherTaskStatus.Failed &&
                noVisionRead.ActionResult?.ErrorCode == "TEXT_NOT_READABLE",
                noVisionRead.ActionResult?.ErrorCode ?? noVisionRead.Status.ToString());

            var fallbackRead = await engineWithVision.ExecuteTextAsync($"read window {windowTitle}", context);
            var fallbackText = GetDataValue(fallbackRead, "text");
            var fallbackMethod = GetDataValue(fallbackRead, "method");
            Report(
                "Lazy OCR fallback reads owner-drawn window",
                fallbackRead.Status == CipherTaskStatus.Succeeded &&
                fallbackRead.ActionResult?.Verified == true &&
                fallbackMethod == "Windows.Media.Ocr" &&
                ContainsWords(fallbackText, "VISION", "FALLBACK", "2026"),
                $"method={fallbackMethod}, text='{fallbackText}'");

            var fallbackVerify = await engineWithVision.ExecuteTextAsync($"verify {windowTitle} contains VISION FALLBACK", context);
            Report(
                "Lazy OCR fallback verifies owner-drawn window text",
                fallbackVerify.Status == CipherTaskStatus.Succeeded &&
                fallbackVerify.ActionResult?.Verified == true &&
                GetDataValue(fallbackVerify, "method") == "Windows.Media.Ocr",
                fallbackVerify.ActionResult?.Message ?? fallbackVerify.Status.ToString());

            var explicitOcrWindow = await engineWithVision.ExecuteTextAsync($"ocr window {windowTitle}", context);
            Report(
                "Explicit ocr window command succeeds",
                explicitOcrWindow.Status == CipherTaskStatus.Succeeded &&
                ContainsWords(GetDataValue(explicitOcrWindow, "text"), "VISION", "2026"),
                explicitOcrWindow.ActionResult?.Message ?? explicitOcrWindow.Status.ToString());

            return Finish();
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private static TaskEngine CreateEngine(IVisionCaptureService? vision)
    {
        var windowsExecutor = new WindowsActionExecutor(
            new WindowService(),
            new InputService(),
            new TextControlService(),
            visionService: vision);

        return new TaskEngine(
            new DeterministicCommandParser(),
            new DefaultActionPolicy(),
            new IActionExecutor[] { new BuiltInActionExecutor(), windowsExecutor });
    }

    private static void CreateBannerPng(string path, string text)
    {
        using var bitmap = new Bitmap(820, 220, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Segoe UI", 30f, FontStyle.Bold, GraphicsUnit.Point);
            using var brush = new SolidBrush(Color.Black);
            graphics.DrawString(text, font, brush, new PointF(36f, 74f));
        }

        bitmap.Save(path, ImageFormat.Png);
    }

    private static string GetDataValue(TaskExecutionResult record, string key)
    {
        if (record.ActionResult?.Data is not null &&
            record.ActionResult.Data.TryGetValue(key, out var value))
        {
            return value;
        }

        return string.Empty;
    }

    private static bool ContainsWords(string actual, params string[] expectedWords)
        => expectedWords.All(word => actual.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static void Report(string step, bool passed, string detail)
    {
        Steps.Add((step, passed));
        Console.WriteLine($"[{(passed ? "PASS" : "FAIL")}] {step} — {detail}");
        if (!passed)
        {
            var escaped = detail.Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A");
            Console.WriteLine($"::error title=CIPHER VisionTest '{step}'::{escaped}");
        }
    }

    private static int Finish()
    {
        var passed = Steps.Count(step => step.Passed);
        var allPassed = Steps.Count > 0 && passed == Steps.Count;
        Console.WriteLine();
        Console.WriteLine($"Vision summary: {passed}/{Steps.Count} passed.");
        Console.WriteLine(allPassed
            ? $"::notice title=CIPHER Stage 12 Offline Vision::PASS ({passed}/{Steps.Count}) - PNG OCR, policy block, UIA-less window lazy OCR fallback, and OCR verification all succeeded."
            : $"::error title=CIPHER Stage 12 Offline Vision::FAIL ({passed}/{Steps.Count})");
        return allPassed ? 0 : 1;
    }

    private sealed class CustomPaintedWindowHost : IAsyncDisposable
    {
        private readonly Form _form;
        private readonly Thread _uiThread;
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private CustomPaintedWindowHost(Form form, Thread uiThread)
        {
            _form = form;
            _uiThread = uiThread;
        }

        public static async Task<CustomPaintedWindowHost> StartAsync(string title, string bannerText)
        {
            var shown = new TaskCompletionSource<Form>(TaskCreationOptions.RunContinuationsAsynchronously);

            var thread = new Thread(() =>
            {
                Application.SetHighDpiMode(HighDpiMode.SystemAware);
                Application.EnableVisualStyles();
                using var form = new OwnerDrawnBannerForm(title, bannerText);
                form.Shown += (_, _) => shown.TrySetResult(form);
                Application.Run(form);
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();

            var readyForm = await shown.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(350);
            var host = new CustomPaintedWindowHost(readyForm, thread);
            readyForm.FormClosed += (_, _) => host._closed.TrySetResult();
            return host;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_form.IsHandleCreated && !_form.IsDisposed)
                {
                    _form.BeginInvoke(new Action(() => _form.Close()));
                }
            }
            catch
            {
                // Already closing.
            }

            await Task.WhenAny(_closed.Task, Task.Delay(2000));
            if (_uiThread.IsAlive)
            {
                _uiThread.Join(500);
            }
        }
    }

    private sealed class OwnerDrawnBannerForm : Form
    {
        private readonly string _bannerText;

        public OwnerDrawnBannerForm(string title, string bannerText)
        {
            _bannerText = bannerText;
            Text = title;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(80, 80);
            ClientSize = new Size(820, 220);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            BackColor = Color.White;
            TopMost = true;
            ShowInTaskbar = true;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer,
                true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.Clear(Color.White);
            e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Segoe UI", 30f, FontStyle.Bold, GraphicsUnit.Point);
            using var brush = new SolidBrush(Color.Black);
            e.Graphics.DrawString(_bannerText, font, brush, new PointF(36f, 74f));
        }
    }
}
