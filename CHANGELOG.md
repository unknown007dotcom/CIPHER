# Changelog

All notable changes to CIPHER will be documented in this file.

The format is based on Keep a Changelog, and this project intends to follow Semantic Versioning
once the first tested release exists.

## [Unreleased]

### Added

- Stage 13 Local AI Brain & Windows Native PC Operator (`src/CIPHER.Brain`, `src/CIPHER.BrainTest`,
  `InstalledAppCatalog`, `NativeAudioService`, `SystemDiagnosticsService`, `NativeDesktopService`,
  `ScreenWatchService`, `SpokenNumberNormalizer`, `stage-brain.bat`):
  - Two-tier 100% offline local AI brain (`HybridLocalBrain`) combining sub-millisecond
    `EmbeddedNeuralIntentBrain` (natural speech normalization, deictic window/file context, and
    multi-clause compound workflow planning) with strict loopback-only (`127.0.0.1` / `localhost`)
    `LocalSlmClient` + `LocalSlmProcessManager` (optional quantized `.gguf` `llama-server.exe`
    with CPU AVX2 guard and 5-minute idle unload, or local Ollama).
  - Phonetic Vosk wake-phrase tolerance (`Hey CIPHER`, `Hey Cypher`, `Hey Safer`, `OK CIPHER`,
    `Hey Jarvis`, `Jarvis`) and spoken English number parser (`zero`–`one hundred`, ordinals).
  - Universal Windows installed-app discovery (`InstalledAppCatalog`: Start Menu `.lnk` +
    Registry `App Paths` + built-in catalog, marking admin/shell utilities `IsSensitive = true`),
    CoreAudio COM master volume/mute (`IMMDeviceEnumerator`/`IAudioEndpointVolume`), Win32
    `GlobalMemoryStatusEx`/`GetSystemTimes`/`IsHungAppWindow`/`GetSystemPowerStatus`/Event Log
    diagnostics (`check system health`, `list top processes`, hung-verified `close unresponsive <app>`),
    Win32 window minimize/maximize/restore/snap, GDI PNG screenshots, STA clipboard read/write,
    `ms-settings:` deep links, confirmation-gated `LockWorkStation`/`SetSuspendState`, bounded
    user-folder file search/open (`EXECUTABLE_MATCH_BLOCKED` bare-name spoofing guard), local
    UTF-8 text file reading, and opt-in `ScreenWatchService` background window/health monitoring.
- Stage 12 offline Vision / OCR fallback (`src/CIPHER.Vision`, `src/CIPHER.VisionTest`):
  OS-provided WinRT `Windows.Media.Ocr` + Win32 `PrintWindow`/`BitBlt` in-memory capture, loaded
  lazily with zero idle RAM overhead and zero network access. `read window` and `verify ... contains`
  automatically fall back to offline OCR (`method = Windows.Media.Ocr`) when UI Automation exposes
  no readable text controls, alongside explicit `ocr "<image>"` and `ocr window <window>` commands.
- Multi-step deterministic & AI-delegated workflows (`WorkflowSyntax`, `WorkflowRunner`,
  `DelegationActionExecutor`): `workflow: step1 ; step2` runs up to 10 steps sequentially through
  full deterministic parsing, fail-closed policy checks, per-step confirmation, and independent
  verification, stopping immediately on the first non-success. Multi-line `COMMAND:` plans from
  external AI delegation now populate a reviewable `workflow: ...` suggestion in the input box
  without auto-executing.
- Verified browser file upload (`browser upload "<file>" to <field>`): requires mandatory per-file
  user confirmation, blocks system/program/secret/audit files (`IsCipherSecretOrAuditFile`) and
  credential fields, attaches via Playwright `SetInputFilesAsync`, and verifies DOM
  `files[0].name` read-back.
- PerMonitorV2 multi-DPI (100%–200%) and multi-monitor Dynamic Island geometry
  (`IslandWindowPlacement`, `MainWindow.OnDpiChanged`, `SystemEvents.DisplaySettingsChanged`):
  positions on the active/cursor monitor in DIPs, preserves user-dragged horizontal position across
  expand/settings toggles, and clamps stranded windows back inside the monitor work area.
- Clean-install MSI verification script (`scripts/verify-offline-install.ps1` and
  `verify-install.bat`), exercised in Windows CI to verify silent per-user install, offline asset
  bundle, self-contained `CIPHER.exe --safe-mode` launch, clean uninstall, and `%LocalAppData%\CIPHER`
  user-data preservation.
- Stage 11 performance & footprint benchmark harness (`src/CIPHER.Benchmark`, `benchmark.bat`,
  and CI job step): measures deterministic parser, policy, TaskEngine, SQLite memory lookup,
  audit-chain verification, WPF shell startup + idle RAM/CPU, and `CIPHER.msi` size + silent
  install/uninstall timings into `artifacts/benchmark-report.md` and `.json`.
- First-class multi-tab browser commands (`browser list tabs` / `list tabs`, `browser new tab [url]`,
  `switch to tab <n>`, `browser close tab [n]`) wired through parser, policy, executor, and
  `CIPHER.BrowserTest`, plus self-healing browser recovery if the headed Chromium window is closed.
- Command-history recall (`list history` / `recent commands` plus Up/Down arrow recall and
  `Escape` cancel/clear in the WPF command box), automatic conversation scrolling, and a
  scrollable/work-area-clamped Settings panel for 125%–150% DPI displays.
- Ambiguous UI element detection (`ELEMENT_AMBIGUOUS`) in `UiElementService` /
  `WindowsActionExecutor` so tied partial-name controls list candidates instead of clicking blindly.

### Fixed

- Hardened file-policy path resolution (`PathSafety`, `DefaultActionPolicy`, `WindowsActionExecutor`):
  `create folder in <dir> called <name>` now validates the combined target path, bare-filename
  `copy`/`move`/`rename` destinations resolve against the source directory in policy just as in
  execution, recursive self-subdirectory copy/move is blocked, and CIPHER's own program/audit/secret
  paths (`%LocalAppData%\CIPHERProgram`, `logs`, `secrets`, `Quarantine`, `settings.json`,
  `cipher-memory.db`) are protected.
- Replaced raw substring credential-field matching with identifier/camelCase token-sequence
  matching so innocent fields like `"Shipping address"`, `"Recipient"`, and `"Secretary"` are no
  longer false-blocked by `"pin"`/`"secret"`, while `"PIN"`, `"userPin"`, `"pin_code"`, `"PIN2"`,
  and `"oneTimeCode"` remain blocked; also added a runtime `IsPassword` focus guard to `type <text>`.
- `StopListening` in `MainWindowViewModel` now disposes the `VoskMicrophoneListener` immediately
  after flushing pending audio so the native Vosk speech model is released from RAM when the
  microphone closes.
- `go to <url>` now routes to `OpenWebsite` instead of `SwitchWindow` when the target looks like a
  domain or URL scheme, while `go to <window>` continues to switch desktop windows.
- `package.bat` now defines `%MSI%` properly and emits `artifacts\CIPHER.msi.sha256`.

- Stage 10 offline WiX MSI (CI-verified; see `docs/TEST_REPORT_STAGE10.md`): per-user
  x64 `CIPHER.msi` (~347 MiB) bundling the self-contained app, Vosk model, eSpeak NG,
  Chromium, and licenses; dependency staging with an enforced SHA-256 manifest;
  installed-layout path fixes (bundled browser/model/speech resolution); x64/win-x64
  architecture lock; tray-first close with awaited shutdown; per-user single-instance
  mutex. CI builds the MSI and proves payload extraction plus install/uninstall.

- Stage 9 security & recovery hardening (CI-verified; see `docs/TEST_REPORT_STAGE9.md`):
  hash-chained local audit log with rotation and `verify audit log`, credential-shaped
  redaction for journal/audit writes, quarantine list/restore with original-location
  metadata, `--safe-mode` startup, and `docs/THREAT_MODEL.md`.
- Stage 8 external AI delegation (CI-verified; see `docs/TEST_REPORT_STAGE8.md`):
  `ask ai` with exact-preview confirmation, DPAPI key storage, verified result artifacts,
  review-only command suggestions, and a loopback fake-endpoint harness.
- Stage 7 persistence (CI-verified; see `docs/TEST_REPORT_STAGE7.md`): SQLite task journal
  with interrupted-task recovery, aliases, learned app paths, and corruption quarantine.

### Fixed (post-Stage 9 verification audit — see `docs/VERIFICATION_REPORT.md`)

- Browser fills now refuse `type=password` inputs at the DOM level, not only by field name.
- Quarantine restores fall back to the Recovered folder when the recorded origin is a
  protected system location.
- Unknown (non-catalog) application launches now require confirmation.
- Delegation responses are capped at 1 MB (the threat model's stale 30 s/size-cap text was
  corrected to the real 90 s timeout plus this cap).
- `BrowserUrl` no longer passes `file://` URLs through.
- Second CIPHER instances are refused with an explanatory message.
- The Stage 9 security-gate harness is now a gating CI step.

- Stage 8 external AI delegation: `ask ai …` / `delegate …` commands backed by a
  `CIPHER.Delegation` module (OpenAI-compatible client, cloud or local endpoints).
  Policy requires explicit approval of the exact prompt every time; the API key is
  entered only via the Settings password box and stored DPAPI-encrypted (never in
  settings, the database, logs, or command history). Replies are saved to the Results
  folder and read-back verified; AI-suggested commands are surfaced for manual review
  and never executed automatically. A loopback fake-endpoint harness verifies the full
  pipeline in CI, including denial and fail-closed cases (run 42501585138). 97
  deterministic test cases are now covered.
- Fixed (found by audit): the Stage 6 settings toggles for wake listening and spoken
  responses were missing from the settings panel, and `SpeechOutputEnabled` was not
  persisted on save. Both are corrected.

- Stage 7 persistent memory: a `CIPHER.Memory` SQLite store (WAL, schema-migrated,
  corruption-quarantining) holding the task journal, command history, user aliases
  (`alias morning = open notepad`), and learned application paths
  (`remember app … at …`, layered over the built-in catalog). Interrupted tasks are
  recovered at startup and marked Interrupted — reported, never automatically
  re-executed. A two-process kill/restart harness verifies recovery in CI
  (run 42496132641). 84 deterministic test cases are now covered.

- Stage 6 offline voice: a `CIPHER.Voice` module with Vosk recognition (loaded only
  while listening), NAudio microphone capture, and eSpeak NG speech output. Push-to-talk
  on the microphone button, optional continuous “Hey CIPHER” wake-phrase listening
  (12-second follow-up window, off by default), visible listening state, and spoken
  result summaries when enabled. A generated-speech harness (`CIPHER.VoiceTest`)
  verifies recognition, wake-phrase gating, and speech rendering in CI — SAPI speech
  “Hey Cipher, what time is it?” recognized verbatim by Vosk and gated to the command
  `what time is it` (run 42489921302). 57 deterministic Core test cases are now covered.

- Stage 5 browser automation: a `CIPHER.Browser` module on Playwright with lazy,
  visible Chromium startup; `open website` / `read page text` / `browser click` /
  `browser fill` / `browser download` commands routed through the standard
  parser/policy/task engine. Verified form fills (read-back), accessible
  role/label element location, tab list/switch/close, and downloads saved to a
  local folder (never executed). A loopback-only browser harness
  (`CIPHER.BrowserTest`) verifies navigation, fill, submit, tabs, download
  content, and policy blocking in CI (run 42486697622). 48 deterministic Core
  test cases are now covered, including browser command policy.

- Initial .NET 10 solution for Windows 10/11 x64.
- Offline deterministic command parser with wake-phrase text handling.
- Fail-closed action policy, protected-path checks, and confirmation requirements.
- Task engine implementing understand, validate, execute, and verification-status reporting.
- Windows application launch, graceful close, UI Automation window switching, SendInput text and
  shortcut entry, and reversible file operations.
- WPF Dynamic Island-style interface with conversation history, task state, progress, cancel,
  and settings.
- xUnit tests for parser, policy, wake-word handling, and task-engine behavior.
- Windows CI workflow for restore, build, test, and validation publishing.
- Developer batch scripts and dependency/package gates.
- Architecture, compatibility, security, testing, and implementation-plan documentation.

- UI Automation editor read-back and verification commands
  (`read text in <window>`, `verify <window> contains <text>`), with typing reported as
  verified only when the typed text is observed in the editor.
- Automated Stage 3 Notepad milestone harness (`CIPHER.MilestoneTest`) covering launch,
  editor identification, typing, window switching, return, and read-back verification;
  it passes in GitHub-hosted Windows CI (non-interactive session).
- System tray icon with show/hide/exit and a Ctrl+Alt+C global show/hide hotkey.
- Named UI-element targeting: `click <name> button in <window>` and
  `type <text> into <field> in <window>` with UI Automation pattern activation,
  read-back verification, dangerous-control confirmation, and credential-field refusal.
- Stage 4 verification harness (Calculator buttons/display plus CIPHER's own window)
  passing in GitHub-hosted Windows CI; it also caught and fixed a WPF startup crash
  (TwoWay binding to a read-only property) and added a local app crash log.
- Additional parser, policy, and text-matching tests (38 automated test cases total).

### Not yet released

- Clean-machine offline VM install/uninstall sign-off and physical-session desktop/voice/DPI
  validation remain before cutting v1.0.0.
