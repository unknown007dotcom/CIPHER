# CIPHER

**Cognitive Interactive Protocol for Human Engagement and Response**

CIPHER is an offline-first Windows desktop assistant with a floating Dynamic Island-style WPF
interface, deterministic local commands, Windows automation, an explicit action-policy layer,
and a staged path toward voice, browser automation, external-AI delegation, persistent memory,
and a real offline WiX MSI installer.

> Current status: **Stages 1–13 implemented; Windows CI passing across unit tests, Notepad
> milestone, named-element targeting, browser automation (including multi-tab & verified file
> upload), offline voice + phonetic/Jarvis wake aliases, kill/restart memory recovery,
> external-AI single & multi-step workflow delegation, security-gate harnesses, offline Windows
> OCR / Vision fallback (`CIPHER.VisionTest`), Local AI Brain + Windows Native PC Operator
> (`CIPHER.BrainTest`), Stage 11 performance & footprint benchmarks (`CIPHER.Benchmark`),
> and a CI-built `CIPHER.msi` (~472 MiB) verified end-to-end by `verify-offline-install.ps1`
> (install, payload verification, self-contained launch, uninstall, and user-data preservation).**
> Before tagging v1.0.0, physical interactive Windows 10/11 desktop sign-off is still recommended
> alongside the automated CI runner verification.

## What is implemented now

- .NET 10 solution targeting Windows 10/11 x64.
- WPF Dynamic Island-style window with:
  - status indicator;
  - expandable/collapsible layout;
  - command input;
  - conversation history;
  - progress/status text;
  - cancellation;
  - settings panel for wake phrase and always-on-top behavior;
  - PerMonitorV2 multi-DPI (100%–200%) and multi-monitor Dynamic Island geometry
    (`IslandWindowPlacement`, `OnDpiChanged`, and `DisplaySettingsChanged`);
  - system tray icon with show/hide/exit;
  - Ctrl+Alt+C global show/hide hotkey (with a clear message if another app owns it).
- Offline deterministic command parser. It does not require an LLM, API key, cloud account, or
  internet connection.
- Action policy with fail-closed behavior:
  - arbitrary shell commands are blocked;
  - destructive actions require explicit confirmation;
  - protected Windows locations are blocked;
  - sensitive applications require confirmation.
- Windows action services:
  - launch known or user-specified applications;
  - request graceful application close without force-killing;
  - find and focus windows through UI Automation;
  - type Unicode text and send keyboard shortcuts through Win32 `SendInput`;
  - read editor text back through UI Automation and verify expected content
    (`read text in Notepad`, `verify Notepad contains ...`), lazily falling back to offline
    Windows OCR (`Windows.Media.Ocr` + Win32 `PrintWindow` capture in `CIPHER.Vision`) when a
    custom-rendered window exposes no UI Automation text patterns; explicit offline OCR commands
    (`ocr "<image>"`, `ocr window <window>`) are also available;
  - create/list/copy/move/rename files and folders, search user files across `Desktop`,
    `Documents`, and `Downloads` (`find file <query>`, `find and open <query>`), and read local
    UTF-8 text/config/log files (`read file <path>`);
  - move deleted items to a reversible local quarantine instead of permanently deleting them;
  - Windows native PC operator APIs (Stage 13):
    - **Universal Installed-App Discovery (`InstalledAppCatalog`)**: discovers and launches
      installed Start Menu `.lnk` shortcuts and Registry `App Paths` applications alongside the
      built-in catalog (`list installed apps [matching <filter>]`, `open <any installed app>`);
    - **Windows CoreAudio COM (`NativeAudioService`)**: hardware/mixer read-back verified
      master volume and mute control (`set volume to 65`, `increase volume by 15`, `mute`,
      `unmute`, `what is the volume`), including spoken English number words (`sixty five`);
    - **Win32 Window Layout, Screen Awareness & Live Screen Watch (`NativeDesktopService`,
      `ScreenWatchService`)**: `minimize`, `maximize`, `restore window`, `snap <window> left|right`,
      `minimize all windows`, `list open windows`, `what is on my screen`, `take screenshot`,
      and opt-in `start screen tracking` / `stop screen tracking` (alerts on frozen windows and
      critical RAM pressure);
    - **Native Win32 PC Health & Hung-App Diagnostics (`SystemDiagnosticsService`)**: `check system health`
      and `list top processes` (`GlobalMemoryStatusEx`, `GetSystemTimes`, `IsHungAppWindow`,
      `GetSystemPowerStatus`, `DriveInfo`, `NetworkInterface`, `EventLogReader`), plus
      confirmation-gated `close unresponsive <app>` (verified hung-only; refuses to force-kill
      healthy responsive windows);
    - **Clipboard, Power & Settings (`NativeDesktopService`)**: `read clipboard`,
      `copy <text> to clipboard`, `open <wifi|bluetooth|sound|display|...> settings`, and
      confirmation-gated `lock pc` / `put computer to sleep`.
- Lightweight Offline Local AI Brain (Stage 13, `CIPHER.Brain`):
  - Two-tier 100% local brain translating casual spoken/typed requests, compound multi-step
    voice instructions (`"Hey Jarvis, set volume to forty percent and then launch Calculator and check system health"`),
    and deictic references (`"snap this window left"`, `"read that file"`) into policy-checked
    CIPHER commands and workflows;
  - Tier 1 (`EmbeddedNeuralIntentBrain`) runs in `< 1 ms` with 0 MB external weights; Tier 2
    (`LocalSlmClient` + `LocalSlmProcessManager`) connects strictly over loopback
    (`127.0.0.1` / `localhost` / `::1`) to a local quantized `.gguf` `llama-server.exe` (staged
    via `stage-brain.bat`, unloaded after 5 minutes idle) or local Ollama, rejecting any
    off-device URL or shell hallucination.
- Multi-step deterministic workflows (`WorkflowRunner`): run `workflow: step1 ; step2 ; step3`
  (up to 10 steps) where every step undergoes full deterministic parsing, fail-closed policy
  checks, per-step confirmation when required, and independent verification, stopping immediately
  at the first blocked, cancelled, or failed step.
- Playwright browser automation (Stage 5): open websites, read page title/text, fill
  fields and buttons by accessible role/label, upload files (`browser upload "<file>" to <field>`)
  with mandatory per-file confirmation + DOM `files[0].name` verification, manage browser tabs
  (`browser list tabs`, `browser new tab [url]`, `switch to tab <n>`, `browser close tab [n]`),
  self-heal if the headed browser window is closed, and save downloads locally (never executed).
  Only http/https URLs open; credential-bearing URLs, credential-field fills, and CIPHER's own
  secret/audit files are blocked, and dangerous buttons confirm first. The browser launches
  lazily and visibly when a browser command runs.
- External AI delegation (Stage 8, optional and off by default): `ask ai <question>`
  shows the exact prompt for your approval, then sends it to a configurable
  OpenAI-compatible endpoint (cloud or a local model server). The API key is stored
  DPAPI-encrypted, replies are saved to the Results folder and read-back verified, and
  AI-suggested single commands or multi-step `COMMAND:` plans (`workflow: ...`) are shown in the
  input box for review — never auto-run. Core CIPHER needs none of this and works fully offline
  without it.
- Persistent memory (Stage 7): a local SQLite store journals every task, so a session
  that ends mid-task is reported (and marked interrupted, never auto re-run) at the next
  start. Teach CIPHER with `alias morning = open notepad` and
  `remember app my editor at C:\Tools\editor.exe`; `list aliases` / `list apps` /
  `list history` / `forget …` manage them, and Up/Down arrows in the command box recall
  recent commands. Aliases expand through the same safety-checked command flow.
- Security & recovery (Stage 9): a hash-chained local audit log (see `verify audit log`),
  credential-shaped redaction in the journal and audit log, protected-path enforcement
  covering both Windows system folders and CIPHER's internal audit/secret/program
  locations, quarantine recovery (`list quarantine`, `restore <name>` with confirmation),
  a `--safe-mode` startup flag, and a threat model in `docs/THREAT_MODEL.md`.
- Offline voice (Stage 6): Vosk speech recognition with “Hey CIPHER” wake-phrase
  listening (off by default, microphone only open while enabled) and push-to-talk via
  the 🎙 button; recognized speech runs through the same deterministic command engine.
  Optional eSpeak NG speech output for results. The speech model is loaded only while
  listening and disposed immediately when listening stops (the offline MSI bundles it,
  or unzip `vosk-model-small-en-us-0.15` into `%LocalAppData%\CIPHER\models` in a dev
  checkout).
- Performance & footprint benchmark harness (Stage 11, `CIPHER.Benchmark` / `benchmark.bat`):
  measures parser, policy, TaskEngine, SQLite retrieval, audit verification, WPF shell
  cold-start/idle RAM/CPU, and `CIPHER.msi` size/install/uninstall timings on every CI run.
- Built-in informational commands: help, time, date, and system information.
- Automated tests for the parser, policy, wake-phrase handling, and task engine.
- Windows batch scripts for setup checks, dependency checks, build, test, package gating, and
  clean.
- GitHub Actions workflow that restores, builds, tests, and publishes a validation build on a
  Windows runner.

## Remaining pre-release sign-off items

All core roadmap modules (Stages 1–12) are implemented and verified in Windows CI:

- Physical interactive Windows 10/11 desktop sign-off (running `verify-install.bat` on an
  air-gapped physical machine or VM, live microphone speech check, and physical multi-monitor
  drag check) is recommended before tagging `v1.0.0`.
- Browser-based consumer AI chat scraping remains intentionally excluded by design in favor of
  explicit OpenAI-compatible API / local-server delegation (`CIPHER.Delegation`), preserving
  deterministic reliability and platform Terms of Service compliance.

The microphone button is push-to-talk and only opens the microphone while listening is
active; when the speech model is missing it explains where to install it instead of
pretending to listen.

## Supported typed commands

Examples:

```text
open Notepad
list installed apps matching studio
find file budget.xlsx in Downloads
find and open quarterly-report.pdf
read file C:\Temp\cipher-note.txt
what is on my screen
list open windows
minimize Notepad
maximize active window
snap Notepad left
minimize all windows
take a screenshot
start screen tracking
stop screen tracking
set volume to sixty five
increase volume by 15
mute audio
unmute speakers
read clipboard
copy deployment ready to clipboard
open bluetooth settings
check system health
list top processes
close unresponsive Notepad
lock pc
close Notepad
switch to Notepad
type Hello from CIPHER
press Ctrl+S
read text in Notepad
verify Notepad contains Hello from CIPHER
ocr "C:\Users\Public\slide.png"
ocr window Calculator
workflow: what time is it ; what is the date
click Save button in Notepad
type hello into Search field in Notepad
open website example.com
read page text
list quarantine
restore report.txt
verify audit log
browser fill Email with ada@example.com
browser upload "C:\Users\Public\resume.pdf" to Attachment
browser click Submit registration
browser download Download hello.txt
browser new tab https://example.com
browser list tabs
switch to tab 1
browser close tab 2
list history
create folder C:\Temp\CIPHER-Test
create folder in C:\Temp called CIPHER-Test
create file C:\Temp\cipher-note.txt
list files in C:\Users\Public
copy C:\Temp\source.txt to C:\Temp\copy.txt
move C:\Temp\source.txt to C:\Temp\moved.txt
rename C:\Temp\old.txt to new.txt
delete C:\Temp\unneeded.txt
time
date
system info
help
```

The optional wake phrase can prefix typed or (later) transcribed commands:

```text
Hey CIPHER, open Notepad
```

Destructive commands require a confirmation dialog. `delete` moves the item to
`%LocalAppData%\CIPHER\Quarantine` so the action is reversible; CIPHER v1 does not silently
permanently erase data.

## Build on Windows

Prerequisites:

- Windows 10 or Windows 11, x64
- .NET 10 SDK
- Git

From a Developer PowerShell or Command Prompt:

```bat
setup-dev.bat
build.bat Release
test.bat Release
src\CIPHER.App\bin\Release\net10.0-windows10.0.19041.0\win-x64\CIPHER.exe
```

Or with the .NET CLI:

```powershell
dotnet restore CIPHER.sln
dotnet build CIPHER.sln -c Release
dotnet test CIPHER.sln -c Release
```

The WPF application must be built/run on Windows. The platform-independent core and its tests are
kept separate so command/security behavior can evolve without coupling every rule to WPF.

## Building the offline installer (Stage 10)

```powershell
dotnet restore CIPHER.sln
pwsh scripts\stage-dependencies.ps1   # one-time payload staging (downloads here only)
package.bat Release                    # produces artifacts\CIPHER.msi
```

The MSI is per-user (no admin prompt), installs under `%LocalAppData%\CIPHERProgram` with a
Start menu shortcut, and bundles the Vosk model, eSpeak NG, Chromium, and license notices —
it never downloads anything at install time. See `docs/TEST_REPORT_STAGE10.md`.

## Batch scripts

| Script | Purpose |
|---|---|
| `setup-dev.bat` | Checks OS architecture, Git, .NET 10 SDK, WiX, and prepares local folders. It does not silently install software. |
| `install-dependencies.bat` | Verifies the staged offline dependency bundle. It never downloads dependencies and fails closed when payloads are missing. |
| `build.bat` | Restores and builds the solution with logging and exit codes. |
| `test.bat` | Runs automated tests, writes a TRX file, and creates a test report. |
| `benchmark.bat` | Builds and runs `CIPHER.Benchmark`, emitting Markdown and JSON performance reports into `artifacts\`. |
| `package.bat` | Verifies the dependency bundle (SHA-256 manifest), publishes the app self-contained, builds `artifacts\CIPHER.msi`, and writes `artifacts\CIPHER.msi.sha256`. |
| `verify-install.bat` | Installs `artifacts\CIPHER.msi` per-user, verifies bundled offline assets + Start Menu shortcut, launches the installed self-contained `CIPHER.exe --safe-mode`, runs Stage 4 UIA checks if built, uninstalls cleanly, and verifies `%LocalAppData%\CIPHER` user data preservation (`scripts\verify-offline-install.ps1`). |
| `scripts\stage-dependencies.ps1` | One-time staging of offline payloads (Vosk model, libvosk, eSpeak NG, Chromium, licenses) + manifest regeneration. The only step that downloads. |
| `clean.bat` | Removes `bin`, `obj`, test results, and `.vs` data without deleting source, dependencies, release artifacts, or user data. |

## Repository layout

```text
CIPHER/
  CIPHER.sln
  src/
    CIPHER.App/        WPF Dynamic Island application
    CIPHER.Core/       Offline parser, policy, task engine, settings
    CIPHER.Actions/    Windows process/UI Automation/SendInput/file actions
    CIPHER.Tests/      xUnit tests for core behavior
    CIPHER.MilestoneTest/  Interactive Notepad milestone harness (Stage 3)
    CIPHER.Browser/        Playwright browser automation (Stage 5)
    CIPHER.BrowserTest/    Loopback browser automation harness (Stage 5)
    CIPHER.Voice/          Vosk recognition, microphone capture, eSpeak NG output (Stage 6)
    CIPHER.VoiceTest/      Generated-speech voice harness (Stage 6)
    CIPHER.Memory/         SQLite task journal, history, aliases, app paths (Stage 7)
    CIPHER.MemoryTest/     Kill/restart recovery harness (Stage 7)
    CIPHER.Delegation/     External AI delegation with DPAPI key store (Stage 8)
    CIPHER.DelegationTest/ Loopback fake-endpoint delegation harness (Stage 8)
    CIPHER.SecurityTest/   Cross-process audit-chain harness (Stage 9)
    CIPHER.Installer/      WiX v5 per-user MSI project (Stage 10; built by package.bat)
    CIPHER.Benchmark/      Performance, memory, startup, and MSI benchmark harness (Stage 11)
    CIPHER.Vision/         Lazy offline Windows.Media.Ocr + Win32 PrintWindow fallback (Stage 12)
    CIPHER.VisionTest/     PNG OCR + UIA-less owner-drawn window fallback harness (Stage 12)
  scripts/               Dependency staging, SHA-256 manifest, and MSI install verifier
  docs/
  dependencies/       Offline dependency staging instructions (large files not in Git)
  .github/workflows/  Windows build/test pipeline
```

All modules in `CIPHER.sln` contain real, CI-tested implementations; empty placeholder projects
are never checked in.

## Security model

CIPHER runs as the current user (`asInvoker`) and must not bypass Windows security boundaries.
It does not store passwords, cookies, or credentials in settings. Confirmation is required for
high-risk actions, and arbitrary shell execution is disabled in v1.

See [SECURITY.md](SECURITY.md) and [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Documentation

- [Implementation plan](docs/IMPLEMENTATION_PLAN.md)
- [Architecture](docs/ARCHITECTURE.md)
- [Windows compatibility](docs/WINDOWS_COMPATIBILITY.md)
- [Testing strategy](docs/TESTING.md)
- [Stage 1 test report](docs/TEST_REPORT_STAGE1.md)
- [Stage 3 Notepad milestone report](docs/TEST_REPORT_STAGE3.md)
- [Stage 4 element targeting report](docs/TEST_REPORT_STAGE4.md)
- [Stage 5 browser automation report](docs/TEST_REPORT_STAGE5.md)
- [Stage 6 offline voice report](docs/TEST_REPORT_STAGE6.md)
- [Stage 7 memory and recovery report](docs/TEST_REPORT_STAGE7.md)
- [Stage 8 external AI delegation report](docs/TEST_REPORT_STAGE8.md)
- [Stage 9 security & recovery report](docs/TEST_REPORT_STAGE9.md)
- [Stage 10 WiX MSI report](docs/TEST_REPORT_STAGE10.md)
- [Stage 11 performance & footprint report](docs/TEST_REPORT_STAGE11.md)
- [Stage 12 offline vision, workflows & upload report](docs/TEST_REPORT_STAGE12.md)
- [Threat model](docs/THREAT_MODEL.md)
- [Changelog](CHANGELOG.md)

## License

CIPHER source code is available under the MIT License. Third-party dependency licenses will be
listed in `LICENSES/` before any bundled release is produced.
