# CIPHER implementation plan

## Delivery principle

Build CIPHER incrementally. Every stage must leave the repository buildable, tested, and honest:
no empty placeholder projects, no fake installer, no invented benchmark or test result, and no
feature described as complete until it has been exercised on Windows.

## Current repository state found in Stage 1

- The repository initially contained only an MIT `LICENSE`.
- GitHub is the source of truth on the active Arena development branch.
- Dropbox is available for later backups/release archives, but no Dropbox upload is needed for
  source-only Stage 1 work.
- The current development sandbox is Linux and cannot compile or run WPF. Authoritative builds
  therefore run on Windows through GitHub Actions and, for interactive desktop automation, a real
  Windows 10/11 x64 test machine or VM.

## Stage plan and gates

### Stage 1 — Repository inspection and compatibility foundation

Deliverables:

- [x] Inspect repository and preserve the existing MIT license.
- [x] Confirm preferred stack and staged architecture.
- [x] Create solution/project structure for implemented modules only.
- [x] Add Windows CI for .NET 10 restore/build/test.
- [x] Add root batch scripts with logging, exit codes, and fail-closed packaging gates.
- [x] Document compatibility, dependency risks, and installer constraints.
- [x] Pass Windows CI (GitHub Actions run 42480109478, 2026-11-08).
- [x] Launch the WPF shell on Windows and drive it through UI Automation (Stage 4 harness,
  non-interactive CI session; this also caught and fixed a startup binding crash).
- [ ] Run the WPF shell interactively on a physical Windows machine and record the result.

Exit gate: solution builds on Windows; tests pass; known limitations are documented.

### Stage 2 — WPF Dynamic Island interface

Implemented foundation:

- [x] Floating borderless top-centered window.
- [x] Expand/collapse, status orb, conversation, progress, cancel, and settings panel.
- [x] Click-to-focus command input and Enter-to-send.
- [x] Global show/hide hotkey (Ctrl+Alt+C, with a clear fallback message if registration fails).
- [x] Tray icon with show/hide/exit and double-click restore.
- [ ] Multi-monitor/DPI placement tests.
- [ ] Low-resource idle measurement.

Exit gate: responsive UI on Windows 10 and 11 at 100%, 125%, and 150% scaling.

### Stage 3 — Native Windows automation

Implemented foundation:

- [x] Known-application catalog and process launching.
- [x] Graceful close without force-kill.
- [x] UI Automation top-level window discovery/focus.
- [x] SendInput Unicode typing and shortcuts.
- [x] File/folder create, list, copy, move, rename, and reversible delete.
- [x] UI Automation editor read-back (`read text in <window>`) and content verification
  (`verify <window> contains <text>`); typing is reported as verified only when the typed
  text is observed in the editor afterwards.

Milestone test (automated by `src/CIPHER.MilestoneTest`):

1. Launch Notepad.
2. Identify its editor through UI Automation.
3. Type a known sentence.
4. Switch to another window.
5. Return to Notepad.
6. Read the editor value through UI Automation and verify the exact sentence remains.

- [x] Milestone harness passes end-to-end in GitHub-hosted Windows CI
  (run 42481087880; see `docs/TEST_REPORT_STAGE3.md`). Note: that is a non-interactive
  session-0 desktop.
- [ ] Repeat the milestone on interactive Windows 10 and Windows 11 desktops before release.

Exit gate: milestone passes repeatedly without a generative LLM; failures report the failed step.

### Stage 4 — Deterministic command processing

Implemented foundation:

- [x] Wake-phrase text stripping.
- [x] Bounded deterministic intent grammar.
- [x] Application/window/input/file/information intents.
- [x] Confidence values and examples for unknown commands.
- [ ] User-defined application aliases persisted in memory (requires Stage 7 storage).
- [x] Richer UI Automation element targeting: `click <name> button in <window>` and
  `type <text> into <field> in <window>`, with name/AutomationId/partial matching,
  semantic activation patterns, toggle-state verification, and credential-field refusal.
  Verified end-to-end by the Stage 4 harness (Calculator + CIPHER's own window) in
  GitHub-hosted Windows CI; see `docs/TEST_REPORT_STAGE4.md`.
- [x] Command disambiguation prompts: multiple equally scored distinct partial-name element
  matches fail safe with `ELEMENT_AMBIGUOUS` and list candidate names instead of clicking blindly.

Exit gate: parser/policy regression suite passes and ambiguous commands do not execute blindly.

### Stage 5 — Browser automation

Implemented:

- [x] Playwright for .NET in an isolated module (`CIPHER.Browser`), launched lazily.
- [x] Prefer DOM/accessibility selectors (roles, labels, placeholders, text); no screenshots/OCR.
- [x] Navigation, page title/text reading, click, verified fill, download-to-disk with content
  verification, multi-tab open/list/switch, all through the standard command path
  (`open website`, `read page text`, `browser click`, `browser fill`, `browser download`).
- [x] Exit gate passed: deterministic local test pages verify navigation, form fill, submit,
  read-back, tabs, and download in GitHub-hosted Windows CI (run 42486697622; see
  `docs/TEST_REPORT_STAGE5.md`).
- [ ] File upload command (deferred to the Stage 8 delegation work, where uploads get
  explicit per-file user approval).
- Existing logged-in browser profiles are not reused yet; that remains a Stage 8 design
  decision. Passwords/cookies are never extracted or stored.

### Stage 6 — Voice recognition and speech output

Implemented:

- [x] Vosk offline recognition in `CIPHER.Voice`, loaded only while listening (model and
  microphone are released afterwards); WAV-file recognition shares the live code path.
- [x] "Hey CIPHER" wake phrase with a 12-second follow-up window (`VoiceSession` in Core),
  plus push-to-talk (the 🎙 button) as the click-to-activate fallback.
- [x] eSpeak NG output with configurable voice/language, rendered via the offline
  `espeak-ng.exe`; absence is reported honestly. Cancel stops in-progress speech.
- [x] Visible microphone state (button toggles to a red stop state, status/partial text)
  and immediate stop.
- [x] Exit gate passed in GitHub-hosted Windows CI (run 42489921302; see
  `docs/TEST_REPORT_STAGE6.md`): generated speech recognized verbatim, gated as a
  command, and speech output rendered to WAV. 57 Core test cases covered.
- [ ] Model/eSpeak packaging and license review (Stage 10 installer bundles both).
- [ ] Real-microphone and human-voice accuracy checks on a physical Windows machine.

### Stage 7 — SQLite memory and recovery

Implemented:

- [x] SQLite memory (`CIPHER.Memory`): task journal with recovery checkpoints, command
  history, user aliases, and learned application paths layered over the built-in catalog.
  (Preferences stay in the existing JSON settings file by design.)
- [x] Schema versioning/migrations and corruption handling: a damaged database is
  quarantined (`*.corrupt-<timestamp>`, kept for inspection) and recreated.
- [x] No plaintext passwords, cookies, or credentials are stored.
- [x] Exit gate passed: two-process kill/restart harness in CI recovered an interrupted
  task and marked it Interrupted without re-executing it (run 42496132641; see
  `docs/TEST_REPORT_STAGE7.md`). 84 Core/memory test cases covered.
- [ ] Step-level resume inside a partially completed multi-step action (recovery is
  task-level: report + wait for the user, by design).

### Stage 8 — External AI delegation

Implemented:

- [x] Configurable platform: any OpenAI-compatible endpoint (cloud or local model
  server), configured in Settings with the API key stored DPAPI-encrypted — never in
  settings JSON, the database, logs, or command history.
- [x] Every prompt is previewed and explicitly approved (policy: High risk, always
  confirm) before anything is sent; nothing is uploaded or sent without that approval.
- [x] Outputs are retrieved, saved to a local artifact file, and read-back verified;
  completion is only claimed when the artifact check passes.
- [x] AI-suggested commands are surfaced for user review and never executed
  automatically; if the user sends one, it passes the normal policy/confirmation flow.
- [x] Exit gate passed: loopback fake-endpoint harness verified answer + verified
  artifact, suggestion handling, denial, and fail-closed config in CI
  (run 42501585138; see `docs/TEST_REPORT_STAGE8.md`). 97 test cases covered.
- [ ] Browser-based AI platforms as a delegation transport — deferred: fragile
  third-party page structures and CAPTCHA/MFA/platform-terms boundaries CIPHER must
  not cross. API delegation covers the capability today.
- [ ] Delegated multi-step workflows (AI-planned sequences with per-step verification).

### Stage 9 — Security and recovery hardening

Implemented foundation:

- [x] Fail-closed policy and protected paths.
- [x] Confirmation for high-risk actions.
- [x] No arbitrary shell execution.
- [x] Reversible quarantine delete.
- [x] Graceful close rather than force-kill.
- [x] Structured local audit log with retention controls (hash-chained, size-rotated, redacted; Stage 9).
- [x] Recovery UI for quarantine and interrupted tasks (`list quarantine`/`restore <name>`, startup notices, `--safe-mode`; Stage 9).
- [x] Threat-model review for browser/delegation workflows (`docs/THREAT_MODEL.md`; Stage 9).

Exit gate: security test cases prove blocked, cancelled, and failed actions do not mutate data.
**Stage 9 status: complete** — deterministic tests plus the Stage 9 security-gate and audit
harnesses passed in CI; see `docs/TEST_REPORT_STAGE9.md`. Remaining stages: 10 (WiX MSI) and
11 (performance and release). A full post-Stage-9 verification audit is recorded in
`docs/VERIFICATION_REPORT.md`.

### Stage 10 — Real offline WiX MSI

Deliverable: `CIPHER.msi` built with WiX Toolset (WixToolset.Sdk 5.0.2).

- [x] `src/CIPHER.Installer` WiX v5 project: per-user x64 package harvesting the published
  app plus `models\`, `tools\espeak-ng\`, `playwright\browsers\`, and `licenses\`; Start
  menu shortcut; MajorUpgrade; built by `package.bat` (present in the solution without a
  default build configuration, so plain solution builds skip it).
- [x] Dependency staging (`scripts/stage-dependencies.ps1`) with a SHA-256 manifest that
  `install-dependencies.bat` enforces before packaging; nothing downloads at install time.
- [x] App path-resolution hardening for the installed layout (bundled Chromium via
  `PLAYWRIGHT_BROWSERS_PATH`, eSpeak exe/data probes, Vosk folder aliases), x64/win-x64
  architecture lock, tray-first close with awaited shutdown, single-instance per user.
- [x] CI builds the MSI, verifies its payload by administrative extraction, and runs a
  real install → verify → uninstall cycle. The remaining manual gate (clean offline
  Windows 10/11 VMs, launching the installed app) is listed below and in
  `docs/TEST_REPORT_STAGE10.md`. No bootstrapper: every prerequisite is inside the MSI.

Exit gate: on a clean offline Windows 10 and Windows 11 x64 VM:

1. Install from `CIPHER.msi`.
2. Launch CIPHER.
3. Run local commands.
4. Run the Notepad milestone.
5. Uninstall.
6. Verify files, shortcuts, and settings behavior match the documented policy.

**Stage 10 status:** the MSI is built and proven in CI (payload extraction +
install/verify/uninstall on the runner; see `docs/TEST_REPORT_STAGE10.md`). Items 1–6
above remain as the manual clean-VM release gate. Remaining stage: 11 (performance and
release).

### Stage 11 — Performance and release

Measure, do not estimate (`src/CIPHER.Benchmark` + `benchmark.bat`, executed in CI):

- [x] Automated benchmark harness measuring managed heap delta, parser/policy/TaskEngine
  latencies, SQLite alias/app-path/history retrieval, audit-chain verification, `CIPHER.exe`
  cold startup + idle RAM/CPU, and `CIPHER.msi` size + silent install/uninstall timings
  (`artifacts/benchmark-report.md` and `artifacts/benchmark-report.json`).
- [ ] Interactive physical-hardware Windows 10/11 benchmark run and clean-VM release sign-off.

Exit gate: publish only with verified artifacts, hashes, test results, benchmark report,
changelog, dependency manifest, and license notices.

## Dependency size and risk register

These are planning estimates to be replaced by measured package inventories before release:

| Dependency | Estimated payload | Main risks |
|---|---:|---|
| Self-contained .NET 10 runtime + WPF | ~70–120 MB | Installer size, Windows version support, trimming incompatibilities |
| Vosk native runtime | ~20–50 MB | CPU instruction compatibility, native load failures, model licensing |
| Small English Vosk model | ~40 MB | Recognition quality, redistribution terms |
| eSpeak NG + data | ~20–40 MB | GPL obligations, voice quality |
| Playwright browser payload | ~150–200 MB | Size, browser updates, profile/session restrictions |
| SQLite | ~1–3 MB | Migration and corruption handling |
| Windows OCR/Graphics Capture | OS-provided | Windows edition/version differences |
| Optional llama.cpp/model | Hundreds of MB to GB | Performance and RAM; excluded from v1 default |

Key technical risks:

1. GitHub-hosted runners can build WPF but are not a substitute for interactive desktop tests.
2. Windows foreground-focus restrictions can make `SetForegroundWindow` report failure.
3. UI Automation trees differ across Win32, WPF, WinUI, Electron, and UWP applications.
4. SendInput cannot interact with secure desktops, UAC prompts, or higher-integrity windows from
   a normal-integrity process.
5. Playwright's bundled browser may not share a user's existing logged-in profile; using a real
   profile requires careful design and user consent.
6. Bundling speech/browser payloads can make the MSI large. Payloads must be measured and may
   require a bootstrapper only if a real prerequisite cannot be included.
7. Third-party licenses, especially eSpeak NG and speech models, must be reviewed before release.
