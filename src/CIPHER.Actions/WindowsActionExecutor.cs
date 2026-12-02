using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using CIPHER.Core;

namespace CIPHER.Actions;

/// <summary>
/// Windows desktop and file-system executor. It uses process APIs, UI Automation, and SendInput.
/// It never force-kills applications and moves deletes into a reversible local quarantine.
/// </summary>
public sealed class WindowsActionExecutor : IActionExecutor
{
    private static readonly HashSet<string> ExecutableLikeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".bat", ".cmd", ".ps1", ".vbs", ".vbe",
        ".js", ".jse", ".wsf", ".wsh", ".msc", ".cpl", ".scr", ".com", ".hta", ".reg", ".lnk"
    };

    private readonly WindowService _windowService;
    private readonly InputService _inputService;
    private readonly TextControlService _textControlService;
    private readonly UiElementService _uiElementService;
    private readonly Func<string, CancellationToken, Task<string?>>? _appPathResolver;
    private readonly IVisionCaptureService? _visionService;
    private readonly IInstalledAppCatalog _installedAppCatalog;
    private readonly NativeAudioService _audioService;
    private readonly SystemDiagnosticsService _diagnosticsService;
    private readonly NativeDesktopService _desktopService;
    private readonly Func<bool, (bool Success, string Message)>? _screenWatchController;
    private readonly Func<string?>? _lastExternalWindowProvider;

    public WindowsActionExecutor()
        : this(new WindowService(), new InputService(), new TextControlService())
    {
    }

    public WindowsActionExecutor(
        WindowService windowService,
        InputService inputService,
        TextControlService? textControlService = null,
        UiElementService? uiElementService = null,
        Func<string, CancellationToken, Task<string?>>? appPathResolver = null,
        IVisionCaptureService? visionService = null,
        IInstalledAppCatalog? installedAppCatalog = null,
        NativeAudioService? audioService = null,
        SystemDiagnosticsService? diagnosticsService = null,
        NativeDesktopService? desktopService = null,
        Func<bool, (bool Success, string Message)>? screenWatchController = null,
        Func<string?>? lastExternalWindowProvider = null)
    {
        _windowService = windowService ?? throw new ArgumentNullException(nameof(windowService));
        _inputService = inputService ?? throw new ArgumentNullException(nameof(inputService));
        _textControlService = textControlService ?? new TextControlService();
        _uiElementService = uiElementService ?? new UiElementService(inputService);
        _appPathResolver = appPathResolver;
        _visionService = visionService;
        _installedAppCatalog = installedAppCatalog ?? new InstalledAppCatalog();
        _audioService = audioService ?? new NativeAudioService();
        _diagnosticsService = diagnosticsService ?? new SystemDiagnosticsService();
        _desktopService = desktopService ?? new NativeDesktopService();
        _screenWatchController = screenWatchController;
        _lastExternalWindowProvider = lastExternalWindowProvider;
    }

    public bool CanExecute(ParsedCommand command)
    {
        return command.Intent is
            IntentKind.OpenApplication or
            IntentKind.ListInstalledApps or
            IntentKind.CloseApplication or
            IntentKind.SwitchWindow or
            IntentKind.WindowLayoutAction or
            IntentKind.ListOpenWindows or
            IntentKind.InspectScreen or
            IntentKind.TakeScreenshot or
            IntentKind.SetScreenWatch or
            IntentKind.TypeText or
            IntentKind.PressKeys or
            IntentKind.ReadWindowText or
            IntentKind.VerifyWindowText or
            IntentKind.ReadImageText or
            IntentKind.OcrWindowText or
            IntentKind.ClickUiElement or
            IntentKind.TypeIntoUiElement or
            IntentKind.OpenPath or
            IntentKind.SearchFiles or
            IntentKind.FindAndOpenFile or
            IntentKind.ReadTextFile or
            IntentKind.CreateFolder or
            IntentKind.CreateFile or
            IntentKind.ListDirectory or
            IntentKind.DeletePath or
            IntentKind.MovePath or
            IntentKind.CopyPath or
            IntentKind.ListQuarantine or
            IntentKind.RestoreQuarantineItem or
            IntentKind.RenamePath or
            IntentKind.ControlAudio or
            IntentKind.ReadClipboard or
            IntentKind.SetClipboard or
            IntentKind.SystemPowerSession or
            IntentKind.OpenSystemSettings or
            IntentKind.CheckSystemHealth or
            IntentKind.ListTopProcesses or
            IntentKind.CloseUnresponsiveApp;
    }

    public async Task<ActionResult> ExecuteAsync(
        ParsedCommand command,
        CommandContext context,
        CancellationToken cancellationToken)
    {
        // Learned application paths (persistent memory) layer over the built-in catalog:
        // only consulted for names the catalog does not know, and lookup failures are
        // non-fatal — the normal resolution path simply proceeds.
        if (command.Intent == IntentKind.OpenApplication &&
            _appPathResolver is not null &&
            !string.IsNullOrWhiteSpace(command.Target) &&
            ApplicationCatalog.Resolve(command.Target) is null)
        {
            string? learnedPath = null;
            try
            {
                learnedPath = await _appPathResolver(command.Target, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Memory lookup must never block launching.
            }

            if (!string.IsNullOrWhiteSpace(learnedPath))
            {
                command = command with { Target = learnedPath };
            }
        }

        try
        {
            return await Task.Run(() => Execute(command, context, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return ActionResult.Fail($"Windows could not complete the action: {ex.Message}", "WINDOWS_ACTION_FAILED");
        }
    }

    private ActionResult Execute(ParsedCommand command, CommandContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return command.Intent switch
        {
            IntentKind.OpenApplication => OpenApplication(command, context, cancellationToken),
            IntentKind.ListInstalledApps => ListInstalledApps(command),
            IntentKind.CloseApplication => CloseApplication(command, cancellationToken),
            IntentKind.SwitchWindow => SwitchWindow(command),
            IntentKind.WindowLayoutAction => WindowLayout(command),
            IntentKind.ListOpenWindows => ListOpenWindows(),
            IntentKind.InspectScreen => InspectScreen(cancellationToken),
            IntentKind.TakeScreenshot => CaptureScreenshot(command, context),
            IntentKind.SetScreenWatch => ControlScreenWatch(command),
            IntentKind.TypeText => TypeText(command),
            IntentKind.PressKeys => PressKeys(command),
            IntentKind.ReadWindowText => ReadWindowText(command, cancellationToken),
            IntentKind.VerifyWindowText => VerifyWindowText(command, cancellationToken),
            IntentKind.ReadImageText => ReadImageText(command, context, cancellationToken),
            IntentKind.OcrWindowText => OcrWindowText(command, cancellationToken),
            IntentKind.ClickUiElement => ClickUiElement(command),
            IntentKind.TypeIntoUiElement => TypeIntoUiElement(command),
            IntentKind.OpenPath => OpenPath(command, context),
            IntentKind.SearchFiles => FindFiles(command, context),
            IntentKind.FindAndOpenFile => FindAndOpenFile(command, context),
            IntentKind.ReadTextFile => ReadTextFile(command, context),
            IntentKind.CreateFolder => CreateFolder(command, context),
            IntentKind.CreateFile => CreateFile(command, context),
            IntentKind.ListDirectory => ListDirectory(command, context),
            IntentKind.DeletePath => DeletePath(command, context),
            IntentKind.ListQuarantine => ListQuarantine(),
            IntentKind.RestoreQuarantineItem => RestoreQuarantineItem(command),
            IntentKind.MovePath => MovePath(command, context, isRename: false),
            IntentKind.RenamePath => MovePath(command, context, isRename: true),
            IntentKind.CopyPath => CopyPath(command, context, cancellationToken),
            IntentKind.ControlAudio => SystemAudioControl(command),
            IntentKind.ReadClipboard => ReadClipboard(),
            IntentKind.SetClipboard => WriteClipboard(command),
            IntentKind.SystemPowerSession => SystemPowerSession(command),
            IntentKind.OpenSystemSettings => OpenSystemSettings(command),
            IntentKind.CheckSystemHealth => DiagnoseSystemHealth(),
            IntentKind.ListTopProcesses => ListTopProcesses(),
            IntentKind.CloseUnresponsiveApp => CloseUnresponsiveApp(command),
            _ => ActionResult.Fail($"The Windows executor does not handle '{command.Intent}'.", "UNSUPPORTED_INTENT")
        };
    }

    private ActionResult OpenApplication(ParsedCommand command, CommandContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No application was specified.", "APPLICATION_NOT_SPECIFIED");
        }

        var known = ApplicationCatalog.Resolve(command.Target);
        var discovered = known is null ? _installedAppCatalog.Resolve(command.Target) : null;
        var displayName = known?.DisplayName ?? discovered?.DisplayName ?? command.Target;
        var launchTarget = known?.LaunchTarget ?? discovered?.LaunchTarget ?? PathSafety.Unquote(command.Target);
        var processHint = !string.IsNullOrWhiteSpace(known?.ProcessName) ? known!.ProcessName : discovered?.ProcessHint;

        using var startedProcess = Process.Start(new ProcessStartInfo
        {
            FileName = launchTarget,
            UseShellExecute = true,
            WorkingDirectory = context.WorkingDirectory
        });

        if (!string.IsNullOrWhiteSpace(processHint))
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var processes = Process.GetProcessesByName(processHint);
                try
                {
                    if (processes.Length > 0)
                    {
                        return ActionResult.Ok(
                            $"Opened {displayName}.",
                            verified: true,
                            data: new Dictionary<string, string>
                            {
                                ["processName"] = processHint,
                                ["processCount"] = processes.Length.ToString()
                            });
                    }
                }
                finally
                {
                    foreach (var process in processes)
                    {
                        process.Dispose();
                    }
                }

                Thread.Sleep(100);
            }
        }

        if (startedProcess is not null || discovered is not null)
        {
            return ActionResult.Ok(
                $"Launch requested for {displayName}.",
                verified: false,
                data: new Dictionary<string, string>
                {
                    ["launchTarget"] = launchTarget,
                    ["source"] = discovered?.Source ?? "ProcessStart"
                });
        }

        return ActionResult.Fail($"Windows did not start '{command.Target}'.", "APPLICATION_START_FAILED");
    }

    private ActionResult CloseApplication(ParsedCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No application was specified.", "APPLICATION_NOT_SPECIFIED");
        }

        var processes = FindProcesses(command.Target);
        if (processes.Count == 0)
        {
            return ActionResult.Fail($"'{command.Target}' is not currently running.", "APPLICATION_NOT_RUNNING");
        }

        var closeRequested = 0;
        foreach (var process in processes)
        {
            try
            {
                if (process.MainWindowHandle != IntPtr.Zero && process.CloseMainWindow())
                {
                    closeRequested++;
                }
            }
            catch (InvalidOperationException)
            {
                // The process exited while it was being inspected.
            }
        }

        if (closeRequested == 0)
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }

            return ActionResult.Fail(
                $"'{command.Target}' has no closable main window. CIPHER did not force-kill it.",
                "CLOSE_NOT_COMPLETED");
        }

        var deadline = DateTimeOffset.UtcNow.AddSeconds(4);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (processes.All(process =>
            {
                try
                {
                    return process.HasExited;
                }
                catch (InvalidOperationException)
                {
                    return true;
                }
            }))
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }

                return ActionResult.Ok($"Closed {command.Target}.", verified: true);
            }

            Thread.Sleep(100);
        }

        foreach (var process in processes)
        {
            process.Dispose();
        }

        return ActionResult.Fail(
            $"A graceful close was requested for '{command.Target}', but it is still running. CIPHER did not force-kill it.",
            "CLOSE_NOT_COMPLETED");
    }

    private List<Process> FindProcesses(string target)
    {
        var known = ApplicationCatalog.Resolve(target);
        var processName = known?.ProcessName;
        if (string.IsNullOrWhiteSpace(processName))
        {
            processName = Path.GetFileNameWithoutExtension(PathSafety.Unquote(target)).Replace(" ", string.Empty);
        }

        var processes = string.IsNullOrWhiteSpace(processName)
            ? new List<Process>()
            : Process.GetProcessesByName(processName).ToList();

        if (processes.Count > 0)
        {
            return processes;
        }

        var window = _windowService.FindWindow(target);
        if (window is null)
        {
            return processes;
        }

        try
        {
            var process = Process.GetProcessById(window.Current.ProcessId);
            processes.Add(process);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Fall through with no matching process.
        }

        return processes;
    }

    private ActionResult SwitchWindow(ParsedCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No window was specified.", "WINDOW_NOT_SPECIFIED");
        }

        var window = _windowService.FindWindow(command.Target);
        if (window is null)
        {
            return ActionResult.Fail($"No visible window matching '{command.Target}' was found.", "WINDOW_NOT_FOUND");
        }

        var title = window.Current.Name;
        var focused = _windowService.Focus(window);
        return ActionResult.Ok(
            focused ? $"Switched to '{title}'." : $"Focus was requested for '{title}', but Windows did not confirm foreground activation.",
            verified: focused,
            data: new Dictionary<string, string> { ["windowTitle"] = title });
    }

    private ActionResult TypeText(ParsedCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Argument))
        {
            return ActionResult.Fail("No text was specified.", "TEXT_NOT_SPECIFIED");
        }

        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is not null && focused.Current.IsPassword)
            {
                return ActionResult.Fail(
                    "The currently focused control is a password field. CIPHER does not type into password fields; enter the value yourself.",
                    "CREDENTIAL_FIELD");
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
        {
            // Focused-element metadata may be unavailable on some controls; proceed normally.
        }

        var foregroundBefore = _windowService.GetForegroundElement();
        var textBefore = foregroundBefore is null ? null : _textControlService.ReadWindowText(foregroundBefore);

        _inputService.TypeText(command.Argument);
        Thread.Sleep(150);

        // Verify by reading the focused window's editor back through UI Automation.
        // Typing is only reported as verified when the typed text is actually observed.
        var foregroundAfter = _windowService.GetForegroundElement();
        var textAfter = foregroundAfter is null ? null : _textControlService.ReadWindowText(foregroundAfter);

        var occurrencesAfter = TextMatching.CountOccurrences(textAfter, command.Argument);
        var verified = textAfter is not null &&
                       TextMatching.ContainsText(textAfter, command.Argument) &&
                       (textBefore is null || occurrencesAfter > TextMatching.CountOccurrences(textBefore, command.Argument));

        return ActionResult.Ok(
            verified
                ? "Text was typed and verified in the focused editor."
                : "Text was sent to the currently focused control.",
            verified: verified,
            data: new Dictionary<string, string> { ["characterCount"] = command.Argument.Length.ToString() });
    }

    private ActionResult ReadWindowText(ParsedCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No window was specified.", "WINDOW_NOT_SPECIFIED");
        }

        var window = _windowService.FindWindow(command.Target);
        if (window is null)
        {
            return ActionResult.Fail($"No visible window matching '{command.Target}' was found.", "WINDOW_NOT_FOUND");
        }

        var title = window.Current.Name;
        var method = "UIAutomation";
        var text = _textControlService.ReadWindowText(window);
        if (text is null && _visionService is { IsAvailable: true })
        {
            var handle = TryGetWindowHandle(window);
            if (handle != IntPtr.Zero)
            {
                text = _visionService.ReadWindowTextAsync(handle, cancellationToken).GetAwaiter().GetResult();
                if (text is not null)
                {
                    method = "Windows.Media.Ocr";
                }
            }
        }

        if (text is null)
        {
            var ocrNote = _visionService is null
                ? string.Empty
                : _visionService.IsAvailable
                    ? " Offline OCR capture also found no readable window image."
                    : $" Offline OCR fallback is unavailable ({_visionService.UnavailableReason}).";
            return ActionResult.Fail(
                $"CIPHER found '{title}' but its text content is not readable through UI Automation.{ocrNote}",
                "TEXT_NOT_READABLE");
        }

        var displayText = text.Length <= 500 ? text : text[..500] + "…";
        var sourceLabel = method == "Windows.Media.Ocr" ? " (via offline Windows OCR fallback)" : string.Empty;
        var message = text.Length == 0
            ? $"No text was found in '{title}'{sourceLabel}."
            : $"Text in '{title}'{sourceLabel}: {displayText}";

        return ActionResult.Ok(
            message,
            verified: true,
            data: new Dictionary<string, string>
            {
                ["windowTitle"] = title,
                ["method"] = method,
                ["characterCount"] = text.Length.ToString(),
                ["text"] = text.Length <= 4_000 ? text : text[..4_000]
            });
    }

    private ActionResult VerifyWindowText(ParsedCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No window was specified.", "WINDOW_NOT_SPECIFIED");
        }

        if (string.IsNullOrWhiteSpace(command.Argument))
        {
            return ActionResult.Fail("No expected text was specified.", "TEXT_NOT_SPECIFIED");
        }

        var window = _windowService.FindWindow(command.Target);
        if (window is null)
        {
            return ActionResult.Fail($"No visible window matching '{command.Target}' was found.", "WINDOW_NOT_FOUND");
        }

        var title = window.Current.Name;
        var method = "UIAutomation";
        var text = _textControlService.ReadWindowText(window);
        if (text is null && _visionService is { IsAvailable: true })
        {
            var handle = TryGetWindowHandle(window);
            if (handle != IntPtr.Zero)
            {
                text = _visionService.ReadWindowTextAsync(handle, cancellationToken).GetAwaiter().GetResult();
                if (text is not null)
                {
                    method = "Windows.Media.Ocr";
                }
            }
        }

        if (text is null)
        {
            return ActionResult.Fail(
                $"CIPHER found '{title}' but its text content is not readable through UI Automation or offline OCR, so the text could not be verified.",
                "TEXT_NOT_READABLE");
        }

        var viaNote = method == "Windows.Media.Ocr" ? " (via offline Windows OCR fallback)" : string.Empty;
        if (TextMatching.ContainsText(text, command.Argument))
        {
            return ActionResult.Ok(
                $"Verified{viaNote}: '{title}' contains the expected text.",
                verified: true,
                data: new Dictionary<string, string>
                {
                    ["windowTitle"] = title,
                    ["method"] = method
                });
        }

        var preview = text.Length <= 200 ? text : text[..200] + "…";
        return ActionResult.Fail(
            $"Verification failed{viaNote}: '{title}' does not contain the expected text. Current content begins: {preview}",
            "TEXT_NOT_FOUND");
    }

    private ActionResult OcrWindowText(ParsedCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No window was specified.", "WINDOW_NOT_SPECIFIED");
        }

        if (_visionService is null || !_visionService.IsAvailable)
        {
            return ActionResult.Fail(
                _visionService?.UnavailableReason ?? "Offline Windows OCR is not configured in this host.",
                "OCR_UNAVAILABLE");
        }

        var window = _windowService.FindWindow(command.Target);
        if (window is null)
        {
            return ActionResult.Fail($"No visible window matching '{command.Target}' was found.", "WINDOW_NOT_FOUND");
        }

        var title = window.Current.Name;
        var handle = TryGetWindowHandle(window);
        if (handle == IntPtr.Zero)
        {
            return ActionResult.Fail($"'{title}' does not expose a native window handle for screen capture.", "WINDOW_HANDLE_UNAVAILABLE");
        }

        var text = _visionService.ReadWindowTextAsync(handle, cancellationToken).GetAwaiter().GetResult();
        if (text is null)
        {
            return ActionResult.Fail($"Could not capture '{title}' for offline OCR.", "OCR_CAPTURE_FAILED");
        }

        var display = text.Length <= 500 ? text : text[..500] + "…";
        var message = text.Length == 0
            ? $"Offline OCR captured '{title}' but detected no text."
            : $"OCR text in '{title}': {display}";
        return ActionResult.Ok(
            message,
            verified: true,
            data: new Dictionary<string, string>
            {
                ["windowTitle"] = title,
                ["method"] = "Windows.Media.Ocr",
                ["characterCount"] = text.Length.ToString(),
                ["text"] = text.Length <= 4_000 ? text : text[..4_000]
            });
    }

    private ActionResult ReadImageText(ParsedCommand command, CommandContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No image path was specified.", "PATH_NOT_SPECIFIED");
        }

        if (_visionService is null || !_visionService.IsAvailable)
        {
            return ActionResult.Fail(
                _visionService?.UnavailableReason ?? "Offline Windows OCR is not configured in this host.",
                "OCR_UNAVAILABLE");
        }

        var fullPath = NormalizePath(command.Target, context);
        if (!File.Exists(fullPath))
        {
            return ActionResult.Fail($"The image file '{fullPath}' does not exist.", "FILE_NOT_FOUND");
        }

        var text = _visionService.ReadImageFileTextAsync(fullPath, cancellationToken).GetAwaiter().GetResult();
        if (text is null)
        {
            return ActionResult.Fail($"Offline OCR could not decode '{fullPath}' as a supported image.", "OCR_DECODE_FAILED");
        }

        var display = text.Length <= 500 ? text : text[..500] + "…";
        var message = text.Length == 0
            ? $"Offline OCR read '{fullPath}' cleanly, but no text was detected in the image."
            : $"OCR text from '{Path.GetFileName(fullPath)}': {display}";
        return ActionResult.Ok(
            message,
            verified: true,
            data: new Dictionary<string, string>
            {
                ["path"] = fullPath,
                ["method"] = "Windows.Media.Ocr",
                ["characterCount"] = text.Length.ToString(),
                ["text"] = text.Length <= 4_000 ? text : text[..4_000]
            });
    }

    private static IntPtr TryGetWindowHandle(AutomationElement window)
    {
        try
        {
            return (IntPtr)window.Current.NativeWindowHandle;
        }
        catch (ElementNotAvailableException)
        {
            return IntPtr.Zero;
        }
    }

    private ActionResult PressKeys(ParsedCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Argument))
        {
            return ActionResult.Fail("No keyboard shortcut was specified.", "KEYS_NOT_SPECIFIED");
        }

        _inputService.PressKeys(command.Argument);
        return ActionResult.Ok($"Pressed {command.Argument}.", verified: false);
    }

    private ActionResult ClickUiElement(ParsedCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No control name was specified.", "ELEMENT_NOT_SPECIFIED");
        }

        var scope = ResolveScopeWindow(command, out var scopeError);
        if (scope is null)
        {
            return scopeError!;
        }

        var search = _uiElementService.SearchElement(scope, command.Target);
        if (search.Status == UiElementService.ElementSearchStatus.Ambiguous)
        {
            var candidates = string.Join(", ", search.AmbiguousCandidates.Take(5).Select(name => $"'{name}'"));
            return ActionResult.Fail(
                $"Multiple controls in '{scope.Current.Name}' match '{command.Target}': {candidates}. Specify the exact control name.",
                "ELEMENT_AMBIGUOUS");
        }

        var match = search.Match;
        if (match is null)
        {
            return ActionResult.Fail(
                $"No control named '{command.Target}' was found in '{scope.Current.Name}'.",
                "ELEMENT_NOT_FOUND");
        }

        var element = match.Element;
        if (!element.Current.IsEnabled)
        {
            return ActionResult.Fail(
                $"The control '{command.Target}' in '{scope.Current.Name}' is disabled.",
                "ELEMENT_DISABLED");
        }

        var stateBefore = UiElementService.ReadState(element);
        var activation = _uiElementService.Activate(element);
        if (!activation.Activated)
        {
            return ActionResult.Fail(
                $"The control '{command.Target}' does not expose an activation pattern or clickable point.",
                "ELEMENT_NOT_ACTIONABLE");
        }

        // A click is only "verified" when an observable state (toggle/selection/expansion)
        // actually changed; otherwise the click was dispatched but its effect is unknown.
        var verified = stateBefore is not null &&
                       activation.StateAfter is not null &&
                       !string.Equals(stateBefore, activation.StateAfter, StringComparison.Ordinal);

        return ActionResult.Ok(
            verified
                ? $"Clicked '{command.Target}' in '{scope.Current.Name}' and verified its state changed ({stateBefore} → {activation.StateAfter})."
                : $"Clicked '{command.Target}' in '{scope.Current.Name}' via {activation.Method}.",
            verified: verified,
            data: new Dictionary<string, string>
            {
                ["elementName"] = command.Target,
                ["matchedBy"] = match.MatchedBy,
                ["activationMethod"] = activation.Method,
                ["windowTitle"] = scope.Current.Name
            });
    }

    private ActionResult TypeIntoUiElement(ParsedCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No field name was specified.", "ELEMENT_NOT_SPECIFIED");
        }

        if (command.Argument is null)
        {
            return ActionResult.Fail("No text was specified.", "TEXT_NOT_SPECIFIED");
        }

        var scope = ResolveScopeWindow(command, out var scopeError);
        if (scope is null)
        {
            return scopeError!;
        }

        var search = _uiElementService.SearchElement(scope, command.Target, preferTextEntry: true);
        if (search.Status == UiElementService.ElementSearchStatus.Ambiguous)
        {
            var candidates = string.Join(", ", search.AmbiguousCandidates.Take(5).Select(name => $"'{name}'"));
            return ActionResult.Fail(
                $"Multiple fields in '{scope.Current.Name}' match '{command.Target}': {candidates}. Specify the exact field name.",
                "ELEMENT_AMBIGUOUS");
        }

        var match = search.Match;
        if (match is null)
        {
            return ActionResult.Fail(
                $"No field named '{command.Target}' was found in '{scope.Current.Name}'.",
                "ELEMENT_NOT_FOUND");
        }

        var element = match.Element;
        if (element.Current.IsPassword)
        {
            return ActionResult.Fail(
                "CIPHER does not type into password fields. Enter the value yourself.",
                "CREDENTIAL_FIELD");
        }

        if (!element.Current.IsEnabled)
        {
            return ActionResult.Fail(
                $"The field '{command.Target}' in '{scope.Current.Name}' is disabled.",
                "ELEMENT_DISABLED");
        }

        // Preferred path: set the value semantically, then read it back.
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var valueObject) &&
            valueObject is ValuePattern valuePattern &&
            !valuePattern.Current.IsReadOnly)
        {
            valuePattern.SetValue(command.Argument);
            Thread.Sleep(100);
            var readBack = valuePattern.Current.Value;
            var verified = string.Equals(
                TextMatching.NormalizeForComparison(readBack),
                TextMatching.NormalizeForComparison(command.Argument),
                StringComparison.Ordinal);

            return ActionResult.Ok(
                verified
                    ? $"Text was entered into '{command.Target}' in '{scope.Current.Name}' and verified."
                    : $"Text was entered into '{command.Target}' in '{scope.Current.Name}', but the read-back differs.",
                verified: verified,
                data: new Dictionary<string, string>
                {
                    ["elementName"] = command.Target,
                    ["matchedBy"] = match.MatchedBy,
                    ["windowTitle"] = scope.Current.Name
                });
        }

        // Fallback path: focus the field, select existing content, type, and read back.
        try
        {
            element.SetFocus();
        }
        catch (InvalidOperationException)
        {
            return ActionResult.Fail(
                $"The field '{command.Target}' cannot receive focus.",
                "ELEMENT_NOT_FOCUSABLE");
        }

        Thread.Sleep(100);
        _inputService.PressKeys("Ctrl+A");
        _inputService.PressKeys("Delete");
        _inputService.TypeText(command.Argument);
        Thread.Sleep(150);

        var textAfter = _textControlService.ReadText(element);
        var keyboardVerified = TextMatching.ContainsText(textAfter, command.Argument);
        return ActionResult.Ok(
            keyboardVerified
                ? $"Text was typed into '{command.Target}' in '{scope.Current.Name}' and verified."
                : $"Text was typed into '{command.Target}' in '{scope.Current.Name}'.",
            verified: keyboardVerified,
            data: new Dictionary<string, string>
            {
                ["elementName"] = command.Target,
                ["matchedBy"] = match.MatchedBy,
                ["windowTitle"] = scope.Current.Name
            });
    }

    /// <summary>
    /// Resolves the window an element command applies to: the explicitly named window
    /// (which is focused first), or the current foreground window.
    /// </summary>
    private AutomationElement? ResolveScopeWindow(
        ParsedCommand command,
        out ActionResult? error)
    {
        error = null;

        if (!string.IsNullOrWhiteSpace(command.SecondaryTarget))
        {
            var window = _windowService.FindWindow(command.SecondaryTarget);
            if (window is null)
            {
                error = ActionResult.Fail(
                    $"No visible window matching '{command.SecondaryTarget}' was found.",
                    "WINDOW_NOT_FOUND");
                return null;
            }

            _windowService.Focus(window);
            return window;
        }

        var foreground = _windowService.GetForegroundElement();
        if (foreground is null)
        {
            error = ActionResult.Fail(
                "No window was specified and no foreground window could be identified.",
                "WINDOW_NOT_FOUND");
        }

        return foreground;
    }

    private ActionResult OpenPath(ParsedCommand command, CommandContext context)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No path was specified.", "PATH_NOT_SPECIFIED");
        }

        var target = PathSafety.Unquote(command.Target);
        var isUri = Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile;
        var fullPath = isUri ? target : NormalizePath(target, context);

        if (!isUri && !File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return ActionResult.Fail($"The path '{fullPath}' does not exist.", "PATH_NOT_FOUND");
        }

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = fullPath,
            UseShellExecute = true,
            WorkingDirectory = context.WorkingDirectory
        });

        return ActionResult.Ok($"Open requested for {fullPath}.", verified: false);
    }

    private ActionResult CreateFolder(ParsedCommand command, CommandContext context)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No folder path was specified.", "PATH_NOT_SPECIFIED");
        }

        var path = PathSafety.ResolveCreateTargetPath(command.Target, command.Argument, context.WorkingDirectory);
        if (string.IsNullOrWhiteSpace(path))
        {
            return ActionResult.Fail("No folder path was specified.", "PATH_NOT_SPECIFIED");
        }

        if (PathSafety.IsProtectedPath(path, out var protectedReason, context.WorkingDirectory))
        {
            return ActionResult.Fail(protectedReason, "PATH_PROTECTED");
        }

        Directory.CreateDirectory(path);
        return ActionResult.Ok(
            $"Folder is ready at {path}.",
            verified: Directory.Exists(path),
            data: new Dictionary<string, string> { ["path"] = path });
    }

    private ActionResult CreateFile(ParsedCommand command, CommandContext context)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No file path was specified.", "PATH_NOT_SPECIFIED");
        }

        var path = NormalizePath(command.Target, context);
        if (PathSafety.IsProtectedPath(path, out var protectedReason, context.WorkingDirectory))
        {
            return ActionResult.Fail(protectedReason, "PATH_PROTECTED");
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(path))
        {
            return ActionResult.Fail($"The file '{path}' already exists. CIPHER did not overwrite it.", "FILE_ALREADY_EXISTS");
        }

        File.WriteAllBytes(path, Array.Empty<byte>());
        return ActionResult.Ok(
            $"Created empty file at {path}.",
            verified: File.Exists(path),
            data: new Dictionary<string, string> { ["path"] = path });
    }

    private ActionResult ListDirectory(ParsedCommand command, CommandContext context)
    {
        var path = string.IsNullOrWhiteSpace(command.Target)
            ? context.WorkingDirectory
            : NormalizePath(command.Target, context);

        if (!Directory.Exists(path))
        {
            return ActionResult.Fail($"The directory '{path}' does not exist.", "DIRECTORY_NOT_FOUND");
        }

        var entries = Directory
            .EnumerateFileSystemEntries(path)
            .Take(201)
            .Select(entry =>
            {
                var attributes = File.GetAttributes(entry);
                var kind = attributes.HasFlag(FileAttributes.Directory) ? "Folder" : "File";
                return $"{kind}: {Path.GetFileName(entry)}";
            })
            .ToList();

        var truncated = entries.Count > 200;
        if (truncated)
        {
            entries = entries.Take(200).ToList();
        }

        var message = entries.Count == 0
            ? $"The folder {path} is empty."
            : $"Found {entries.Count}{(truncated ? "+ (showing first 200)" : string.Empty)} item(s) in {path}: {string.Join(", ", entries)}";

        return ActionResult.Ok(
            message,
            verified: true,
            data: new Dictionary<string, string>
            {
                ["path"] = path,
                ["entries"] = string.Join(Environment.NewLine, entries),
                ["displayedCount"] = entries.Count.ToString(),
                ["truncated"] = truncated.ToString()
            });
    }

    private ActionResult DeletePath(ParsedCommand command, CommandContext context)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No path was specified.", "PATH_NOT_SPECIFIED");
        }

        var source = NormalizePath(command.Target, context);
        if (PathSafety.IsProtectedPath(source, out var protectedReason, context.WorkingDirectory))
        {
            return ActionResult.Fail(protectedReason, "PATH_PROTECTED");
        }

        if (!File.Exists(source) && !Directory.Exists(source))
        {
            return ActionResult.Fail($"The path '{source}' does not exist.", "PATH_NOT_FOUND");
        }

        var localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var quarantineRoot = Path.Combine(localApplicationData, "CIPHER", "Quarantine");
        if (PathSafety.IsSameOrDescendant(source, quarantineRoot))
        {
            return ActionResult.Fail("Items already inside CIPHER quarantine cannot be deleted through this command.", "PATH_PROTECTED");
        }

        Directory.CreateDirectory(quarantineRoot);
        var originalName = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(originalName))
        {
            return ActionResult.Fail("The path does not have a valid file or folder name.", "PATH_INVALID");
        }

        var destination = Path.Combine(
            quarantineRoot,
            $"{DateTime.Now:yyyyMMdd-HHmmssfff}-{SanitizeFileName(originalName)}");

        if (File.Exists(source))
        {
            File.Move(source, destination);
        }
        else
        {
            Directory.Move(source, destination);
        }

        try
        {
            // Record where the item came from so 'restore <name>' can put it back exactly.
            new QuarantineService(quarantineRoot).WriteMetadata(destination, source, Directory.Exists(destination));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Metadata is best-effort; the item is still safely quarantined and can be
            // restored to the Recovered folder if its origin was not recorded.
        }

        var verified = !File.Exists(source) && !Directory.Exists(source) &&
                       (File.Exists(destination) || Directory.Exists(destination));

        return ActionResult.Ok(
            $"Moved '{source}' to CIPHER quarantine at '{destination}'. This is reversible and is not permanent deletion.",
            verified: verified,
            data: new Dictionary<string, string>
            {
                ["source"] = source,
                ["quarantinePath"] = destination
            });
    }

    private ActionResult ListQuarantine()
    {
        var service = new QuarantineService();
        var items = service.List();
        if (items.Count == 0)
        {
            return ActionResult.Ok(
                "CIPHER quarantine is empty. Deleted items are moved there (not erased) and can be recovered with 'restore <name>'.",
                verified: true,
                data: new Dictionary<string, string> { ["count"] = "0" });
        }

        var lines = items
            .Take(50)
            .Select(item => item.OriginalPath is null
                ? $"{item.DisplayName} — original location not recorded"
                : $"{item.DisplayName} — from {item.OriginalPath} at {item.QuarantinedUtc:yyyy-MM-dd HH:mm} UTC");
        var message = $"{items.Count} item(s) in quarantine:\n" + string.Join("\n", lines);
        if (items.Count > 50)
        {
            message += "\n…(showing the 50 most recent)";
        }

        message += "\nSay 'restore <name>' to recover one.";
        return ActionResult.Ok(
            message,
            verified: true,
            data: new Dictionary<string, string> { ["count"] = items.Count.ToString() });
    }

    private ActionResult RestoreQuarantineItem(ParsedCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No quarantined item was specified.", "PATH_NOT_SPECIFIED");
        }

        var service = new QuarantineService();
        var matches = service.FindMatches(command.Target);
        if (matches.Count == 0)
        {
            return ActionResult.Fail(
                $"No quarantined item matches '{command.Target}'. Say 'list quarantine' to see what can be restored.",
                "QUARANTINE_ITEM_NOT_FOUND");
        }

        if (matches.Count > 1)
        {
            var names = string.Join(", ", matches.Select(match => $"'{Path.GetFileName(match.QuarantinePath)}'"));
            return ActionResult.Fail(
                $"More than one quarantined item matches '{command.Target}': {names}. Restore by the exact quarantined file name.",
                "QUARANTINE_AMBIGUOUS");
        }

        var item = matches[0];
        // The recorded original location is data, not authority: if it is missing or
        // points into a protected system location (which a legitimate delete could never
        // have produced), fall back to the Recovered folder instead of writing there.
        var originIsProtected = item.OriginalPath is not null &&
                                PathSafety.IsProtectedPath(item.OriginalPath, out _);
        var fallbackUsed = item.OriginalPath is null || originIsProtected;
        var destination = fallbackUsed
            ? Path.Combine(QuarantineService.RecoveredRoot(), item.DisplayName)
            : item.OriginalPath!;

        if (File.Exists(destination) || Directory.Exists(destination))
        {
            return ActionResult.Fail(
                $"'{destination}' already exists, so the quarantined item was not restored over it.",
                "DESTINATION_EXISTS");
        }

        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        if (item.IsDirectory)
        {
            Directory.Move(item.QuarantinePath, destination);
        }
        else
        {
            File.Move(item.QuarantinePath, destination);
        }

        service.DeleteMetadata(item.QuarantinePath);
        var verified = (File.Exists(destination) || Directory.Exists(destination)) &&
                       !File.Exists(item.QuarantinePath) && !Directory.Exists(item.QuarantinePath);

        var note = !fallbackUsed
            ? string.Empty
            : item.OriginalPath is null
                ? " Its original location was not recorded, so it was restored to the CIPHER Recovered folder."
                : " Its recorded original location is a protected system location, so it was restored to the CIPHER Recovered folder instead.";
        return ActionResult.Ok(
            $"Restored '{item.DisplayName}' to '{destination}'.{note}",
            verified: verified,
            data: new Dictionary<string, string> { ["restoredPath"] = destination });
    }

    private ActionResult MovePath(ParsedCommand command, CommandContext context, bool isRename)
    {
        if (string.IsNullOrWhiteSpace(command.Target) || string.IsNullOrWhiteSpace(command.SecondaryTarget))
        {
            return ActionResult.Fail("Both a source and destination are required.", "PATH_NOT_SPECIFIED");
        }

        var source = NormalizePath(command.Target, context);
        if (PathSafety.IsProtectedPath(source, out var sourceProtectedReason, context.WorkingDirectory))
        {
            return ActionResult.Fail(sourceProtectedReason, "PATH_PROTECTED");
        }

        if (!File.Exists(source) && !Directory.Exists(source))
        {
            return ActionResult.Fail($"The source path '{source}' does not exist.", "PATH_NOT_FOUND");
        }

        var destination = PathSafety.ResolveDestinationPath(source, command.SecondaryTarget, context.WorkingDirectory)!;
        if (PathSafety.IsProtectedPath(destination, out var destProtectedReason, context.WorkingDirectory))
        {
            return ActionResult.Fail(destProtectedReason, "PATH_PROTECTED");
        }

        if (Directory.Exists(source) && PathSafety.IsStrictDescendant(destination, source))
        {
            return ActionResult.Fail(
                "A folder cannot be moved or renamed into one of its own subfolders.",
                "DESTINATION_INSIDE_SOURCE");
        }

        if (File.Exists(destination) || Directory.Exists(destination))
        {
            return ActionResult.Fail($"The destination '{destination}' already exists. CIPHER did not overwrite it.", "DESTINATION_EXISTS");
        }

        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        if (File.Exists(source))
        {
            File.Move(source, destination);
        }
        else
        {
            Directory.Move(source, destination);
        }

        var verified = !File.Exists(source) && !Directory.Exists(source) &&
                       (File.Exists(destination) || Directory.Exists(destination));
        var verb = isRename ? "Renamed" : "Moved";

        return ActionResult.Ok(
            $"{verb} '{source}' to '{destination}'.",
            verified: verified,
            data: new Dictionary<string, string>
            {
                ["source"] = source,
                ["destination"] = destination
            });
    }

    private ActionResult CopyPath(ParsedCommand command, CommandContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Target) || string.IsNullOrWhiteSpace(command.SecondaryTarget))
        {
            return ActionResult.Fail("Both a source and destination are required.", "PATH_NOT_SPECIFIED");
        }

        var source = NormalizePath(command.Target, context);
        if (!File.Exists(source) && !Directory.Exists(source))
        {
            return ActionResult.Fail($"The source path '{source}' does not exist.", "PATH_NOT_FOUND");
        }

        var destination = PathSafety.ResolveDestinationPath(source, command.SecondaryTarget, context.WorkingDirectory)!;
        if (PathSafety.IsProtectedPath(destination, out var destProtectedReason, context.WorkingDirectory))
        {
            return ActionResult.Fail(destProtectedReason, "PATH_PROTECTED");
        }

        if (Directory.Exists(source) && PathSafety.IsStrictDescendant(destination, source))
        {
            return ActionResult.Fail(
                "A folder cannot be copied into one of its own subfolders.",
                "DESTINATION_INSIDE_SOURCE");
        }

        if (File.Exists(destination) || Directory.Exists(destination))
        {
            return ActionResult.Fail($"The destination '{destination}' already exists. CIPHER did not overwrite it.", "DESTINATION_EXISTS");
        }

        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        if (File.Exists(source))
        {
            File.Copy(source, destination, overwrite: false);
        }
        else
        {
            CopyDirectory(source, destination, cancellationToken);
        }

        return ActionResult.Ok(
            $"Copied '{source}' to '{destination}'.",
            verified: File.Exists(destination) || Directory.Exists(destination),
            data: new Dictionary<string, string>
            {
                ["source"] = source,
                ["destination"] = destination
            });
    }

    private static void CopyDirectory(string source, string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destination);

        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(destination, relative));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(file, target, overwrite: false);
        }
    }

    private ActionResult ListInstalledApps(ParsedCommand command)
    {
        var apps = _installedAppCatalog.Search(command.Target, maxResults: 40);
        if (apps.Count == 0)
        {
            return ActionResult.Ok(
                string.IsNullOrWhiteSpace(command.Target)
                    ? "No installed applications were discovered."
                    : $"No installed applications matched '{command.Target}'.",
                verified: true,
                data: new Dictionary<string, string> { ["count"] = "0" });
        }

        var names = string.Join(", ", apps.Take(25).Select(a => a.DisplayName));
        var suffix = apps.Count > 25 ? $" (+{apps.Count - 25} more)" : string.Empty;
        return ActionResult.Ok(
            $"Discovered {apps.Count} installed application(s): {names}{suffix}",
            verified: true,
            data: new Dictionary<string, string>
            {
                ["count"] = apps.Count.ToString(),
                ["applications"] = string.Join("\n", apps.Select(a => $"{a.DisplayName} [{a.Source}]"))
            });
    }

    private ActionResult WindowLayout(ParsedCommand command)
    {
        var action = (command.Argument ?? "restore").ToLowerInvariant();
        var visibleWindows = _diagnosticsService.EnumerateVisibleWindows();

        if (action == "minimize-all")
        {
            var minimizedCount = _desktopService.MinimizeAllExternalWindows(visibleWindows);
            return ActionResult.Ok(
                $"Minimized {minimizedCount} open window(s).",
                verified: true,
                data: new Dictionary<string, string> { ["minimizedCount"] = minimizedCount.ToString() });
        }

        var targetSpec = command.Target;
        SystemDiagnosticsService.NativeWindowSnapshot? targetWindow = null;

        var isDeicticActive = string.IsNullOrWhiteSpace(targetSpec) ||
                              string.Equals(targetSpec, "__ACTIVE__", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(targetSpec, "active window", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(targetSpec, "current window", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(targetSpec, "this window", StringComparison.OrdinalIgnoreCase);

        if (isDeicticActive)
        {
            var lastExternalTitle = _lastExternalWindowProvider?.Invoke();
            if (!string.IsNullOrWhiteSpace(lastExternalTitle))
            {
                targetWindow = visibleWindows.FirstOrDefault(w =>
                    !IsCipherShellWindow(w) &&
                    w.Title.Contains(lastExternalTitle, StringComparison.OrdinalIgnoreCase));
            }

            targetWindow ??= visibleWindows.FirstOrDefault(w => !IsCipherShellWindow(w) && !w.IsMinimized)
                          ?? visibleWindows.FirstOrDefault(w => !IsCipherShellWindow(w));
        }
        else
        {
            var nonEmptySpec = targetSpec!;
            targetWindow = visibleWindows.FirstOrDefault(w =>
                w.Title.Contains(nonEmptySpec, StringComparison.OrdinalIgnoreCase) ||
                w.ProcessName.Contains(nonEmptySpec, StringComparison.OrdinalIgnoreCase));
        }

        if (targetWindow is null)
        {
            return ActionResult.Fail(
                string.IsNullOrWhiteSpace(targetSpec) || targetSpec == "__ACTIVE__"
                    ? "No active external window was found to reposition."
                    : $"No open window matching '{targetSpec}' was found.",
                "WINDOW_NOT_FOUND");
        }

        var outcome = _desktopService.ApplyWindowLayout(targetWindow.Handle, targetWindow.Title, action);
        return outcome.Success
            ? ActionResult.Ok(
                outcome.Message,
                verified: outcome.Verified,
                data: new Dictionary<string, string>
                {
                    ["windowTitle"] = targetWindow.Title,
                    ["layoutAction"] = action
                })
            : ActionResult.Fail(outcome.Message, "WINDOW_LAYOUT_FAILED");
    }

    private ActionResult ListOpenWindows()
    {
        var windows = _diagnosticsService.EnumerateVisibleWindows()
            .Where(w => !IsCipherShellWindow(w))
            .ToList();

        if (windows.Count == 0)
        {
            return ActionResult.Ok(
                "No other visible application windows are currently open.",
                verified: true,
                data: new Dictionary<string, string> { ["count"] = "0" });
        }

        var summaries = windows.Take(15).Select(w =>
        {
            var state = w.IsHung ? " [NOT RESPONDING]" : w.IsMinimized ? " [minimized]" : string.Empty;
            return $"'{w.Title}' ({w.ProcessName}){state}";
        });

        return ActionResult.Ok(
            $"{windows.Count} open window(s): " + string.Join("; ", summaries),
            verified: true,
            data: new Dictionary<string, string>
            {
                ["count"] = windows.Count.ToString(),
                ["windows"] = string.Join("\n", summaries)
            });
    }

    private ActionResult InspectScreen(CancellationToken cancellationToken)
    {
        var windows = _diagnosticsService.EnumerateVisibleWindows()
            .Where(w => !IsCipherShellWindow(w))
            .ToList();

        if (windows.Count == 0)
        {
            return ActionResult.Ok(
                "Screen summary: No external application windows are currently open on the desktop.",
                verified: true,
                data: new Dictionary<string, string> { ["openWindowCount"] = "0" });
        }

        var preferredTitle = _lastExternalWindowProvider?.Invoke();
        var activeWin = (!string.IsNullOrWhiteSpace(preferredTitle)
                ? windows.FirstOrDefault(w => w.Title.Contains(preferredTitle, StringComparison.OrdinalIgnoreCase))
                : null)
            ?? windows.FirstOrDefault(w => w.IsForeground)
            ?? windows.FirstOrDefault(w => !w.IsMinimized)
            ?? windows[0];

        string? snippet = null;
        var uiaWindow = _windowService.FindWindow(activeWin.Title);
        if (uiaWindow is not null)
        {
            snippet = _textControlService.ReadWindowText(uiaWindow);
        }

        if (string.IsNullOrWhiteSpace(snippet) && _visionService is { IsAvailable: true })
        {
            snippet = _visionService.ReadWindowTextAsync(activeWin.Handle, cancellationToken).GetAwaiter().GetResult();
        }

        var cleanSnippet = string.IsNullOrWhiteSpace(snippet)
            ? "No readable text controls detected."
            : (snippet.Length <= 240 ? snippet.Replace('\r', ' ').Replace('\n', ' ') : snippet[..240].Replace('\r', ' ').Replace('\n', ' ') + "…");

        var hungCount = windows.Count(w => w.IsHung);
        var hungNote = hungCount > 0 ? $" Warning: {hungCount} window(s) are not responding!" : string.Empty;
        var others = windows.Count > 1
            ? $" Other open windows ({windows.Count - 1}): " + string.Join(", ", windows.Where(w => w.Handle != activeWin.Handle).Take(5).Select(w => $"'{w.Title}'"))
            : string.Empty;

        return ActionResult.Ok(
            $"Active screen focus: '{activeWin.Title}' ({activeWin.ProcessName}). Visible content: {cleanSnippet}.{others}{hungNote}",
            verified: true,
            data: new Dictionary<string, string>
            {
                ["activeWindow"] = activeWin.Title,
                ["activeProcess"] = activeWin.ProcessName,
                ["openWindowCount"] = windows.Count.ToString(),
                ["hungWindowCount"] = hungCount.ToString()
            });
    }

    private ActionResult CaptureScreenshot(ParsedCommand command, CommandContext context)
    {
        if (!string.IsNullOrWhiteSpace(command.Target))
        {
            var candidate = NormalizePath(command.Target, context);
            if (PathSafety.IsProtectedPath(candidate, out var reason, context.WorkingDirectory))
            {
                return ActionResult.Fail(reason, "PATH_PROTECTED");
            }
        }

        var shot = _desktopService.CaptureDesktopScreenshot(command.Target, context.WorkingDirectory);
        return shot.Success
            ? ActionResult.Ok(
                shot.Message,
                verified: true,
                data: new Dictionary<string, string> { ["path"] = shot.Path })
            : ActionResult.Fail(shot.Message, "SCREENSHOT_FAILED");
    }

    private ActionResult ControlScreenWatch(ParsedCommand command)
    {
        var enable = string.Equals(command.Argument, "start", StringComparison.OrdinalIgnoreCase);
        if (_screenWatchController is null)
        {
            return ActionResult.Fail(
                "Background screen tracking is only available inside the interactive CIPHER desktop shell.",
                "SCREEN_WATCH_UNAVAILABLE");
        }

        var outcome = _screenWatchController(enable);
        return outcome.Success
            ? ActionResult.Ok(
                outcome.Message,
                verified: true,
                data: new Dictionary<string, string> { ["screenWatchEnabled"] = enable.ToString() })
            : ActionResult.Fail(outcome.Message, "SCREEN_WATCH_FAILED");
    }

    private ActionResult FindFiles(ParsedCommand command, CommandContext context)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No file name or search term was specified.", "QUERY_NOT_SPECIFIED");
        }

        var matches = _desktopService.SearchUserFiles(command.Target, command.SecondaryTarget, context.WorkingDirectory)
            .Where(p => !PathSafety.IsCipherSecretOrAuditFile(p, out _))
            .ToList();

        if (matches.Count == 0)
        {
            return ActionResult.Ok(
                $"No files matching '{command.Target}' were found in your user folders.",
                verified: true,
                data: new Dictionary<string, string> { ["count"] = "0" });
        }

        var preview = string.Join("\n", matches.Take(8));
        return ActionResult.Ok(
            $"Found {matches.Count} matching file(s):\n{preview}",
            verified: true,
            data: new Dictionary<string, string>
            {
                ["count"] = matches.Count.ToString(),
                ["firstMatch"] = matches[0],
                ["matches"] = string.Join("\n", matches)
            });
    }

    private ActionResult FindAndOpenFile(ParsedCommand command, CommandContext context)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No file name was specified.", "QUERY_NOT_SPECIFIED");
        }

        var matches = _desktopService.SearchUserFiles(command.Target, command.SecondaryTarget, context.WorkingDirectory)
            .Where(p => !PathSafety.IsCipherSecretOrAuditFile(p, out _))
            .ToList();

        if (matches.Count == 0)
        {
            return ActionResult.Fail(
                $"No file matching '{command.Target}' was found in your user folders.",
                "FILE_NOT_FOUND");
        }

        var bestMatch = matches[0];
        var matchedExt = Path.GetExtension(bestMatch);
        var queryExt = Path.GetExtension(PathSafety.Unquote(command.Target));

        // Defense in depth: if the user searched by bare name ("find and open report") and
        // the top match on disk is an executable/script ("report.bat"), refuse to launch it
        // without explicit executable filename confirmation.
        if (ExecutableLikeExtensions.Contains(matchedExt) && !ExecutableLikeExtensions.Contains(queryExt))
        {
            return ActionResult.Fail(
                $"The closest match '{bestMatch}' is an executable or script ({matchedExt}). Specify the full file name with extension so CIPHER can confirm launching it.",
                "EXECUTABLE_MATCH_BLOCKED");
        }

        using var started = Process.Start(new ProcessStartInfo
        {
            FileName = bestMatch,
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(bestMatch) ?? context.WorkingDirectory
        });

        return ActionResult.Ok(
            $"Located and opened '{bestMatch}'.",
            verified: File.Exists(bestMatch),
            data: new Dictionary<string, string> { ["path"] = bestMatch });
    }

    private ActionResult ReadTextFile(ParsedCommand command, CommandContext context)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No file path was specified.", "PATH_NOT_SPECIFIED");
        }

        var fullPath = NormalizePath(command.Target, context);
        if (PathSafety.IsCipherSecretOrAuditFile(fullPath, out var secretReason))
        {
            return ActionResult.Fail(secretReason, "PATH_PROTECTED");
        }

        var read = _desktopService.ReadLocalTextFile(fullPath);
        if (!read.Success)
        {
            return ActionResult.Fail(read.Content, read.ErrorCode ?? "FILE_READ_FAILED");
        }

        var preview = read.Content.Length <= 600 ? read.Content : read.Content[..600] + "…";
        var truncNote = read.Truncated ? " (truncated at 64 KiB)" : string.Empty;
        return ActionResult.Ok(
            $"Contents of '{Path.GetFileName(fullPath)}'{truncNote}:\n{preview}",
            verified: true,
            data: new Dictionary<string, string>
            {
                ["path"] = fullPath,
                ["characterCount"] = read.Content.Length.ToString(),
                ["truncated"] = read.Truncated.ToString(),
                ["text"] = read.Content.Length <= 4_000 ? read.Content : read.Content[..4_000]
            });
    }

    private ActionResult SystemAudioControl(ParsedCommand command)
    {
        var op = (command.Target ?? "status").ToLowerInvariant();
        switch (op)
        {
            case "status":
            {
                var status = _audioService.GetStatus();
                if (!status.IsAvailable)
                {
                    return ActionResult.Fail(status.UnavailableReason ?? "Audio endpoint unavailable.", "AUDIO_ENDPOINT_UNAVAILABLE");
                }

                var muteLabel = status.IsMuted ? " (muted)" : string.Empty;
                return ActionResult.Ok(
                    $"Master system volume is {status.VolumePercent}%{muteLabel}.",
                    verified: true,
                    data: new Dictionary<string, string>
                    {
                        ["volumePercent"] = status.VolumePercent.ToString(),
                        ["muted"] = status.IsMuted.ToString()
                    });
            }

            case "mute":
            case "unmute":
            {
                var targetMute = op == "mute";
                var (status, verified) = _audioService.SetMute(targetMute);
                if (!status.IsAvailable)
                {
                    return ActionResult.Fail(status.UnavailableReason ?? "Audio endpoint unavailable.", "AUDIO_ENDPOINT_UNAVAILABLE");
                }

                return ActionResult.Ok(
                    targetMute
                        ? $"Muted system audio (volume {status.VolumePercent}%)."
                        : $"Unmuted system audio (volume {status.VolumePercent}%).",
                    verified: verified,
                    data: new Dictionary<string, string>
                    {
                        ["volumePercent"] = status.VolumePercent.ToString(),
                        ["muted"] = status.IsMuted.ToString()
                    });
            }

            case "up":
            case "down":
            {
                var step = int.TryParse(command.Argument, out var parsedStep) ? Math.Clamp(parsedStep, 1, 100) : 10;
                var delta = op == "up" ? step : -step;
                var (status, verified) = _audioService.AdjustVolumePercent(delta);
                if (!status.IsAvailable)
                {
                    return ActionResult.Fail(status.UnavailableReason ?? "Audio endpoint unavailable.", "AUDIO_ENDPOINT_UNAVAILABLE");
                }

                return ActionResult.Ok(
                    $"System volume adjusted to {status.VolumePercent}%.",
                    verified: verified,
                    data: new Dictionary<string, string>
                    {
                        ["volumePercent"] = status.VolumePercent.ToString(),
                        ["muted"] = status.IsMuted.ToString()
                    });
            }

            case "set":
            {
                if (!int.TryParse(command.Argument, out var pct))
                {
                    return ActionResult.Fail("Volume level must be a percentage between 0 and 100.", "INVALID_VOLUME_LEVEL");
                }

                var (status, verified) = _audioService.SetVolumePercent(pct);
                if (!status.IsAvailable)
                {
                    return ActionResult.Fail(status.UnavailableReason ?? "Audio endpoint unavailable.", "AUDIO_ENDPOINT_UNAVAILABLE");
                }

                return ActionResult.Ok(
                    $"Set system volume to {status.VolumePercent}%.",
                    verified: verified,
                    data: new Dictionary<string, string>
                    {
                        ["volumePercent"] = status.VolumePercent.ToString(),
                        ["muted"] = status.IsMuted.ToString()
                    });
            }

            default:
                return ActionResult.Fail($"Unsupported audio operation '{op}'.", "UNSUPPORTED_AUDIO_OPERATION");
        }
    }

    private ActionResult ReadClipboard()
    {
        var text = _desktopService.ReadClipboardText() ?? string.Empty;
        if (text.Length == 0)
        {
            return ActionResult.Ok(
                "The Windows clipboard does not currently contain text.",
                verified: true,
                data: new Dictionary<string, string> { ["characterCount"] = "0" });
        }

        var preview = text.Length <= 400 ? text : text[..400] + "…";
        return ActionResult.Ok(
            $"Clipboard text ({text.Length} chars): {preview}",
            verified: true,
            data: new Dictionary<string, string>
            {
                ["characterCount"] = text.Length.ToString(),
                ["text"] = text.Length <= 4_000 ? text : text[..4_000]
            });
    }

    private ActionResult WriteClipboard(ParsedCommand command)
    {
        if (string.IsNullOrEmpty(command.Argument))
        {
            return ActionResult.Fail("No text was provided to copy to the clipboard.", "TEXT_NOT_SPECIFIED");
        }

        var verified = _desktopService.SetClipboardText(command.Argument);
        return ActionResult.Ok(
            verified
                ? $"Copied {command.Argument.Length} character(s) to the Windows clipboard and verified."
                : "Sent text to the Windows clipboard.",
            verified: verified,
            data: new Dictionary<string, string> { ["characterCount"] = command.Argument.Length.ToString() });
    }

    private ActionResult SystemPowerSession(ParsedCommand command)
    {
        var op = (command.Target ?? string.Empty).ToLowerInvariant();
        return op switch
        {
            "lock" => _desktopService.LockCurrentWorkstation()
                ? ActionResult.Ok("Workstation lock requested via Windows native LockWorkStation.", verified: true)
                : ActionResult.Fail("Windows rejected LockWorkStation in the current session.", "LOCK_WORKSTATION_FAILED"),
            "sleep" => _desktopService.SuspendSystemToSleep()
                ? ActionResult.Ok("System sleep requested.", verified: false)
                : ActionResult.Fail("Windows could not enter sleep state on this hardware.", "SLEEP_FAILED"),
            _ => ActionResult.Fail($"Unsupported power session operation '{op}'.", "UNSUPPORTED_POWER_OPERATION")
        };
    }

    private ActionResult OpenSystemSettings(ParsedCommand command)
    {
        var section = command.Target ?? "home";
        _desktopService.OpenSettingsSection(section, out var uriUsed);
        return ActionResult.Ok(
            $"Opened Windows Settings ({uriUsed}).",
            verified: false,
            data: new Dictionary<string, string> { ["settingsUri"] = uriUsed });
    }

    private ActionResult DiagnoseSystemHealth()
    {
        var snap = _diagnosticsService.CaptureHealthSnapshot(includeEventLogs: true);
        var statusWord = snap.Warnings.Count == 0 ? "Healthy" : $"{snap.Warnings.Count} issue(s) detected";
        var drives = snap.DriveSummaries.Count > 0 ? string.Join(", ", snap.DriveSummaries) : "No fixed drives reported";
        var top3 = string.Join(", ", snap.TopProcesses.Take(3).Select(p => $"{p.ProcessName} ({p.WorkingSetMiB:F0} MiB)"));

        var lines = new List<string>
        {
            $"PC Diagnostics [{statusWord}]: CPU {snap.CpuPercent:F1}% | RAM {snap.MemoryLoadPercent}% used ({snap.AvailableRamGiB:F2}/{snap.TotalRamGiB:F2} GiB free) | Power: {snap.PowerSummary} | Network: {snap.ActiveNetworkAdapters} active adapter(s).",
            $"Storage: {drives}.",
            $"Top memory processes: {top3}."
        };

        if (snap.Warnings.Count > 0)
        {
            lines.Add("Alerts: " + string.Join(" ", snap.Warnings));
        }

        if (snap.RecentEventErrors.Count > 0)
        {
            lines.Add("Recent Windows Event Log errors (24h): " + string.Join(" | ", snap.RecentEventErrors));
        }

        return ActionResult.Ok(
            string.Join("\n", lines),
            verified: true,
            data: new Dictionary<string, string>
            {
                ["cpuPercent"] = snap.CpuPercent.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                ["memoryLoadPercent"] = snap.MemoryLoadPercent.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["availableRamGiB"] = snap.AvailableRamGiB.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                ["hungWindowCount"] = snap.HungWindows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["warningCount"] = snap.Warnings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
    }

    private ActionResult ListTopProcesses()
    {
        var top = _diagnosticsService.GetTopResourceProcesses(8);
        var summary = string.Join(
            "; ",
            top.Select(p => $"{p.ProcessName} (PID {p.ProcessId}: {p.WorkingSetMiB:F1} MiB, {p.CpuSeconds:F1}s CPU{(p.Responding ? string.Empty : ", NOT RESPONDING")})"));

        return ActionResult.Ok(
            $"Top resource-consuming processes: {summary}",
            verified: true,
            data: new Dictionary<string, string> { ["count"] = top.Count.ToString() });
    }

    private ActionResult CloseUnresponsiveApp(ParsedCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            return ActionResult.Fail("No application name was specified.", "APPLICATION_NOT_SPECIFIED");
        }

        var outcome = _diagnosticsService.TerminateFrozenApplication(command.Target);
        if (outcome.Terminated)
        {
            return ActionResult.Ok(outcome.Message, verified: true);
        }

        return ActionResult.Fail(
            outcome.Message,
            outcome.FoundButResponsive ? "APPLICATION_STILL_RESPONSIVE" : "UNRESPONSIVE_APP_NOT_FOUND");
    }

    private static bool IsCipherShellWindow(SystemDiagnosticsService.NativeWindowSnapshot window)
    {
        return window.ProcessId == Environment.ProcessId &&
               string.Equals(window.Title, "CIPHER", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path, CommandContext context)
    {
        return PathSafety.NormalizePath(path, context.WorkingDirectory);
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var characters = value.Select(character => invalid.Contains(character) ? '_' : character).ToArray();
        return new string(characters);
    }
}
