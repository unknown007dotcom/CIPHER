using System.Text.RegularExpressions;
using CIPHER.Core;

namespace CIPHER.Brain;

/// <summary>
/// Zero-footprint (<c>&lt; 1 ms</c>, 0 MB external weights) local semantic intent &amp; slot engine.
/// Handles casual spoken English, Vosk STT homophones, spoken numbers, compound multi-step
/// speech ("open notepad and then type hello"), and deictic context ("minimize this window",
/// "open that file") completely offline.
/// </summary>
public sealed class EmbeddedNeuralIntentBrain
{
    private static readonly RegexOptions RxOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly (Regex Pattern, string Replacement)[] SpeechNormalizations =
    {
        (new Regex("\\b(?:note\\s+pad|no\\s+pad)\\b", RxOptions), "Notepad"),
        (new Regex("\\b(?:vs\\s+code|visual\\s+studio\\s+code)\\b", RxOptions), "Visual Studio Code"),
        (new Regex("\\b(?:tax\\s+manager|task\\s+manger)\\b", RxOptions), "Task Manager"),
        (new Regex("\\b(?:file\\s+explore|windows\\s+explorer)\\b", RxOptions), "File Explorer"),
        (new Regex("\\bwi\\s+fi\\b", RxOptions), "wifi"),
        (new Regex("\\bblue\\s+tooth\\b", RxOptions), "bluetooth"),
        (new Regex("\\bscreen\\s+shot\\b", RxOptions), "screenshot")
    };

    private static readonly Regex PolitePrefix = new(
        "^(?:(?:hey|ok|okay|yo)\\s+(?:cipher|cypher|safer|sifer|jarvis)[,\\s]+)*" +
        "(?:(?:jarvis|cipher|buddy|sir)[,\\s]+)*" +
        "(?:(?:can|could|would|will)\\s+you(?:\\s+please|\\s+kindly)?\\s+|" +
        "please\\s+(?:go\\s+ahead\\s+and\\s+)?|" +
        "go\\s+ahead\\s+and\\s+|" +
        "i\\s+(?:want|need)\\s+you\\s+to\\s+|" +
        "i(?:'d|\\s+would)\\s+like\\s+(?:you\\s+)?to\\s+)",
        RxOptions);

    private static readonly Regex PoliteSuffix = new(
        "\\s+(?:for\\s+me(?:\\s+please)?|right\\s+now|please|thanks|thank\\s+you|sir)\\s*[.!?]*$",
        RxOptions);

    private static readonly string[] ActionClauseLeadVerbs =
    {
        "open ", "launch ", "start ", "close ", "quit ", "switch to ", "focus ",
        "minimize ", "maximize ", "restore window ", "snap ",
        "mute", "unmute", "set volume", "volume ", "turn up", "turn down", "louder", "quieter",
        "check ", "diagnose ", "inspect ", "what is on", "what's on", "list ", "show ",
        "take screenshot", "take a screenshot", "capture screenshot",
        "find ", "search ", "read ", "verify ", "ocr ", "type ", "press ", "click ",
        "lock ", "sleep ", "copy ", "watch "
    };

    private sealed record IntentExemplar(
        string CanonicalCommand,
        string[] Phrases,
        string[] AnchorWords);

    private static readonly IntentExemplar[] Exemplars =
    {
        new(
            "check system health",
            new[]
            {
                "why is my computer running so slow",
                "why is my pc lagging or freezing",
                "is anything wrong with my system",
                "check my computer for issues and problems",
                "run a full pc health diagnostic check",
                "how is my system doing right now",
                "check cpu ram disk battery and frozen apps",
                "any errors or crashes on my computer"
            },
            new[] { "slow", "lag", "lagging", "health", "issue", "issues", "wrong", "problem", "problems", "diagnose", "diagnostic", "status", "error", "errors", "crash", "crashes", "battery", "disk" }),
        new(
            "list top processes",
            new[]
            {
                "what is hogging my memory and ram",
                "which app is eating all my cpu",
                "show me the heaviest background processes",
                "what programs are using the most resources",
                "memory usage by process"
            },
            new[] { "ram", "memory", "cpu", "hogging", "eating", "processes", "heaviest", "resources", "usage" }),
        new(
            "what is on my screen",
            new[]
            {
                "what am i looking at right now",
                "tell me what is currently on my screen",
                "read everything visible on the screen",
                "summarize the current active window on screen",
                "what is happening on my display"
            },
            new[] { "screen", "looking", "display", "visible", "active", "current" }),
        new(
            "list open windows",
            new[]
            {
                "what windows and apps are currently open",
                "show all running desktop windows",
                "which programs do i have open right now"
            },
            new[] { "windows", "open", "running" }),
        new(
            "list installed apps",
            new[]
            {
                "what applications are installed on this pc",
                "show me all installed programs and software",
                "list every app on my computer"
            },
            new[] { "installed", "programs", "software", "applications" }),
        new(
            "start screen tracking",
            new[]
            {
                "keep an eye on my screen and system issues",
                "monitor my screen and alert me if anything freezes",
                "turn on live background screen tracking",
                "watch my computer continuously"
            },
            new[] { "watch", "monitor", "tracking", "eye", "continuously", "alert" }),
        new(
            "stop screen tracking",
            new[]
            {
                "stop watching my screen",
                "turn off screen monitoring and tracking",
                "disable live screen watch"
            },
            new[] { "stop", "disable", "off", "watching", "tracking", "monitoring" }),
        new(
            "volume up",
            new[]
            {
                "make it louder",
                "turn the sound way up",
                "boost the speaker volume",
                "raise audio level"
            },
            new[] { "louder", "volume", "sound", "audio", "speaker", "up", "raise", "boost" }),
        new(
            "volume down",
            new[]
            {
                "make it quieter",
                "turn the sound down a bit",
                "lower the speaker volume",
                "reduce audio level"
            },
            new[] { "quieter", "softer", "lower", "down", "reduce", "volume", "sound", "audio" }),
        new(
            "mute",
            new[]
            {
                "silence the computer audio",
                "turn off the sound completely",
                "mute the speakers",
                "shush audio off"
            },
            new[] { "mute", "silence", "quiet", "sound", "audio", "speakers" }),
        new(
            "unmute",
            new[]
            {
                "turn the sound back on",
                "restore speaker audio",
                "unmute my computer"
            },
            new[] { "unmute", "sound", "audio", "restore" }),
        new(
            "take screenshot",
            new[]
            {
                "grab a picture of my screen",
                "save a screenshot of the desktop",
                "take a screen capture"
            },
            new[] { "screenshot", "capture", "picture", "snap" }),
        new(
            "minimize all windows",
            new[]
            {
                "clear my screen and show the desktop",
                "hide all open windows",
                "minimize everything on screen"
            },
            new[] { "desktop", "minimize", "everything", "clear", "all" }),
        new(
            "read clipboard",
            new[]
            {
                "what did i just copy to the clipboard",
                "tell me what text is in my clipboard",
                "paste or read clipboard contents"
            },
            new[] { "clipboard", "copied", "paste" }),
        new(
            "what time is it",
            new[]
            {
                "do you have the current time",
                "tell me what time it is"
            },
            new[] { "time", "clock" }),
        new(
            "what is the date",
            new[]
            {
                "what is todays date and day of the week",
                "tell me the calendar date today"
            },
            new[] { "date", "today", "todays", "day", "calendar" })
    };

    private readonly DeterministicCommandParser _parser;

    public EmbeddedNeuralIntentBrain(DeterministicCommandParser? parser = null)
    {
        _parser = parser ?? new DeterministicCommandParser();
    }

    public BrainResolution Resolve(
        string? rawInput,
        CommandContext commandContext,
        BrainContext brainContext)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return new BrainResolution(BrainResolutionKind.None);
        }

        var normalized = NormalizeSpeech(rawInput);
        var clauses = SplitCompoundSpeech(normalized);

        if (clauses.Count > 1)
        {
            var resolvedSteps = new List<string>(clauses.Count);
            var minConf = 1.0;
            foreach (var clause in clauses)
            {
                var single = ResolveSingleClause(clause, commandContext, brainContext);
                if (single.Kind != BrainResolutionKind.SingleCommand ||
                    string.IsNullOrWhiteSpace(single.ResolvedCommandText))
                {
                    resolvedSteps.Clear();
                    break;
                }

                resolvedSteps.Add(single.ResolvedCommandText);
                minConf = Math.Min(minConf, single.Confidence);
            }

            if (resolvedSteps.Count > 1)
            {
                return new BrainResolution(
                    BrainResolutionKind.Workflow,
                    ResolvedCommandText: WorkflowSyntax.FormatWorkflowCommand(resolvedSteps),
                    WorkflowSteps: resolvedSteps,
                    EngineName: "EmbeddedNLU",
                    Confidence: minConf);
            }
        }

        return ResolveSingleClause(normalized, commandContext, brainContext);
    }

    private BrainResolution ResolveSingleClause(
        string clause,
        CommandContext commandContext,
        BrainContext brainContext)
    {
        var cleaned = StripPoliteness(clause);
        if (cleaned.Length == 0)
        {
            return new BrainResolution(BrainResolutionKind.None);
        }

        // 1. Deictic / pronoun resolution using live window & file context.
        var contextual = ApplyDeicticContext(cleaned, brainContext);

        // 2. Re-try deterministic parser after speech normalization + politeness stripping + deictics.
        var directParsed = _parser.Parse(contextual, commandContext);
        if (directParsed.Intent != IntentKind.Unknown)
        {
            return new BrainResolution(
                BrainResolutionKind.SingleCommand,
                ResolvedCommandText: contextual,
                EngineName: "EmbeddedNLU",
                Confidence: 0.92);
        }

        // 3. Parametric slot extraction for natural spoken forms.
        if (TryExtractSlotCommand(contextual, brainContext, out var slotCommand, out var slotConfidence))
        {
            var verifySlot = _parser.Parse(slotCommand, commandContext);
            if (verifySlot.Intent != IntentKind.Unknown)
            {
                return new BrainResolution(
                    BrainResolutionKind.SingleCommand,
                    ResolvedCommandText: slotCommand,
                    EngineName: "EmbeddedNLU",
                    Confidence: slotConfidence);
            }
        }

        // 4. Hybrid word + character-trigram cosine similarity over curated intent exemplars.
        var queryTokens = TokenizeWords(contextual);
        if (queryTokens.Count == 0)
        {
            return new BrainResolution(BrainResolutionKind.None);
        }

        var queryTrigrams = ExtractCharTrigrams(contextual);
        string? bestCommand = null;
        var bestScore = 0.0;

        foreach (var exemplar in Exemplars)
        {
            if (!exemplar.AnchorWords.Any(anchor => queryTokens.Contains(anchor)))
            {
                continue;
            }

            foreach (var sample in exemplar.Phrases)
            {
                var wordSim = JaccardOrCosineWordScore(queryTokens, TokenizeWords(sample));
                var trigramSim = CosineSetScore(queryTrigrams, ExtractCharTrigrams(sample));
                var combined = (wordSim * 0.65) + (trigramSim * 0.35);
                if (combined > bestScore)
                {
                    bestScore = combined;
                    bestCommand = exemplar.CanonicalCommand;
                }
            }
        }

        if (bestCommand is not null && bestScore >= 0.44)
        {
            return new BrainResolution(
                BrainResolutionKind.SingleCommand,
                ResolvedCommandText: bestCommand,
                EngineName: "EmbeddedNLU",
                Confidence: Math.Round(Math.Min(0.95, bestScore + 0.18), 2));
        }

        return new BrainResolution(BrainResolutionKind.None);
    }

    private static string ApplyDeicticContext(string text, BrainContext context)
    {
        if (!string.IsNullOrWhiteSpace(context.LastMatchedFilePath))
        {
            if (Regex.IsMatch(text, "^(?:open|launch)\\s+(?:that\\s+file|the\\s+file|it)$", RxOptions))
            {
                return $"open \"{context.LastMatchedFilePath}\"";
            }

            if (Regex.IsMatch(text, "^(?:read|view|show)\\s+(?:that\\s+file|the\\s+file|it)$", RxOptions))
            {
                return $"read file \"{context.LastMatchedFilePath}\"";
            }
        }

        if (!string.IsNullOrWhiteSpace(context.ActiveWindowTitle))
        {
            var win = context.ActiveWindowTitle;
            if (Regex.IsMatch(text, "^minimize\\s+(?:this(?:\\s+window|\\s+app)?|current\\s+window|active\\s+window|it)$", RxOptions))
            {
                return $"minimize {win}";
            }

            if (Regex.IsMatch(text, "^maximize\\s+(?:this(?:\\s+window|\\s+app)?|current\\s+window|active\\s+window|it)$", RxOptions))
            {
                return $"maximize {win}";
            }

            if (Regex.IsMatch(text, "^(?:close|quit)\\s+(?:this(?:\\s+window|\\s+app)?|current\\s+window|active\\s+window|it)$", RxOptions))
            {
                return $"close {win}";
            }

            var snapMatch = Regex.Match(text, "^(?:snap|put|move)\\s+(?:this(?:\\s+window)?|it)\\s+(?:(?:to|on)\\s+(?:the\\s+)?)?(?<side>left|right)(?:\\s+half|\\s+side)?$", RxOptions);
            if (snapMatch.Success)
            {
                return $"snap \"{win}\" {snapMatch.Groups["side"].Value.ToLowerInvariant()}";
            }

            if (Regex.IsMatch(text, "^(?:what\\s+does\\s+(?:this(?:\\s+window)?|it)\\s+say|read\\s+(?:this(?:\\s+window)?|it))$", RxOptions))
            {
                return $"read window {win}";
            }
        }

        return text;
    }

    private static bool TryExtractSlotCommand(
        string text,
        BrainContext context,
        out string command,
        out double confidence)
    {
        command = string.Empty;
        confidence = 0;

        // Natural volume with percentage or number words: "turn volume to forty five", "audio at 30%"
        var volMatch = Regex.Match(
            text,
            "(?:volume|sound|audio)\\s+(?:level\\s+)?(?:to|at)\\s+(?<num>[0-9]{1,3}|[a-zA-Z\\-\\s]+?)(?:\\s*%|\\s+percent)?$",
            RxOptions);
        if (volMatch.Success && SpokenNumberNormalizer.TryParseZeroToHundred(volMatch.Groups["num"].Value, out var vol))
        {
            command = $"set volume to {vol}";
            confidence = 0.9;
            return true;
        }

        // Natural file search: "where is my budget.xlsx", "look for resume pdf", "find my taxes"
        var whereFile = Regex.Match(
            text,
            "^(?:where\\s+is(?:\\s+my)?|look\\s+for(?:\\s+my)?|find\\s+my\\s+file|locate\\s+my)\\s+(?<q>.+)$",
            RxOptions);
        if (whereFile.Success)
        {
            var q = whereFile.Groups["q"].Value.Trim().Trim('"', '\'', '.', '?');
            if (q.Length > 0)
            {
                command = $"find file {q}";
                confidence = 0.86;
                return true;
            }
        }

        // Natural app launch phrasing: "fire up Calculator", "bring up Notepad", "pull up Task Manager"
        var fireUp = Regex.Match(
            text,
            "^(?:fire\\s+up|bring\\s+up|pull\\s+up|boot\\s+up|run\\s+app)\\s+(?<app>.+)$",
            RxOptions);
        if (fireUp.Success)
        {
            command = $"open {fireUp.Groups["app"].Value.Trim()}";
            confidence = 0.88;
            return true;
        }

        // Natural snap without window name when active window is known: "snap left" / "put window on the right"
        if (!string.IsNullOrWhiteSpace(context.ActiveWindowTitle))
        {
            var quickSnap = Regex.Match(
                text,
                "^(?:snap(?:\\s+window)?|move\\s+window|put\\s+window)\\s+(?:to\\s+(?:the\\s+)?|on\\s+(?:the\\s+)?)?(?<side>left|right)(?:\\s+half|\\s+side)?$",
                RxOptions);
            if (quickSnap.Success)
            {
                command = $"snap {context.ActiveWindowTitle} {quickSnap.Groups["side"].Value.ToLowerInvariant()}";
                confidence = 0.87;
                return true;
            }
        }

        return false;
    }

    private static List<string> SplitCompoundSpeech(string input)
    {
        var firstPass = Regex.Split(
            input,
            "\\s+(?:and\\s+then|then\\s+after\\s+that|after\\s+that|followed\\s+by)\\s+",
            RxOptions);

        var result = new List<string>();
        foreach (var segment in firstPass)
        {
            // Also split on " then " or " and " ONLY when the right side begins with a clear action verb.
            var subSegments = SplitOnVerbAnchoredConnector(segment);
            foreach (var sub in subSegments)
            {
                var trimmed = sub.Trim();
                if (trimmed.Length > 0)
                {
                    result.Add(trimmed);
                }
            }
        }

        return result;
    }

    private static List<string> SplitOnVerbAnchoredConnector(string text)
    {
        var parts = new List<string>();
        var remaining = text;

        while (true)
        {
            var match = Regex.Match(remaining, "\\s+(?:and|then)\\s+", RxOptions);
            var splitDone = false;
            while (match.Success)
            {
                var right = StripPoliteness(remaining[(match.Index + match.Length)..]);
                if (StartsWithActionVerb(right))
                {
                    parts.Add(remaining[..match.Index]);
                    remaining = remaining[(match.Index + match.Length)..];
                    splitDone = true;
                    break;
                }

                match = match.NextMatch();
            }

            if (!splitDone)
            {
                parts.Add(remaining);
                break;
            }
        }

        return parts;
    }

    private static bool StartsWithActionVerb(string clause)
    {
        foreach (var prefix in ActionClauseLeadVerbs)
        {
            if (clause.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeSpeech(string input)
    {
        var result = WakeWordDetector.NormalizeWhitespace(input);
        foreach (var (pattern, replacement) in SpeechNormalizations)
        {
            result = pattern.Replace(result, replacement);
        }

        return result;
    }

    private static string StripPoliteness(string input)
    {
        var s = PolitePrefix.Replace(input.Trim(), string.Empty);
        s = PoliteSuffix.Replace(s, string.Empty);
        return s.Trim().TrimEnd('.', '!', '?');
    }

    private static HashSet<string> TokenizeWords(string text)
    {
        var matches = Regex.Matches(text.ToLowerInvariant(), "[a-z0-9]+");
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in matches)
        {
            if (m.Value.Length > 1 || char.IsDigit(m.Value[0]))
            {
                set.Add(m.Value);
            }
        }

        return set;
    }

    private static HashSet<string> ExtractCharTrigrams(string text)
    {
        var compact = Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9 ]", string.Empty);
        var padded = $" {compact} ";
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i <= padded.Length - 3; i++)
        {
            set.Add(padded.Substring(i, 3));
        }

        return set;
    }

    private static double JaccardOrCosineWordScore(HashSet<string> a, HashSet<string> b)
        => CosineSetScore(a, b);

    private static double CosineSetScore(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0)
        {
            return 0;
        }

        var intersection = 0;
        foreach (var item in a)
        {
            if (b.Contains(item))
            {
                intersection++;
            }
        }

        return intersection / Math.Sqrt((double)a.Count * b.Count);
    }
}
