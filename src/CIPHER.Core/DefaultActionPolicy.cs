using System.Text;

namespace CIPHER.Core;

/// <summary>Fail-closed policy for deterministic commands.</summary>
public sealed class DefaultActionPolicy : IActionPolicy
{
    private static readonly HashSet<string> PrivilegedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe",
        ".msi",
        ".bat",
        ".cmd",
        ".ps1",
        ".vbs",
        ".js",
        ".com",
        ".scr"
    };

    private readonly IInstalledAppCatalog? _installedAppCatalog;

    public DefaultActionPolicy(IInstalledAppCatalog? installedAppCatalog = null)
    {
        _installedAppCatalog = installedAppCatalog;
    }

    public PolicyDecision Evaluate(ParsedCommand command, CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(context);

        switch (command.Intent)
        {
            case IntentKind.Unknown:
                return Block(RiskLevel.Low, "The command was not recognized, so nothing was executed.");

            case IntentKind.RunCommand:
                return Block(
                    RiskLevel.Critical,
                    "Arbitrary shell execution is disabled in CIPHER v1. Use a structured command instead.");

            case IntentKind.DeletePath:
                if (PathSafety.IsProtectedPath(command.Target, out var deleteReason, context.WorkingDirectory))
                {
                    return Block(RiskLevel.Critical, deleteReason);
                }

                return Allow(
                    RiskLevel.Critical,
                    requiresConfirmation: true,
                    "Deleting data requires explicit confirmation. CIPHER will move the item to its reversible quarantine folder.");

            case IntentKind.MovePath:
            case IntentKind.RenamePath:
                if (PathSafety.IsProtectedPath(command.Target, out var sourceReason, context.WorkingDirectory))
                {
                    return Block(RiskLevel.High, sourceReason);
                }

                var moveDestination = PathSafety.ResolveDestinationPath(
                    command.Target,
                    command.SecondaryTarget,
                    context.WorkingDirectory);
                if (PathSafety.IsProtectedPath(moveDestination, out var destinationReason, context.WorkingDirectory))
                {
                    return Block(RiskLevel.High, destinationReason);
                }

                if (IsSelfSubdirectoryOperation(command.Target, moveDestination, context.WorkingDirectory))
                {
                    return Block(RiskLevel.High, "A folder cannot be moved or renamed into one of its own subfolders.");
                }

                return Allow(
                    RiskLevel.High,
                    requiresConfirmation: true,
                    "Moving or renaming data requires explicit confirmation.");

            case IntentKind.CopyPath:
                if (string.IsNullOrWhiteSpace(command.Target))
                {
                    return Block(RiskLevel.Medium, "No source path was supplied.");
                }

                var copyDestination = PathSafety.ResolveDestinationPath(
                    command.Target,
                    command.SecondaryTarget,
                    context.WorkingDirectory);
                if (PathSafety.IsProtectedPath(copyDestination, out var copyReason, context.WorkingDirectory))
                {
                    return Block(RiskLevel.Medium, copyReason);
                }

                if (IsSelfSubdirectoryOperation(command.Target, copyDestination, context.WorkingDirectory))
                {
                    return Block(RiskLevel.Medium, "A folder cannot be copied into one of its own subfolders.");
                }

                return Allow(RiskLevel.Medium, false, "Copying creates new data but does not alter the source.");

            case IntentKind.CreateFolder:
            case IntentKind.CreateFile:
                var createTarget = PathSafety.ResolveCreateTargetPath(
                    command.Target,
                    command.Argument,
                    context.WorkingDirectory);
                if (PathSafety.IsProtectedPath(createTarget, out var createReason, context.WorkingDirectory))
                {
                    return Block(RiskLevel.Medium, createReason);
                }

                return Allow(command.Risk, false, "The target is outside protected Windows locations.");

            case IntentKind.OpenApplication:
                var application = ApplicationCatalog.Resolve(command.Target);
                if (application?.IsSensitive == true)
                {
                    return Allow(
                        RiskLevel.High,
                        requiresConfirmation: true,
                        $"'{application.DisplayName}' can change system state and requires confirmation.");
                }

                if (application is null)
                {
                    var discovered = _installedAppCatalog?.Resolve(command.Target);
                    if (discovered is not null)
                    {
                        return discovered.IsSensitive
                            ? Allow(
                                RiskLevel.High,
                                requiresConfirmation: true,
                                $"'{discovered.DisplayName}' can change system state and requires confirmation.")
                            : Allow(
                                RiskLevel.Low,
                                requiresConfirmation: false,
                                $"Launching installed application '{discovered.DisplayName}' ({discovered.Source}) is permitted.");
                    }

                    // Unknown names are resolved by the Windows shell, which can find more
                    // than the user may expect (PATH entries, registered handlers). Ask first.
                    return Allow(
                        RiskLevel.Medium,
                        requiresConfirmation: true,
                        $"'{command.Target}' is not one of CIPHER's known applications. Confirm that you want to launch it.");
                }

                return Allow(RiskLevel.Low, false, "Launching a known or user-requested application is permitted.");

            case IntentKind.OpenPath:
                if (!string.IsNullOrWhiteSpace(command.Target) &&
                    PrivilegedExtensions.Contains(Path.GetExtension(PathSafety.Unquote(command.Target))))
                {
                    return Allow(
                        RiskLevel.High,
                        requiresConfirmation: true,
                        "Opening an executable or script requires explicit confirmation.");
                }

                return Allow(RiskLevel.Medium, false, "Opening a non-executable path with its registered handler is permitted.");

            case IntentKind.PressKeys:
                if (IsDangerousShortcut(command.Argument))
                {
                    return Allow(
                        RiskLevel.High,
                        requiresConfirmation: true,
                        "This shortcut can close windows or open privileged system UI and requires confirmation.");
                }

                return Allow(RiskLevel.Medium, false, "The keyboard shortcut was explicitly requested.");

            case IntentKind.CloseApplication:
                return Allow(
                    RiskLevel.Medium,
                    false,
                    "CIPHER requests a graceful close and never force-kills the target in v1.");

            case IntentKind.TypeText:
                return Allow(RiskLevel.Medium, false, "Text entry was explicitly requested for the currently focused control.");

            case IntentKind.ClickUiElement:
                if (IsDangerousElementName(command.Target))
                {
                    return Allow(
                        RiskLevel.High,
                        requiresConfirmation: true,
                        $"'{command.Target}' can perform a destructive or externally visible action and requires confirmation.");
                }

                return Allow(RiskLevel.Medium, false, "The user explicitly requested clicking this control.");

            case IntentKind.TypeIntoUiElement:
                if (IsCredentialFieldName(command.Target))
                {
                    return Block(
                        RiskLevel.Critical,
                        "CIPHER does not type into password, PIN, or payment fields. Enter those values yourself.");
                }

                return Allow(RiskLevel.Medium, false, "The user explicitly requested text entry into a named field.");

            case IntentKind.OpenWebsite:
                if (HasBlockedWebScheme(command.Target))
                {
                    return Block(
                        RiskLevel.High,
                        "Only http and https websites can be opened. Local files, scripts, and other schemes are not opened in the browser.");
                }

                if (UrlContainsCredentials(command.Target))
                {
                    return Block(
                        RiskLevel.High,
                        "URLs containing embedded credentials are not opened. Sign in through the website itself.");
                }

                return Allow(RiskLevel.Medium, false, "Opening a web page in the user's browser session is permitted.");

            case IntentKind.BrowserNewTab:
                if (!string.IsNullOrWhiteSpace(command.Target))
                {
                    if (HasBlockedWebScheme(command.Target))
                    {
                        return Block(
                            RiskLevel.High,
                            "Only http and https websites can be opened. Local files, scripts, and other schemes are not opened in the browser.");
                    }

                    if (UrlContainsCredentials(command.Target))
                    {
                        return Block(
                            RiskLevel.High,
                            "URLs containing embedded credentials are not opened. Sign in through the website itself.");
                    }

                    return Allow(RiskLevel.Medium, false, "Opening a web page in a new browser tab is permitted.");
                }

                return Allow(RiskLevel.Low, false, "Opening a blank browser tab is permitted.");

            case IntentKind.BrowserCloseTab:
                return Allow(
                    RiskLevel.Medium,
                    false,
                    "Closing a CIPHER-managed browser tab is permitted.");

            case IntentKind.BrowserClickElement:
                if (IsDangerousElementName(command.Target))
                {
                    return Allow(
                        RiskLevel.High,
                        requiresConfirmation: true,
                        $"'{command.Target}' can perform a destructive or externally visible action and requires confirmation.");
                }

                return Allow(RiskLevel.Medium, false, "The user explicitly requested clicking this browser element.");

            case IntentKind.BrowserFillField:
                if (IsCredentialFieldName(command.Target))
                {
                    return Block(
                        RiskLevel.Critical,
                        "CIPHER does not fill password, PIN, or payment fields. Enter those values yourself.");
                }

                return Allow(RiskLevel.Medium, false, "The user explicitly requested filling a browser field.");

            case IntentKind.BrowserUploadFile:
                if (string.IsNullOrWhiteSpace(command.Argument))
                {
                    return Block(RiskLevel.High, "No local file path was supplied for upload.");
                }

                if (IsCredentialFieldName(command.Target))
                {
                    return Block(
                        RiskLevel.Critical,
                        "CIPHER does not attach files into password, secret, or credential fields.");
                }

                if (PathSafety.IsProtectedPath(command.Argument, out var uploadProtectedReason, context.WorkingDirectory))
                {
                    return Block(RiskLevel.Critical, uploadProtectedReason);
                }

                if (IsCipherSecretOrAuditFile(command.Argument, context.WorkingDirectory))
                {
                    return Block(
                        RiskLevel.Critical,
                        "CIPHER internal secret, database, quarantine, and audit files can never be uploaded to websites.");
                }

                return Allow(
                    RiskLevel.High,
                    requiresConfirmation: true,
                    "Uploading a local file sends its contents to the current website and always requires explicit per-file approval.");

            case IntentKind.ReadImageText:
                if (string.IsNullOrWhiteSpace(command.Target))
                {
                    return Block(RiskLevel.Low, "No image file path was supplied.");
                }

                if (IsCipherSecretOrAuditFile(command.Target, context.WorkingDirectory))
                {
                    return Block(RiskLevel.Critical, "CIPHER secret files cannot be read through OCR commands.");
                }

                return Allow(RiskLevel.Low, false, "Offline OCR on a local image file is a read-only local operation.");

            case IntentKind.BrowserDownload:
                return Allow(
                    RiskLevel.Medium,
                    false,
                    "Downloading through an explicitly requested link is permitted. Downloaded files are never executed automatically.");

            case IntentKind.AskExternalAi:
                return Allow(
                    RiskLevel.High,
                    requiresConfirmation: true,
                    "This sends the prompt text to the configured external AI service. The exact prompt " +
                    "is previewed for approval first; nothing is sent without it. The service's reply is " +
                    "saved locally, and any command it suggests is shown for review — never run automatically.");

            case IntentKind.RestoreQuarantineItem:
                return Allow(
                    RiskLevel.Medium,
                    requiresConfirmation: true,
                    "Restoring moves a quarantined item back to its original location (never overwriting an existing file) and requires confirmation.");

            case IntentKind.ReadTextFile:
                if (string.IsNullOrWhiteSpace(command.Target))
                {
                    return Block(RiskLevel.Low, "No text file path was supplied.");
                }

                if (IsCipherSecretOrAuditFile(command.Target, context.WorkingDirectory))
                {
                    return Block(RiskLevel.Critical, "CIPHER internal secret, database, and audit files cannot be read through file commands.");
                }

                return Allow(RiskLevel.Low, false, "Reading a local user text file is a read-only local operation.");

            case IntentKind.SearchFiles:
                if (!string.IsNullOrWhiteSpace(command.SecondaryTarget) &&
                    IsCipherSecretOrAuditFile(command.SecondaryTarget, context.WorkingDirectory))
                {
                    return Block(RiskLevel.Critical, "Searching inside CIPHER internal secret/audit folders is blocked.");
                }

                return Allow(RiskLevel.Low, false, "Searching user files is a read-only local operation.");

            case IntentKind.FindAndOpenFile:
                if (!string.IsNullOrWhiteSpace(command.Target) &&
                    PrivilegedExtensions.Contains(Path.GetExtension(PathSafety.Unquote(command.Target))))
                {
                    return Allow(
                        RiskLevel.High,
                        requiresConfirmation: true,
                        "Searching for and launching an executable or script requires explicit confirmation.");
                }

                return Allow(RiskLevel.Medium, false, "Finding and opening a matching user document in its registered default app is permitted.");

            case IntentKind.TakeScreenshot:
                if (!string.IsNullOrWhiteSpace(command.Target))
                {
                    if (PathSafety.IsProtectedPath(command.Target, out var ssReason, context.WorkingDirectory))
                    {
                        return Block(RiskLevel.Medium, ssReason);
                    }

                    if (IsCipherSecretOrAuditFile(command.Target, context.WorkingDirectory))
                    {
                        return Block(RiskLevel.Critical, "Screenshots cannot overwrite CIPHER internal secret or audit files.");
                    }
                }

                return Allow(RiskLevel.Low, false, "Saving a local screenshot on this PC is permitted.");

            case IntentKind.WindowLayoutAction:
                return string.Equals(command.Argument, "minimize-all", StringComparison.OrdinalIgnoreCase)
                    ? Allow(RiskLevel.Medium, false, "Minimizing all open windows is reversible.")
                    : Allow(RiskLevel.Low, false, "Minimizing, maximizing, restoring, or snapping a window is reversible.");

            case IntentKind.SystemPowerSession:
                return Allow(
                    RiskLevel.High,
                    requiresConfirmation: true,
                    $"'{command.Target}' interrupts the active Windows session and requires explicit confirmation.");

            case IntentKind.CloseUnresponsiveApp:
                return Allow(
                    RiskLevel.High,
                    requiresConfirmation: true,
                    $"Terminating frozen application '{command.Target}' may discard unsaved work and requires explicit confirmation.");

            case IntentKind.ControlAudio:
            case IntentKind.OpenSystemSettings:
            case IntentKind.ReadClipboard:
            case IntentKind.SetClipboard:
            case IntentKind.SetScreenWatch:
            case IntentKind.ListInstalledApps:
            case IntentKind.ListOpenWindows:
            case IntentKind.InspectScreen:
            case IntentKind.CheckSystemHealth:
            case IntentKind.ListTopProcesses:
            case IntentKind.SwitchWindow:
            case IntentKind.ReadWebPage:
            case IntentKind.BrowserListTabs:
            case IntentKind.BrowserSwitchTab:
            case IntentKind.ReadWindowText:
            case IntentKind.OcrWindowText:
            case IntentKind.VerifyWindowText:
            case IntentKind.ListDirectory:
            case IntentKind.ListQuarantine:
            case IntentKind.VerifyAuditLog:
            case IntentKind.Help:
            case IntentKind.GetTime:
            case IntentKind.GetDate:
            case IntentKind.GetSystemInfo:
                return Allow(RiskLevel.Low, false, "This is a read-only, audio, settings, or navigation action.");

            default:
                return Block(command.Risk, $"Intent '{command.Intent}' is not enabled.");
        }
    }

    private static readonly string[][] DangerousElementTokenSequences = new[]
    {
        "delete", "erase", "format", "uninstall", "shutdown", "shut down", "restart",
        "reboot", "pay", "purchase", "buy", "reset", "publish", "send", "remove"
    }.Select(TokenizeIdentifierWords).ToArray();

    private static readonly string[][] CredentialFieldTokenSequences = new[]
    {
        "password", "passwd", "pwd", "passphrase", "pin", "passcode", "secret",
        "cvv", "cvc", "card number", "credit card", "debit card", "one-time code",
        "otp", "ssn"
    }.Select(TokenizeIdentifierWords).ToArray();

    private static bool IsDangerousElementName(string? name)
    {
        return MatchesAnyTokenSequence(name, DangerousElementTokenSequences);
    }

    private static bool IsCredentialFieldName(string? name)
    {
        return MatchesAnyTokenSequence(name, CredentialFieldTokenSequences);
    }

    private static bool MatchesAnyTokenSequence(string? name, string[][] sequences)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var tokens = TokenizeIdentifierWords(name);
        if (tokens.Length == 0)
        {
            return false;
        }

        foreach (var sequence in sequences)
        {
            if (sequence.Length == 0 || sequence.Length > tokens.Length)
            {
                continue;
            }

            for (var start = 0; start <= tokens.Length - sequence.Length; start++)
            {
                var allMatch = true;
                for (var offset = 0; offset < sequence.Length; offset++)
                {
                    if (!string.Equals(tokens[start + offset], sequence[offset], StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Splits labels, CSS selectors, snake_case, kebab-case, and camelCase/PascalCase
    /// identifiers into lowercase word tokens so "PIN", "userPin", "pin_code", and
    /// "PIN2" match "pin" without false-blocking innocent words like "Shipping".
    /// </summary>
    internal static string[] TokenizeIdentifierWords(string value)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();

        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (!char.IsLetterOrDigit(ch))
            {
                FlushToken(tokens, current);
                continue;
            }

            if (current.Length > 0)
            {
                var prev = value[i - 1];
                var lowerToUpper = char.IsLower(prev) && char.IsUpper(ch);
                var acronymToWord = char.IsUpper(prev) &&
                                    char.IsUpper(ch) &&
                                    i + 1 < value.Length &&
                                    char.IsLower(value[i + 1]);
                var letterDigitBoundary = char.IsLetter(prev) != char.IsLetter(ch);

                if (lowerToUpper || acronymToWord || letterDigitBoundary)
                {
                    FlushToken(tokens, current);
                }
            }

            current.Append(char.ToLowerInvariant(ch));
        }

        FlushToken(tokens, current);
        return tokens.ToArray();
    }

    private static void FlushToken(List<string> tokens, StringBuilder current)
    {
        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
            current.Clear();
        }
    }

    private static bool IsSelfSubdirectoryOperation(string? source, string? destination, string workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(destination))
        {
            return false;
        }

        try
        {
            var normalizedSource = PathSafety.NormalizePath(source, workingDirectory);
            var normalizedDestination = PathSafety.NormalizePath(destination, workingDirectory);
            return PathSafety.IsStrictDescendant(normalizedDestination, normalizedSource);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsCipherSecretOrAuditFile(string path, string workingDirectory)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return false;
        }

        try
        {
            var fullPath = PathSafety.NormalizePath(path, workingDirectory);
            var cipherRoot = Path.Combine(localAppData, "CIPHER");
            if (!PathSafety.IsSameOrDescendant(fullPath, cipherRoot))
            {
                return false;
            }

            // User-generated AI results and browser downloads live under Results/ and Downloads/;
            // everything else under %LocalAppData%\CIPHER (secrets, logs, Quarantine, SQLite DB,
            // settings, DPAPI blobs, audit files) is internal assistant state and blocked.
            var resultsDir = Path.Combine(cipherRoot, "Results");
            var downloadsDir = Path.Combine(cipherRoot, "Downloads");
            return !PathSafety.IsStrictDescendant(fullPath, resultsDir) &&
                   !PathSafety.IsStrictDescendant(fullPath, downloadsDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }

    private static bool HasBlockedWebScheme(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return true;
        }

        var value = target.Trim();
        if (value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("vbscript:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0)
        {
            return false;
        }

        var scheme = value[..schemeEnd];
        return !scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
               !scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
    }

    private static bool UrlContainsCredentials(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        var value = target.Trim();
        var schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            return false;
        }

        var authority = value[(schemeEnd + 3)..];
        var pathStart = authority.IndexOfAny(new[] { '/', '?', '#' });
        if (pathStart >= 0)
        {
            authority = authority[..pathStart];
        }

        return authority.Contains('@');
    }

    private static bool IsDangerousShortcut(string? keys)
    {
        if (string.IsNullOrWhiteSpace(keys))
        {
            return false;
        }

        var normalized = keys.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        return normalized.Contains("alt+f4", StringComparison.Ordinal) ||
               normalized.Contains("win+r", StringComparison.Ordinal) ||
               normalized.Contains("windows+r", StringComparison.Ordinal) ||
               normalized.Contains("ctrl+shift+enter", StringComparison.Ordinal);
    }

    private static PolicyDecision Allow(RiskLevel risk, bool requiresConfirmation, string reason)
    {
        return new PolicyDecision(true, requiresConfirmation, risk, reason);
    }

    private static PolicyDecision Block(RiskLevel risk, string reason)
    {
        return new PolicyDecision(false, false, risk, reason);
    }
}
