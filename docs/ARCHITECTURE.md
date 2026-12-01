# CIPHER architecture

## Goals

- Offline-first local operation.
- Deterministic, inspectable commands before any optional generative intelligence.
- Small idle footprint: do not load speech, browser, OCR, or inference engines until needed.
- Fail closed for destructive or privileged actions.
- Report verification honestly: an action that was sent is not automatically an action that was
  verified.

## Current modules

```text
CIPHER.App (WPF, net10.0-windows10.0.19041.0)
  └─ PerMonitorV2 multi-DPI/multi-monitor shell, tray + global hotkey, settings UI,
     ScreenWatchService (external foreground tracking + opt-in frozen-window/RAM watch),
     DPAPI key entry, --safe-mode
     references Core, Actions, Browser, Voice, Memory, Delegation, Vision, Brain

CIPHER.Brain (net10.0) — HybridLocalBrain, EmbeddedNeuralIntentBrain, LocalSlmClient,
  LocalSlmProcessManager (0 MB embedded NLU/planner + strict 127.0.0.1 GGUF/Ollama SLM)

CIPHER.Core (net10.0) — deterministic kernel, no platform dependencies
  ├─ DeterministicCommandParser / WakeWordDetector / SpokenNumberNormalizer / TextMatching
  ├─ DefaultActionPolicy (fail-closed) / PathSafety / ApplicationCatalog / IInstalledAppCatalog
  ├─ TaskEngine (parse → policy → confirm → execute → verify → journal)
  ├─ WorkflowRunner / WorkflowSyntax (sequential multi-step workflows, stop-on-error)
  ├─ IslandWindowPlacement (multi-DPI & multi-monitor DIP geometry)
  ├─ MemoryCommandHandler (aliases/app paths re-enter the full pipeline)
  ├─ AuditLog (hash-chained, rotating) / SensitiveDataRedactor
  └─ BuiltInActionExecutor / AssistantSettings + JsonSettingsStore

CIPHER.Actions (net10.0-windows) — WindowsActionExecutor, InstalledAppCatalog,
  NativeAudioService (CoreAudio COM), SystemDiagnosticsService (Win32 health/EventLog/hung),
  NativeDesktopService (window snap/min/max, GDI screenshots, STA clipboard, ms-settings:,
  lock/sleep, bounded file search/read), QuarantineService (UI Automation, SendInput)

CIPHER.Vision (net10.0-windows10.0.19041.0) — WindowsOcrVisionService, WindowBitmapCapture
  (lazy OS Windows.Media.Ocr + in-memory Win32 PrintWindow/BitBlt window capture)

CIPHER.Browser (net10.0) — Playwright sessions, BrowserActionExecutor
  (lazy start; verified fills & confirmed file uploads; multi-tab; downloads never executed)

CIPHER.Voice (net10.0-windows) — Vosk recognition, NAudio capture, eSpeak NG output

CIPHER.Memory (net10.0) — SqliteMemoryStore: task journal with interrupted-task
  recovery, history, aliases, learned app paths, corruption quarantine

CIPHER.Delegation (net10.0) — opt-in OpenAI-compatible client, DPAPI key store,
  verified-artifact executor + reviewable single/multi-step COMMAND extraction

CIPHER.Installer (WiX v5, x64) — per-user offline MSI harvesting app, Vosk, eSpeak NG,
  Chromium, and third-party license notices

Test & benchmark harnesses (net10.0 / net10.0-windows / net10.0-windows10.0.19041.0):
CIPHER.Tests (xUnit), CIPHER.MilestoneTest (Stages 3/4/9), CIPHER.BrowserTest,
CIPHER.VoiceTest, CIPHER.MemoryTest, CIPHER.DelegationTest, CIPHER.SecurityTest,
CIPHER.Benchmark, CIPHER.VisionTest — see docs/TESTING.md
```

All planned architecture modules (Stages 1–12) are implemented and tested in Windows CI.

## Task flow

```text
UNDERSTAND
  MemoryCommandHandler expands user aliases (once) or handles memory commands.
  DeterministicCommandParser converts text into a ParsedCommand.

OBSERVE / PLAN
  The executor resolves the current process, window, UI element, browser tab, or path state
  at execution time, refusing ambiguous partial-name element matches.

VALIDATE
  DefaultActionPolicy blocks unknown/arbitrary/protected actions (evaluating canonical
  combined and destination paths) and marks high-risk actions for explicit confirmation.

EXECUTE
  BuiltInActionExecutor handles informational and audit-verification commands.
  WindowsActionExecutor handles applications, windows, UI Automation, input, quarantine, and files.
  BrowserActionExecutor handles Playwright navigation, form fills, clicks, tabs, and downloads.
  DelegationActionExecutor handles opt-in external AI prompts after exact-prompt approval.

VERIFY
  Executors set ActionResult.Verified only when they independently observe resulting state
  (process launch/exit, foreground focus, UI Automation editor/field read-back, toggle state,
  browser DOM input value/URL/tab count, file/folder/quarantine existence, or saved AI artifact).

REMEMBER
  SqliteMemoryStore persists the redacted task journal, command history, aliases, and learned
  app paths in SQLite WAL; JsonSettingsStore persists non-sensitive preferences; AuditLog appends
  redacted SHA-256 hash-chained security events.
```

## Verification semantics

`ActionResult.Success` means the executor completed its operation without an error.
`ActionResult.Verified` means it independently observed the expected resulting state.

The task engine maps these to:

- `Succeeded` — success and verified;
- `SucceededUnverified` — success but no independent verification;
- `Failed` — executor failure;
- `Blocked` — policy or missing-confirmation failure;
- `Cancelled` — user cancellation or denied confirmation.

The UI must preserve this distinction in its wording.

## Security boundaries

- The WPF application runs as `asInvoker`.
- Arbitrary shell execution is recognized by the parser only so the policy can block it clearly.
- Deletes move to `%LocalAppData%\CIPHER\Quarantine` with a timestamped name.
- Applications are closed via their main window; CIPHER does not escalate to force-kill in v1.
- Settings never contain passwords, cookies, or access tokens.

## Performance rules

- No polling loops except short, bounded verification waits during an active task.
- No speech/browser/OCR model is loaded by the Stage 1 application.
- File listing is capped at 200 displayed entries.
- Heavy modules must be loaded on demand and released when idle.
- Benchmarks must be measured on Windows hardware before performance claims are published.
