using System.Net;
using System.Text;
using CIPHER.Brain;
using CIPHER.Core;
using Xunit;

namespace CIPHER.Tests;

public sealed class Stage13BrainAndOperatorTests
{
    private readonly DeterministicCommandParser _parser = new();
    private readonly CommandContext _context = new(
        "C:\\Users\\Public",
        "TestUser",
        "TEST-PC",
        new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData("zero", 0)]
    [InlineData("seven", 7)]
    [InlineData("fifteen", 15)]
    [InlineData("forty", 40)]
    [InlineData("sixty five", 65)]
    [InlineData("ninety-nine", 99)]
    [InlineData("one hundred", 100)]
    [InlineData("third", 3)]
    [InlineData("85%", 85)]
    public void SpokenNumberNormalizer_ParsesDigitsSpokenWordsAndOrdinals(string raw, int expected)
    {
        Assert.True(SpokenNumberNormalizer.TryParseZeroToHundred(raw, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("Hey CIPHER open Calculator", "open Calculator")]
    [InlineData("Hey Cypher, check system health", "check system health")]
    [InlineData("Hey Safer mute volume", "mute volume")]
    [InlineData("Hey Jarvis what is on my screen", "what is on my screen")]
    [InlineData("Jarvis, take a screenshot", "take a screenshot")]
    [InlineData("OK CIPHER list open windows", "list open windows")]
    public void WakeWordDetector_AcceptsVoskPhoneticAndJarvisWakeAliases(string transcript, string expectedRemainder)
    {
        var detector = new WakeWordDetector("Hey CIPHER");
        var result = detector.Process(transcript);

        Assert.True(result.Detected);
        Assert.Equal(expectedRemainder, result.CommandText);
    }

    [Theory]
    [InlineData("set volume to sixty five", IntentKind.ControlAudio, "set", "65")]
    [InlineData("increase volume by fifteen", IntentKind.ControlAudio, "up", "15")]
    [InlineData("mute audio", IntentKind.ControlAudio, "mute", null)]
    [InlineData("unmute speakers", IntentKind.ControlAudio, "unmute", null)]
    [InlineData("what is the volume", IntentKind.ControlAudio, "status", null)]
    [InlineData("browser switch to tab three", IntentKind.BrowserSwitchTab, "3", null)]
    [InlineData("check system health", IntentKind.CheckSystemHealth, null, null)]
    [InlineData("diagnose my pc", IntentKind.CheckSystemHealth, null, null)]
    [InlineData("list top processes", IntentKind.ListTopProcesses, null, null)]
    [InlineData("close unresponsive Chrome", IntentKind.CloseUnresponsiveApp, "Chrome", null)]
    [InlineData("list installed apps matching studio", IntentKind.ListInstalledApps, "studio", null)]
    [InlineData("find file budget.xlsx in Downloads", IntentKind.SearchFiles, "budget.xlsx", null)]
    [InlineData("find and open quarterly-report.pdf", IntentKind.FindAndOpenFile, "quarterly-report.pdf", null)]
    [InlineData("read file notes.txt", IntentKind.ReadTextFile, "notes.txt", null)]
    [InlineData("minimize Notepad", IntentKind.WindowLayoutAction, "Notepad", "minimize")]
    [InlineData("maximize active window", IntentKind.WindowLayoutAction, "active window", "maximize")]
    [InlineData("snap Notepad left", IntentKind.WindowLayoutAction, "Notepad", "snap-left")]
    [InlineData("minimize all windows", IntentKind.WindowLayoutAction, "*", "minimize-all")]
    [InlineData("list open windows", IntentKind.ListOpenWindows, null, null)]
    [InlineData("what is on my screen", IntentKind.InspectScreen, null, null)]
    [InlineData("take a screenshot", IntentKind.TakeScreenshot, null, null)]
    [InlineData("start screen tracking", IntentKind.SetScreenWatch, null, "start")]
    [InlineData("stop screen watch", IntentKind.SetScreenWatch, null, "stop")]
    [InlineData("read clipboard", IntentKind.ReadClipboard, null, null)]
    [InlineData("copy deployment ready to clipboard", IntentKind.SetClipboard, null, "deployment ready")]
    [InlineData("lock pc", IntentKind.SystemPowerSession, "lock", null)]
    [InlineData("put computer to sleep", IntentKind.SystemPowerSession, "sleep", null)]
    [InlineData("open bluetooth settings", IntentKind.OpenSystemSettings, "bluetooth", null)]
    public void Parser_RecognizesAllStage13NativeOperatorCommands(
        string input,
        IntentKind expectedIntent,
        string? expectedTarget,
        string? expectedArg)
    {
        var parsed = _parser.Parse(input, _context);

        Assert.Equal(expectedIntent, parsed.Intent);
        Assert.Equal(expectedTarget, parsed.Target);
        Assert.Equal(expectedArg, parsed.Argument);
    }

    [Fact]
    public void Policy_EnforcesSafetyInvariants_ForStage13OperatorIntents()
    {
        var fakeCatalog = new FakeInstalledAppCatalog(
            new DiscoveredApplication("Blender", @"C:\Program Files\Blender\blender.exe", "StartMenu", IsSensitive: false, "blender"),
            new DiscoveredApplication("Git Bash", @"C:\Program Files\Git\git-bash.exe", "StartMenu", IsSensitive: true, "bash"));

        var policy = new DefaultActionPolicy(fakeCatalog);

        // Normal discovered app launches without confirmation.
        var openBlender = policy.Evaluate(_parser.Parse("open Blender", _context), _context);
        Assert.True(openBlender.IsAllowed);
        Assert.Equal(RiskLevel.Low, openBlender.Risk);
        Assert.False(openBlender.RequiresConfirmation);

        // Sensitive shell/admin tool discovered in Start Menu requires explicit confirmation.
        var openGitBash = policy.Evaluate(_parser.Parse("open Git Bash", _context), _context);
        Assert.True(openGitBash.IsAllowed);
        Assert.Equal(RiskLevel.High, openGitBash.Risk);
        Assert.True(openGitBash.RequiresConfirmation);

        // Terminating an unresponsive app and locking/sleeping always require confirmation.
        var killHung = policy.Evaluate(_parser.Parse("close unresponsive Notepad", _context), _context);
        Assert.True(killHung.IsAllowed);
        Assert.Equal(RiskLevel.High, killHung.Risk);
        Assert.True(killHung.RequiresConfirmation);

        var lockPc = policy.Evaluate(_parser.Parse("lock pc", _context), _context);
        Assert.True(lockPc.IsAllowed);
        Assert.Equal(RiskLevel.High, lockPc.Risk);
        Assert.True(lockPc.RequiresConfirmation);

        // Find-and-open requires confirmation on executable extensions, not on plain documents.
        var findPdf = policy.Evaluate(_parser.Parse("find and open invoice.pdf", _context), _context);
        Assert.True(findPdf.IsAllowed);
        Assert.False(findPdf.RequiresConfirmation);

        var findPs1 = policy.Evaluate(_parser.Parse("find and open deploy.ps1", _context), _context);
        Assert.True(findPs1.IsAllowed);
        Assert.Equal(RiskLevel.High, findPs1.Risk);
        Assert.True(findPs1.RequiresConfirmation);

        // Secret/audit paths under %LocalAppData%\CIPHER are strictly blocked for ReadTextFile.
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var secretAuditPath = Path.Combine(localAppData, "CIPHER", "audit.jsonl");
            var readAudit = policy.Evaluate(_parser.Parse($"read file \"{secretAuditPath}\"", _context), _context);
            Assert.False(readAudit.IsAllowed);
        }
    }

    [Fact]
    public void EmbeddedNeuralIntentBrain_TranslatesConversationalSpeechPronounsAndWorkflows()
    {
        var brain = new EmbeddedNeuralIntentBrain(_parser);
        var brainCtx = new BrainContext(
            ActiveWindowTitle: "QuarterlyNotes - Notepad",
            ActiveProcessName: "notepad",
            LastMatchedFilePath: @"C:\Users\Public\Documents\budget.txt");

        // Natural phrasing -> canonical audio command
        var louder = brain.Resolve("could you please make it louder", _context, brainCtx);
        Assert.Equal(BrainResolutionKind.SingleCommand, louder.Kind);
        Assert.Equal("volume up", louder.ResolvedCommandText);

        // Deictic active-window layout command
        var snapThis = brain.Resolve("put this window on the left half", _context, brainCtx);
        Assert.Equal(BrainResolutionKind.SingleCommand, snapThis.Kind);
        Assert.Equal("snap \"QuarterlyNotes - Notepad\" left", snapThis.ResolvedCommandText);
        Assert.Equal(IntentKind.WindowLayoutAction, _parser.Parse(snapThis.ResolvedCommandText!, _context).Intent);

        // Deictic file follow-up using LastMatchedFilePath
        var readThatFile = brain.Resolve("please read that file", _context, brainCtx);
        Assert.Equal(BrainResolutionKind.SingleCommand, readThatFile.Kind);
        Assert.Equal(IntentKind.ReadTextFile, _parser.Parse(readThatFile.ResolvedCommandText!, _context).Intent);

        // Compound multi-step spoken instruction -> validated workflow
        var compound = brain.Resolve(
            "set volume to forty percent and then launch calculator and check system health",
            _context,
            brainCtx);
        Assert.Equal(BrainResolutionKind.Workflow, compound.Kind);
        Assert.True(WorkflowSyntax.TryParseSteps(compound.ResolvedCommandText!, out var steps));
        Assert.Equal(3, steps.Count);
        Assert.Equal(IntentKind.ControlAudio, _parser.Parse(steps[0], _context).Intent);
        Assert.Equal(IntentKind.OpenApplication, _parser.Parse(steps[1], _context).Intent);
        Assert.Equal(IntentKind.CheckSystemHealth, _parser.Parse(steps[2], _context).Intent);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11435/v1", true)]
    [InlineData("http://localhost:11434/v1", true)]
    [InlineData("http://[::1]:11435/v1", true)]
    [InlineData("https://api.openai.com/v1", false)]
    [InlineData("http://192.168.1.20:11434/v1", false)]
    [InlineData("not-a-uri", false)]
    public void LocalSlmClient_EnforcesStrictLoopbackBoundary(string endpoint, bool expectedLoopback)
    {
        Assert.Equal(expectedLoopback, LocalSlmClient.IsLoopbackEndpoint(endpoint, out _));
    }

    [Fact]
    public async Task HybridLocalBrain_ValidatesLoopbackSlmOutput_AndRejectsShellHallucinations()
    {
        // 1. Valid command returned by local SLM is accepted and parsed.
        var validHandler = new StubHttpHandler("""
            {"choices":[{"message":{"content":"COMMAND: set volume to 35"}}]}
            """);
        var validClient = new LocalSlmClient(new HttpClient(validHandler));
        await using var brainWithValidSlm = new HybridLocalBrain(
            () => (true, "http://127.0.0.1:11434/v1", "local-slm"),
            slmClient: validClient,
            parser: _parser,
            skipSlmTcpProbe: true);

        var resolved = await brainWithValidSlm.ResolveAsync(
            "configure late-night study ambiance",
            _context,
            new BrainContext(),
            CancellationToken.None);
        Assert.Equal(BrainResolutionKind.SingleCommand, resolved.Kind);
        Assert.Equal("set volume to 35", resolved.ResolvedCommandText);
        Assert.Equal("LocalSLM", resolved.EngineName);

        // 2. Forbidden 'run command ...' shell hallucination from SLM is stripped and never returned as an executable command.
        var hallucinatingHandler = new StubHttpHandler("""
            {"choices":[{"message":{"content":"COMMAND: run command del /f /q *.*"}}]}
            """);
        var hallucinatingClient = new LocalSlmClient(new HttpClient(hallucinatingHandler));
        await using var brainRejectingShell = new HybridLocalBrain(
            () => (true, "http://127.0.0.1:11434/v1", "local-slm"),
            slmClient: hallucinatingClient,
            parser: _parser,
            skipSlmTcpProbe: true);

        var rejected = await brainRejectingShell.ResolveAsync(
            "perform obscure unmapped maintenance",
            _context,
            new BrainContext(),
            CancellationToken.None);
        Assert.Equal(BrainResolutionKind.None, rejected.Kind);
    }

    private sealed class FakeInstalledAppCatalog : IInstalledAppCatalog
    {
        private readonly IReadOnlyList<DiscoveredApplication> _apps;

        public FakeInstalledAppCatalog(params DiscoveredApplication[] apps) => _apps = apps;

        public DiscoveredApplication? Resolve(string? query) =>
            _apps.FirstOrDefault(a => string.Equals(a.DisplayName, query?.Trim(), StringComparison.OrdinalIgnoreCase));

        public IReadOnlyList<DiscoveredApplication> Search(string? filter = null, int maxResults = 50) => _apps;
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly string _jsonBody;

        public StubHttpHandler(string jsonBody) => _jsonBody = jsonBody;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_jsonBody, Encoding.UTF8, "application/json")
            });
        }
    }
}
