# CIPHER Test Report — Stage 12 (Offline Vision/OCR, Workflows, Verified Upload, Multi-DPI & Clean-Install Verifier)

**Branch:** `arena/50128e3e-cipher`
**Verified commit:** `2a1feff` ("Support 'read window <target>' phrasing in DeterministicCommandParser")
**CI verification:** GitHub Actions `windows-latest` — push run `46475265483` ✓ fully green across all 37 job steps.

## What Stage 12 delivered

1. **Lazy Offline Vision / OCR Fallback (`src/CIPHER.Vision` & `src/CIPHER.VisionTest`)**
   - Uses OS-provided WinRT `Windows.Media.Ocr.OcrEngine` paired with in-memory Win32 `PrintWindow`
     (`PW_RENDERFULLCONTENT` -> classic `WM_PRINT` -> `BitBlt` fallback) in `WindowBitmapCapture`.
   - Zero temp files on disk, zero network requests, and zero idle RAM cost until an OCR command or
     fallback is invoked.
   - `WindowsActionExecutor` (`read text in <window>` / `read window <window>` and
     `verify <window> contains <text>`) tries UI Automation first and lazily falls back to offline
     OCR (`data["method"] = "Windows.Media.Ocr"`) when custom-rendered windows expose no readable
     UI Automation text controls.
   - Explicit commands `ocr "<image>"` (`ReadImageText`) and `ocr window <window>` (`OcrWindowText`)
     are supported and policy-checked (`IsCipherSecretOrAuditFile` blocks CIPHER's own internal
     secret/audit/quarantine/database files).

2. **Multi-Step Deterministic & AI-Delegated Workflows (`WorkflowSyntax` & `WorkflowRunner`)**
   - Explicit `workflow: step1 ; step2 ; step3` (and `steps:` / `run workflow:`) syntax runs up to
     10 sequential commands while preserving semicolons inside ordinary single commands (such as
     `type a; b`) and quoted strings.
   - Every step runs through full deterministic parsing, fail-closed `DefaultActionPolicy`,
     per-step user confirmation when required, and independent verification, halting immediately on
     the first `Blocked`, `Cancelled`, or `Failed` step.
   - `DelegationActionExecutor` extracts multi-line `COMMAND:` plans from AI responses into a single
     reviewable `workflow: ...` suggestion in the input box — never auto-executed.

3. **Verified Browser File Upload (`IntentKind.BrowserUploadFile`)**
   - `browser upload "<file>" to <field>` requires mandatory per-file user confirmation (`High`
     risk), blocks Windows/program protected paths (`PathSafety.IsProtectedPath`), blocks CIPHER's
     internal secret/database/quarantine/audit files (`IsCipherSecretOrAuditFile`), refuses
     credential-named fields, attaches via Playwright `SetInputFilesAsync`, and verifies DOM
     `files[0].name` read-back.

4. **PerMonitorV2 Multi-DPI & Multi-Monitor Dynamic Island Geometry (`IslandWindowPlacement`)**
   - Converts active/cursor monitor `Screen.WorkingArea` physical pixels into WPF DIPs via
     `VisualTreeHelper.GetDpi`, clamps bounds safely across 100%–200% scaling and negative-origin
     secondary monitors, preserves horizontal drag placement across Expand/Settings toggles, and
     reflows on `OnDpiChanged` and `SystemEvents.DisplaySettingsChanged`.

5. **End-to-End Clean MSI Install Verification (`scripts/verify-offline-install.ps1` & `verify-install.bat`)**
   - Installs `artifacts\CIPHER.msi` silently per-user, verifies `CIPHER.exe`, Start Menu shortcut,
     bundled Vosk model, eSpeak NG, Playwright Chromium (`chrome.exe`), and third-party licenses,
     launches the installed self-contained `%LocalAppData%\CIPHERProgram\CIPHER.exe --safe-mode`,
     executes `CIPHER.MilestoneTest stage4` against the installed binary, uninstalls cleanly, and
     verifies `%LocalAppData%\CIPHERProgram` removal alongside `%LocalAppData%\CIPHER` user-data
     preservation.

## CI evidence (run `46475265483`)

| Gate | Result |
| --- | --- |
| `CIPHER.Tests` (parser, policy, `WorkflowRunnerTests`, `WindowPlacementTests`, multi-step delegation) | ✓ Pass |
| Stage 5 `CIPHER.BrowserTest` (navigation, fills, tabs, download, denied + confirmed `browser upload`, secret-file block) | ✓ Pass |
| Stage 8 `CIPHER.DelegationTest` (approved prompt, single + multi-step `COMMAND:` -> `workflow:` review & execution, fail-closed) | ✓ Pass |
| Stage 12 `CIPHER.VisionTest` (8/8: engine init, PNG OCR, missing file fail-closed, audit path block, UIA-only honest failure on owner-drawn window, lazy OCR `read window`, lazy OCR `verify`, explicit `ocr window`) | ✓ Pass (`8/8`) |
| Stage 10 `verify-offline-install.ps1` + Stage 4 UIA against MSI-installed `%LocalAppData%\CIPHERProgram\CIPHER.exe` | ✓ Pass (`installMs=18334.5`, `uninstallMs=10612.7`, `selfContainedLaunch=OK`, `userDataPreserved=OK`) |
