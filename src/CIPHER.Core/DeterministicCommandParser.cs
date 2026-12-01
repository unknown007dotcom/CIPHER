using System.Text.RegularExpressions;

namespace CIPHER.Core;

/// <summary>
/// Offline deterministic intent parser. It deliberately supports a bounded command grammar so
/// CIPHER v1 can act predictably without a cloud service or generative model.
/// </summary>
public sealed class DeterministicCommandParser : ICommandParser
{
    private static readonly RegexOptions Options =
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private readonly WakeWordDetector _wakeWordDetector;

    public DeterministicCommandParser()
        : this(new WakeWordDetector())
    {
    }

    public DeterministicCommandParser(WakeWordDetector wakeWordDetector)
    {
        _wakeWordDetector = wakeWordDetector ?? throw new ArgumentNullException(nameof(wakeWordDetector));
    }

    public ParsedCommand Parse(string input, CommandContext? context = null)
    {
        var original = input?.Trim() ?? string.Empty;
        if (original.Length == 0)
        {
            return ParsedCommand.Unknown(original, string.Empty, "No command was provided.");
        }

        var wake = _wakeWordDetector.Process(original);
        var commandText = WakeWordDetector.NormalizeWhitespace(wake.CommandText);
        if (commandText.Length == 0)
        {
            return ParsedCommand.Unknown(original, commandText, "Wake phrase detected, but no command followed it.");
        }

        var matchText = commandText.Trim().TrimEnd('.', '!', '?');

        if (IsMatch(matchText, "^(help|what can you do|show commands|list commands)$"))
        {
            return Create(original, commandText, IntentKind.Help, summary: "Show supported commands", confidence: 1.0);
        }

        if (IsMatch(matchText, "^(what(?:'s| is) the time|what time is it|time|current time|tell me the time)$"))
        {
            return Create(original, commandText, IntentKind.GetTime, summary: "Get the current time", confidence: 1.0);
        }

        if (IsMatch(matchText, "^(what(?:'s| is) the date|date|current date|today(?:'s)? date|what day is it)$"))
        {
            return Create(original, commandText, IntentKind.GetDate, summary: "Get the current date", confidence: 1.0);
        }

        if (IsMatch(matchText, "^((system|computer|device) info(?:rmation)?|about this (pc|computer))$"))
        {
            return Create(original, commandText, IntentKind.GetSystemInfo, summary: "Get system information", confidence: 0.98);
        }

        if (IsMatch(matchText, "^(?:check\\s+(?:system|pc|computer)\\s+(?:health|status|issues?)|diagnose\\s+(?:my\\s+)?(?:pc|system|computer)|(?:system|pc)\\s+(?:health|diagnostics?|status)|any\\s+(?:system|pc)\\s+issues?)$"))
        {
            return Create(original, commandText, IntentKind.CheckSystemHealth, summary: "Run live PC health and issue diagnostics", confidence: 0.98);
        }

        if (IsMatch(matchText, "^(?:(?:list|show)\\s+(?:top|heavy|running)\\s+processes|what(?:'s| is)\\s+using\\s+(?:my\\s+)?(?:ram|memory|cpu)|top\\s+(?:cpu|ram|memory)\\s+processes)$"))
        {
            return Create(original, commandText, IntentKind.ListTopProcesses, summary: "List top CPU and RAM consuming processes", confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:what(?:'s| is)\\s+on\\s+(?:my\\s+)?screen|(?:describe|inspect|analyze|read)\\s+(?:my\\s+|the\\s+)?(?:screen|active\\s+window|current\\s+window)|screen\\s+summary)$"))
        {
            return Create(original, commandText, IntentKind.InspectScreen, summary: "Inspect the active window and open screen state", confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:(?:list|show)\\s+(?:all\\s+)?(?:open\\s+)?windows|what\\s+windows\\s+are\\s+open|open\\s+windows)$"))
        {
            return Create(original, commandText, IntentKind.ListOpenWindows, summary: "List all open desktop windows", confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:(?:start|enable|turn\\s+on|begin)\\s+(?:ongoing\\s+|live\\s+)?(?:screen|system)\\s+(?:tracking|watch(?:ing)?|monitoring)|watch\\s+(?:my\\s+)?screen)$"))
        {
            return Create(original, commandText, IntentKind.SetScreenWatch, argument: "start", summary: "Enable live screen and system-issue watch", confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:(?:stop|disable|turn\\s+off|end)\\s+(?:ongoing\\s+|live\\s+)?(?:screen|system)\\s+(?:tracking|watch(?:ing)?|monitoring)|stop\\s+watching\\s+(?:my\\s+)?screen)$"))
        {
            return Create(original, commandText, IntentKind.SetScreenWatch, argument: "stop", summary: "Stop live screen and system-issue watch", confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:read\\s+(?:the\\s+)?clipboard|what(?:'s| is)\\s+(?:in|on)\\s+(?:my\\s+|the\\s+)?clipboard|show\\s+clipboard)$"))
        {
            return Create(original, commandText, IntentKind.ReadClipboard, summary: "Read current text from the Windows clipboard", confidence: 0.96);
        }

        if (IsMatch(matchText, "^(?:mute|mute\\s+(?:audio|volume|sound|speakers?)|silence\\s+(?:audio|sound|volume))$"))
        {
            return Create(original, commandText, IntentKind.ControlAudio, target: "mute", risk: RiskLevel.Low, summary: "Mute system master audio", confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:unmute|unmute\\s+(?:audio|volume|sound|speakers?))$"))
        {
            return Create(original, commandText, IntentKind.ControlAudio, target: "unmute", risk: RiskLevel.Low, summary: "Unmute system master audio", confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:volume\\s+up|(?:increase|raise|turn\\s+up)\\s+(?:the\\s+)?(?:volume|sound|audio)|louder)$"))
        {
            return Create(original, commandText, IntentKind.ControlAudio, target: "up", argument: "10", risk: RiskLevel.Low, summary: "Increase system volume by 10%", confidence: 0.96);
        }

        if (IsMatch(matchText, "^(?:volume\\s+down|(?:decrease|lower|turn\\s+down)\\s+(?:the\\s+)?(?:volume|sound|audio)|quieter)$"))
        {
            return Create(original, commandText, IntentKind.ControlAudio, target: "down", argument: "10", risk: RiskLevel.Low, summary: "Decrease system volume by 10%", confidence: 0.96);
        }

        if (IsMatch(matchText, "^(?:get\\s+volume|what(?:'s| is)\\s+(?:the\\s+|my\\s+)?volume|volume\\s+level)$"))
        {
            return Create(original, commandText, IntentKind.ControlAudio, target: "status", risk: RiskLevel.Low, summary: "Check current system volume and mute state", confidence: 0.96);
        }

        if (IsMatch(matchText, "^(?:lock\\s+(?:my\\s+|the\\s+)?(?:pc|computer|screen|workstation)|lock\\s+windows)$"))
        {
            return Create(original, commandText, IntentKind.SystemPowerSession, target: "lock", risk: RiskLevel.High, summary: "Lock this Windows workstation", confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:sleep\\s+(?:my\\s+|the\\s+)?(?:pc|computer)|put\\s+(?:my\\s+|the\\s+)?(?:pc|computer|laptop)\\s+to\\s+sleep|suspend\\s+(?:pc|computer))$"))
        {
            return Create(original, commandText, IntentKind.SystemPowerSession, target: "sleep", risk: RiskLevel.High, summary: "Put this PC to sleep", confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:minimize\\s+all(?:\\s+windows)?|show\\s+desktop)$"))
        {
            return Create(original, commandText, IntentKind.WindowLayoutAction, target: "*", argument: "minimize-all", risk: RiskLevel.Medium, summary: "Minimize all open windows", confidence: 0.96);
        }

        Match match;

        match = Match(matchText, "^(?:(?<dir>increase|raise|turn\\s+up|decrease|lower|turn\\s+down)\\s+(?:the\\s+)?(?:volume|sound|audio)|volume\\s+(?<dir>up|down))\\s+by\\s+(?<step>[0-9]{1,3}|[a-zA-Z\\-\\s]+?)(?:\\s*%|\\s+percent)?$");
        if (match.Success && SpokenNumberNormalizer.TryParseZeroToHundred(match.Groups["step"].Value, out var stepPct) && stepPct >= 1)
        {
            var rawDir = match.Groups["dir"].Value.ToLowerInvariant();
            var isUp = rawDir.Contains("increase", StringComparison.Ordinal) ||
                       rawDir.Contains("raise", StringComparison.Ordinal) ||
                       rawDir.Contains("up", StringComparison.Ordinal);
            return Create(
                original,
                commandText,
                IntentKind.ControlAudio,
                target: isUp ? "up" : "down",
                argument: stepPct.ToString(),
                risk: RiskLevel.Low,
                summary: $"{(isUp ? "Increase" : "Decrease")} system volume by {stepPct}%",
                confidence: 0.97);
        }

        match = Match(matchText, "^(?:set\\s+(?:the\\s+)?(?:volume|sound|audio)\\s+(?:to\\s+)?|volume\\s+(?:to\\s+)?)(?<level>[0-9]{1,3}|[a-zA-Z\\-\\s]+?)(?:\\s*%|\\s+percent)?$");
        if (match.Success && SpokenNumberNormalizer.TryParseZeroToHundred(match.Groups["level"].Value, out var volumePercent))
        {
            return Create(
                original,
                commandText,
                IntentKind.ControlAudio,
                target: "set",
                argument: volumePercent.ToString(),
                risk: RiskLevel.Low,
                summary: $"Set system volume to {volumePercent}%",
                confidence: 0.97);
        }

        match = Match(matchText, "^(?:take|capture|save)\\s+(?:a\\s+)?screenshot(?:\\s+(?:to|as|in)\\s+(?<path>.+))?$");
        if (match.Success)
        {
            var outPath = match.Groups["path"].Success ? CleanPathTarget(match.Groups["path"].Value) : null;
            return Create(
                original,
                commandText,
                IntentKind.TakeScreenshot,
                target: string.IsNullOrWhiteSpace(outPath) ? null : outPath,
                risk: RiskLevel.Low,
                summary: outPath is null ? "Capture a desktop screenshot" : $"Capture a desktop screenshot to {outPath}",
                confidence: 0.96);
        }

        match = Match(commandText, "^(?:copy\\s+(?:text\\s+)?(?<text>.+?)\\s+to\\s+(?:the\\s+)?clipboard|set\\s+clipboard\\s+(?:to\\s+)?(?<text>.+))$");
        if (match.Success)
        {
            var clipText = PathSafety.Unquote(match.Groups["text"].Value.Trim());
            return Create(
                original,
                commandText,
                IntentKind.SetClipboard,
                argument: clipText,
                risk: RiskLevel.Low,
                summary: "Copy text to the Windows clipboard",
                confidence: 0.96);
        }

        match = Match(matchText, "^(?:list|show)\\s+installed\\s+(?:apps|applications|programs)(?:\\s+(?:matching|for|named)\\s+(?<filter>.+))?$");
        if (match.Success)
        {
            var filter = match.Groups["filter"].Success ? CleanTarget(match.Groups["filter"].Value) : null;
            return Create(
                original,
                commandText,
                IntentKind.ListInstalledApps,
                target: string.IsNullOrWhiteSpace(filter) ? null : filter,
                summary: filter is null ? "List installed applications" : $"Search installed applications for '{filter}'",
                confidence: 0.96);
        }

        match = Match(matchText, "^find\\s+(?:installed\\s+)?(?:app|application|program)\\s+(?<filter>.+)$");
        if (match.Success)
        {
            var filter = CleanTarget(match.Groups["filter"].Value);
            return Create(
                original,
                commandText,
                IntentKind.ListInstalledApps,
                target: filter,
                summary: $"Search installed applications for '{filter}'",
                confidence: 0.96);
        }

        match = Match(commandText, "^(?:find\\s+and\\s+open|search\\s+and\\s+open|open\\s+file\\s+(?:named|matching|called))\\s+(?<query>.+?)(?:\\s+(?:in|inside|from|under)\\s+(?<folder>.+))?$");
        if (match.Success)
        {
            var query = CleanPathTarget(match.Groups["query"].Value);
            var folder = match.Groups["folder"].Success ? CleanPathTarget(match.Groups["folder"].Value) : null;
            return Create(
                original,
                commandText,
                IntentKind.FindAndOpenFile,
                target: query,
                secondaryTarget: folder,
                risk: RiskLevel.Medium,
                summary: $"Find and open file matching '{query}'",
                confidence: 0.95);
        }

        match = Match(commandText, "^(?:find|search|locate)\\s+files?(?:\\s+(?:for|named|matching|called))?\\s+(?<query>.+?)(?:\\s+(?:in|inside|from|under)\\s+(?<folder>.+))?$");
        if (match.Success)
        {
            var query = CleanPathTarget(match.Groups["query"].Value);
            var folder = match.Groups["folder"].Success ? CleanPathTarget(match.Groups["folder"].Value) : null;
            return Create(
                original,
                commandText,
                IntentKind.SearchFiles,
                target: query,
                secondaryTarget: folder,
                summary: folder is null ? $"Search user files for '{query}'" : $"Search '{folder}' for '{query}'",
                confidence: 0.96);
        }

        match = Match(commandText, "^(?:read|cat|view)\\s+(?:the\\s+)?(?:text\\s+)?file\\s+(?<path>.+)$");
        if (match.Success)
        {
            var filePath = CleanPathTarget(match.Groups["path"].Value);
            return Create(
                original,
                commandText,
                IntentKind.ReadTextFile,
                target: filePath,
                summary: $"Read local text file '{filePath}'",
                confidence: 0.96);
        }

        match = Match(matchText, "^(?<verb>minimize|maximize)\\s+(?:the\\s+)?(?<target>.+)$");
        if (match.Success)
        {
            var verb = match.Groups["verb"].Value.ToLowerInvariant();
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.WindowLayoutAction,
                target: target,
                argument: verb,
                risk: RiskLevel.Low,
                summary: $"{char.ToUpperInvariant(verb[0])}{verb[1..]} '{target}'",
                confidence: 0.95);
        }

        match = Match(matchText, "^restore\\s+window\\s+(?:the\\s+)?(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.WindowLayoutAction,
                target: target,
                argument: "restore",
                risk: RiskLevel.Low,
                summary: $"Restore window '{target}'",
                confidence: 0.96);
        }

        match = Match(matchText, "^snap\\s+(?:window\\s+)?(?:the\\s+)?(?<target>.+?)\\s+(?:to\\s+(?:the\\s+)?)?(?<side>left|right)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            var side = match.Groups["side"].Value.ToLowerInvariant();
            return Create(
                original,
                commandText,
                IntentKind.WindowLayoutAction,
                target: target,
                argument: $"snap-{side}",
                risk: RiskLevel.Low,
                summary: $"Snap '{target}' to the {side} half of the screen",
                confidence: 0.96);
        }

        match = Match(matchText, "^(?:close|end|terminate)\\s+(?:unresponsive|frozen|not\\s+responding|hung)\\s+(?:app(?:lication)?\\s+|window\\s+)?(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.CloseUnresponsiveApp,
                target: target,
                risk: RiskLevel.High,
                summary: $"Terminate frozen/unresponsive application '{target}'",
                confidence: 0.96);
        }

        match = Match(matchText, "^(?:open|show)\\s+(?:windows\\s+)?(?<section>wifi|wi-fi|network|bluetooth|sound|audio|display|screen|battery|power|storage|windows\\s+update|update|installed\\s+apps|apps|privacy|taskbar|night\\s+light)\\s+settings$|^open\\s+windows\\s+update$");
        if (match.Success)
        {
            var section = match.Groups["section"].Success ? match.Groups["section"].Value.Trim().ToLowerInvariant() : "windows update";
            return Create(
                original,
                commandText,
                IntentKind.OpenSystemSettings,
                target: section,
                risk: RiskLevel.Low,
                summary: $"Open Windows '{section}' settings",
                confidence: 0.97);
        }

        match = Match(commandText, "^(?:run|execute)\\s+(?:command|cmd)\\s*[:\\-]?\\s*(?<target>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.RunCommand,
                target: CleanTarget(match.Groups["target"].Value),
                risk: RiskLevel.Critical,
                summary: "Run an arbitrary command",
                confidence: 0.99);
        }

        match = Match(commandText, "^click\\s+(?:on\\s+)?(?:the\\s+)?(?<rest>.+)$");
        if (match.Success)
        {
            var (elementName, clickWindow) = SplitWindowSuffix(
                CleanTarget(match.Groups["rest"].Value));
            return Create(
                original,
                commandText,
                IntentKind.ClickUiElement,
                target: elementName,
                secondaryTarget: clickWindow,
                risk: RiskLevel.Medium,
                summary: clickWindow is null
                    ? $"Click '{elementName}'"
                    : $"Click '{elementName}' in {clickWindow}",
                confidence: 0.94);
        }

        match = Match(commandText, "^(?:type|enter|input|write)\\s+(?<text>.+?)\\s+into\\s+(?:the\\s+)?(?<tail>.+)$");
        if (match.Success)
        {
            var (fieldName, fieldWindow) = SplitWindowSuffix(
                CleanTarget(match.Groups["tail"].Value));
            return Create(
                original,
                commandText,
                IntentKind.TypeIntoUiElement,
                target: fieldName,
                argument: match.Groups["text"].Value.Trim(),
                secondaryTarget: fieldWindow,
                risk: RiskLevel.Medium,
                summary: fieldWindow is null
                    ? $"Type text into the '{fieldName}' field"
                    : $"Type text into the '{fieldName}' field in {fieldWindow}",
                confidence: 0.94);
        }

        match = Match(commandText, "^(?:type|write|enter text)\\s*[:\\-]?\\s*(?<text>.+)$");
        if (match.Success)
        {
            var text = match.Groups["text"].Value.Trim();
            return Create(
                original,
                commandText,
                IntentKind.TypeText,
                argument: text,
                risk: RiskLevel.Medium,
                summary: "Type text into the focused control",
                confidence: 0.97);
        }

        match = Match(commandText, "^(?:press|hotkey|keyboard shortcut)\\s+(?<keys>.+)$");
        if (match.Success)
        {
            var keys = CleanTarget(match.Groups["keys"].Value);
            return Create(
                original,
                commandText,
                IntentKind.PressKeys,
                argument: keys,
                risk: RiskLevel.Medium,
                summary: $"Press {keys}",
                confidence: 0.97);
        }

        match = Match(commandText, "^(?:verify|check|confirm)\\s+(?:that\\s+|if\\s+)?(?<target>.+?)\\s+(?:still\\s+)?(?:contains|has)\\s+(?<text>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            var expectedText = PathSafety.Unquote(match.Groups["text"].Value.Trim());
            return Create(
                original,
                commandText,
                IntentKind.VerifyWindowText,
                target: target,
                argument: expectedText,
                summary: $"Verify that {target} contains the expected text",
                confidence: 0.95);
        }

        match = Match(commandText, "^(?:ocr\\s+window|read\\s+screen\\s+text\\s+(?:in|from)|capture\\s+text\\s+(?:in|from))\\s+(?:the\\s+)?(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.OcrWindowText,
                target: target,
                summary: $"Read rendered screen text in {target} via offline OCR",
                confidence: 0.95);
        }

        match = Match(commandText, "^(?:ocr|read\\s+(?:the\\s+)?text\\s+(?:in|from)\\s+image|read\\s+image(?:\\s+text)?)\\s+(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanPathTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.ReadImageText,
                target: target,
                summary: $"Read text from image {target} via offline OCR",
                confidence: 0.95);
        }

        match = Match(commandText, "^(?:(?:read|get|show)\\s+(?:the\\s+)?(?:text|contents?)\\s+(?:in|from)|(?:read|get|show)\\s+window)\\s+(?:the\\s+)?(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.ReadWindowText,
                target: target,
                summary: $"Read the text shown in {target}",
                confidence: 0.95);
        }

        match = Match(commandText, "^what does\\s+(?:the\\s+)?(?<target>.+?)\\s+say$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.ReadWindowText,
                target: target,
                summary: $"Read the text shown in {target}",
                confidence: 0.93);
        }

        match = Match(commandText, "^(?:create|make|new)\\s+(?:a\\s+)?(?:folder|directory)\\s+(?:in|inside)\\s+(?<location>.+?)\\s+(?:called|named)\\s+(?<name>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.CreateFolder,
                target: CleanPathTarget(match.Groups["location"].Value),
                argument: CleanPathTarget(match.Groups["name"].Value),
                summary: "Create a folder",
                confidence: 0.96);
        }

        match = Match(commandText, "^(?:create|make|new)\\s+(?:a\\s+)?(?:folder|directory)(?:\\s+(?:called|named))?\\s+(?<target>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.CreateFolder,
                target: CleanPathTarget(match.Groups["target"].Value),
                summary: "Create a folder",
                confidence: 0.95);
        }

        match = Match(commandText, "^(?:create|make|new)\\s+(?:a\\s+)?file(?:\\s+(?:called|named))?\\s+(?<target>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.CreateFile,
                target: CleanPathTarget(match.Groups["target"].Value),
                summary: "Create a file",
                confidence: 0.95);
        }

        match = Match(commandText, "^(?:what files are in|show me files in|list files in)\\s+(?<target>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.ListDirectory,
                target: CleanPathTarget(match.Groups["target"].Value),
                summary: "List directory contents",
                confidence: 0.97);
        }

        if (IsMatch(matchText, "^(verify|check) audit log$"))
        {
            return Create(
                original,
                commandText,
                IntentKind.VerifyAuditLog,
                summary: "Verify the local audit log",
                confidence: 0.97);
        }

        if (IsMatch(matchText, "^(list|show) quarantine$"))
        {
            return Create(
                original,
                commandText,
                IntentKind.ListQuarantine,
                summary: "List items in CIPHER quarantine",
                confidence: 0.97);
        }

        if (IsMatch(matchText, "^(?:(?:browser\\s+)?(?:list|show)\\s+(?:browser\\s+)?tabs|browser\\s+tabs)$"))
        {
            return Create(
                original,
                commandText,
                IntentKind.BrowserListTabs,
                summary: "List open browser tabs",
                confidence: 0.97);
        }

        match = Match(commandText, "^restore\\s+(?:from\\s+quarantine\\s+|quarantined\\s+)?(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.RestoreQuarantineItem,
                target: target,
                risk: RiskLevel.Medium,
                summary: $"Restore '{target}' from quarantine",
                confidence: 0.93);
        }

        match = Match(commandText, "^(?:list|show|display)(?:\\s+files)?(?:\\s+(?:in|inside|from))?\\s+(?<target>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.ListDirectory,
                target: CleanPathTarget(match.Groups["target"].Value),
                summary: "List directory contents",
                confidence: 0.93);
        }

        match = Match(commandText, "^move\\s+(?<source>.+?)\\s+to\\s+(?<destination>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.MovePath,
                target: CleanPathTarget(match.Groups["source"].Value),
                secondaryTarget: CleanPathTarget(match.Groups["destination"].Value),
                risk: RiskLevel.High,
                summary: "Move a file or folder",
                confidence: 0.94);
        }

        match = Match(commandText, "^copy\\s+(?<source>.+?)\\s+to\\s+(?<destination>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.CopyPath,
                target: CleanPathTarget(match.Groups["source"].Value),
                secondaryTarget: CleanPathTarget(match.Groups["destination"].Value),
                risk: RiskLevel.Medium,
                summary: "Copy a file or folder",
                confidence: 0.94);
        }

        match = Match(commandText, "^rename\\s+(?<source>.+?)\\s+to\\s+(?<destination>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.RenamePath,
                target: CleanPathTarget(match.Groups["source"].Value),
                secondaryTarget: CleanPathTarget(match.Groups["destination"].Value),
                risk: RiskLevel.High,
                summary: "Rename a file or folder",
                confidence: 0.94);
        }

        match = Match(commandText, "^(?:delete|remove)\\s+(?:the\\s+)?(?:file|folder|directory)?\\s*(?<target>.+)$");
        if (match.Success)
        {
            return Create(
                original,
                commandText,
                IntentKind.DeletePath,
                target: CleanPathTarget(match.Groups["target"].Value),
                risk: RiskLevel.Critical,
                summary: "Delete a file or folder",
                confidence: 0.96);
        }

        match = Match(matchText, "^(?:(?:browser\\s+)?(?:switch\\s+to|focus|activate|select)\\s+(?:browser\\s+)?tab\\s+#?(?<index>\\d+|[a-zA-Z]+)|browser\\s+tab\\s+#?(?<index>\\d+|[a-zA-Z]+))$");
        if (match.Success && SpokenNumberNormalizer.TryParseZeroToHundred(match.Groups["index"].Value, out var parsedTab) && parsedTab >= 1)
        {
            var tabNumber = parsedTab.ToString();
            return Create(
                original,
                commandText,
                IntentKind.BrowserSwitchTab,
                target: tabNumber,
                summary: $"Switch to browser tab {tabNumber}",
                confidence: 0.96);
        }

        match = Match(commandText, "^(?:switch to|focus|activate|go to)\\s+(?:the\\s+)?(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            if (commandText.StartsWith("go to ", StringComparison.OrdinalIgnoreCase) &&
                (LooksLikeUrl(target) || HasUrlScheme(target)))
            {
                return Create(
                    original,
                    commandText,
                    IntentKind.OpenWebsite,
                    target: target,
                    risk: RiskLevel.Medium,
                    summary: $"Open website {target}",
                    confidence: 0.95);
            }

            return Create(
                original,
                commandText,
                IntentKind.SwitchWindow,
                target: target,
                summary: $"Switch to {target}",
                confidence: 0.96);
        }

        match = Match(matchText, "^(?:browser\\s+)?close\\s+(?:the\\s+)?(?:current\\s+|active\\s+)?(?:browser\\s+)?tab(?:\\s+#?(?<index>\\d+|[a-zA-Z]+))?$");
        if (match.Success)
        {
            string? tabNumber = null;
            if (match.Groups["index"].Success)
            {
                if (!SpokenNumberNormalizer.TryParseZeroToHundred(match.Groups["index"].Value, out var closeIdx) || closeIdx < 1)
                {
                    tabNumber = match.Groups["index"].Value;
                }
                else
                {
                    tabNumber = closeIdx.ToString();
                }
            }

            return Create(
                original,
                commandText,
                IntentKind.BrowserCloseTab,
                target: tabNumber,
                risk: RiskLevel.Medium,
                summary: tabNumber is null ? "Close the active browser tab" : $"Close browser tab {tabNumber}",
                confidence: 0.96);
        }

        match = Match(commandText, "^(?:close|quit|exit)\\s+(?:the\\s+)?(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.CloseApplication,
                target: target,
                risk: RiskLevel.Medium,
                summary: $"Close {target}",
                confidence: 0.95);
        }

        match = Match(commandText, "^(?:ask\\s+(?:the\\s+)?ai(?:\\s+to)?|delegate(?:\\s+to\\s+(?:the\\s+)?ai)?)[:,]?\\s+(?<prompt>.+)$");
        if (match.Success)
        {
            var prompt = match.Groups["prompt"].Value.Trim();
            return Create(
                original,
                commandText,
                IntentKind.AskExternalAi,
                target: prompt,
                risk: RiskLevel.High,
                summary: $"Ask external AI: {TruncateForSummary(prompt)}",
                confidence: 0.95);
        }

        match = Match(commandText, "^(?:open website|browse to|go to|navigate to|visit)\\s+(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.OpenWebsite,
                target: target,
                risk: RiskLevel.Medium,
                summary: $"Open website {target}",
                confidence: 0.96);
        }

        if (IsMatch(matchText, "^(read|get|show)( the)?( web ?page| page)( title| text| content)?$") ||
            IsMatch(matchText, "^what is the page( title| text)?$"))
        {
            var wantsTitle = matchText.Contains("title", StringComparison.OrdinalIgnoreCase);
            return Create(
                original,
                commandText,
                IntentKind.ReadWebPage,
                argument: wantsTitle ? "title" : "text",
                summary: wantsTitle ? "Read the current page title" : "Read the current page text",
                confidence: 0.95);
        }

        match = Match(commandText, "^browser click\\s+(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.BrowserClickElement,
                target: target,
                risk: RiskLevel.Medium,
                summary: $"Click '{target}' in the browser",
                confidence: 0.94);
        }

        match = Match(commandText, "^browser fill\\s+(?<target>.+?)\\s+with\\s+(?<text>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.BrowserFillField,
                target: target,
                argument: match.Groups["text"].Value.Trim(),
                risk: RiskLevel.Medium,
                summary: $"Fill the '{target}' field in the browser",
                confidence: 0.94);
        }

        match = Match(commandText, "^(?:browser\\s+upload|upload\\s+file)\\s+(?<file>.+?)\\s+(?:to|into)\\s+(?:the\\s+)?(?<field>.+)$");
        if (match.Success)
        {
            var filePath = CleanPathTarget(match.Groups["file"].Value);
            var field = CleanTarget(match.Groups["field"].Value);
            return Create(
                original,
                commandText,
                IntentKind.BrowserUploadFile,
                target: field,
                argument: filePath,
                risk: RiskLevel.High,
                summary: $"Upload '{filePath}' into '{field}' in the browser",
                confidence: 0.95);
        }

        match = Match(commandText, "^browser download\\s+(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            return Create(
                original,
                commandText,
                IntentKind.BrowserDownload,
                target: target,
                risk: RiskLevel.Medium,
                summary: $"Download via '{target}' in the browser",
                confidence: 0.94);
        }

        match = Match(commandText, "^(?:(?:browser\\s+)?(?:open\\s+)?new\\s+(?:browser\\s+)?tab|browser\\s+new\\s+tab)(?:\\s+(?:at\\s+|for\\s+|to\\s+)?(?<url>.+))?$");
        if (match.Success)
        {
            var rawUrl = match.Groups["url"].Success ? CleanTarget(match.Groups["url"].Value) : null;
            var url = string.IsNullOrWhiteSpace(rawUrl) ? null : rawUrl;
            return Create(
                original,
                commandText,
                IntentKind.BrowserNewTab,
                target: url,
                risk: url is null ? RiskLevel.Low : RiskLevel.Medium,
                summary: url is null ? "Open a new blank browser tab" : $"Open {url} in a new browser tab",
                confidence: 0.95);
        }

        match = Match(commandText, "^(?:open|launch|start)\\s+(?:the\\s+)?(?<target>.+)$");
        if (match.Success)
        {
            var target = CleanTarget(match.Groups["target"].Value);
            if (LooksLikeUrl(target))
            {
                return Create(
                    original,
                    commandText,
                    IntentKind.OpenWebsite,
                    target: target,
                    risk: RiskLevel.Medium,
                    summary: $"Open website {target}",
                    confidence: 0.94);
            }

            if (LooksLikePath(target))
            {
                return Create(
                    original,
                    commandText,
                    IntentKind.OpenPath,
                    target: CleanPathTarget(target),
                    summary: $"Open {target}",
                    confidence: 0.95);
            }

            return Create(
                original,
                commandText,
                IntentKind.OpenApplication,
                target: target,
                summary: $"Open {target}",
                confidence: 0.95);
        }

        return ParsedCommand.Unknown(
            original,
            commandText,
            "I could not map that request to a supported offline command.");
    }

    private static ParsedCommand Create(
        string original,
        string normalized,
        IntentKind intent,
        string? target = null,
        string? argument = null,
        string? secondaryTarget = null,
        RiskLevel risk = RiskLevel.Low,
        string summary = "",
        double confidence = 0.0)
    {
        return new ParsedCommand(
            original,
            normalized,
            intent,
            target,
            argument,
            secondaryTarget,
            confidence,
            risk,
            summary);
    }

    private static Match Match(string input, string pattern)
    {
        return Regex.Match(input, pattern, Options);
    }

    private static bool IsMatch(string input, string pattern)
    {
        return Regex.IsMatch(input, pattern, Options);
    }

    private static string TruncateForSummary(string value, int maxLength = 60)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength].TrimEnd() + "…";
    }

    private static string CleanTarget(string value)
    {
        var result = PathSafety.Unquote(WakeWordDetector.NormalizeWhitespace(value));
        if (result.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
        {
            result = result[4..];
        }

        return result.Trim().TrimEnd('.', ',', ';');
    }

    /// <summary>
    /// Splits "element name in Window Title" into its parts. The separator match is greedy so
    /// element names that themselves contain " in " (for example "Sign in button") stay intact
    /// and only the last " in " introduces the window title.
    /// </summary>
    private static (string Name, string? Window) SplitWindowSuffix(string value)
    {
        var windowMatch = Regex.Match(value, "^(?<head>.+)\\s+in\\s+(?<window>.+)$", Options);
        if (!windowMatch.Success)
        {
            return (value.Trim(), null);
        }

        return (
            windowMatch.Groups["head"].Value.Trim(),
            CleanTarget(windowMatch.Groups["window"].Value));
    }

    private static string CleanPathTarget(string value)
    {
        return PathSafety.Unquote(WakeWordDetector.NormalizeWhitespace(value)).Trim();
    }

    private static readonly HashSet<string> WebTopLevelDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "org", "net", "io", "dev", "ai", "app", "co", "edu", "gov",
        "info", "me", "us", "uk", "de", "jp", "in", "au", "ca", "xyz", "online", "site"
    };

    private static bool LooksLikeUrl(string value)
    {
        var result = PathSafety.Unquote(value.Trim());
        if (result.Contains(' '))
        {
            return false;
        }

        if (result.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            result.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            result.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Bare domain such as example.com or learn.microsoft.com/docs — but not a
        // local file name like notes.txt (txt is not a web TLD in the list above).
        var host = result.Split('/', '?', '#')[0];
        var lastDot = host.LastIndexOf('.');
        return lastDot > 0 &&
               lastDot < host.Length - 1 &&
               WebTopLevelDomains.Contains(host[(lastDot + 1)..]);
    }

    private static bool HasUrlScheme(string value)
    {
        var result = PathSafety.Unquote(value.Trim());
        if (result.Contains(' '))
        {
            return false;
        }

        return result.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
               result.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
               result.StartsWith("vbscript:", StringComparison.OrdinalIgnoreCase) ||
               result.Contains("://", StringComparison.Ordinal);
    }

    private static bool LooksLikePath(string value)
    {
        var result = PathSafety.Unquote(value);
        return Regex.IsMatch(result, "^(?:[a-zA-Z]:\\\\|\\\\\\\\|\\.\\.\\\\|\\.\\\\|%[^%]+%)") ||
               result.Contains('\\') ||
               result.Contains('/') && Regex.IsMatch(result, "\\.[a-zA-Z0-9]{1,10}$");
    }
}
