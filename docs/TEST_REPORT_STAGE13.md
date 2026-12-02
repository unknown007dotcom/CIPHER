# Stage 13 Test Report — Local AI Brain & Windows Native PC Operator

## Scope Verified

Stage 13 extends CIPHER into a hands-free voice-driven Windows PC operator backed by native
Win32/COM OS APIs and a 100% local two-tier AI brain (`CIPHER.Brain`), while preserving CIPHER's
fail-closed action policy, standard `asInvoker` integrity boundaries, confirmation gates, and
honest verification semantics.

### 1. Lightweight Local AI Brain (`src/CIPHER.Brain`)
- **Tier 1 (`EmbeddedNeuralIntentBrain`)**: Zero-footprint (`0 MB` external weights, `< 1 ms`
  latency) semantic NLU & multi-clause planner supporting casual conversational phrasing,
  Vosk STT homophones (`note pad`, `wi fi`, `screen shot`), spoken English numbers (`zero`–`one hundred`,
  ordinals `first`–`ninth`), deictic context (`snap this window left`, `read that file`), and
  compound voice instructions (`set volume to forty percent and then launch calculator and check system health`
  → `workflow: ...`).
- **Tier 2 (`LocalSlmClient` + `LocalSlmProcessManager`)**: Strict loopback-only (`127.0.0.1`,
  `localhost`, `::1`) OpenAI-compatible client for a staged quantized `.gguf` model via
  `llama-server.exe` (`stage-brain.bat`, CPU AVX2 instruction guard, 5-minute idle unload) or
  local Ollama. Every proposed `COMMAND:` line is re-parsed by `DeterministicCommandParser`,
  forbids `RunCommand`, and executes through `DefaultActionPolicy` + `IConfirmationService`.

### 2. Windows Native PC Operator APIs (`src/CIPHER.Actions`, `src/CIPHER.App`)
- **Universal Installed-App Access (`InstalledAppCatalog`)**: Discovers Start Menu `.lnk`
  shortcuts and Windows Registry `App Paths` alongside `ApplicationCatalog`, filtering out
  uninstaller/readme shortcuts and marking admin/shell utilities (`cmd`, `powershell`, `pwsh`,
  `wt`, `regedit`, `taskmgr`, `mmc`, `diskpart`, `wsl`, `bash`) as `IsSensitive = true`.
- **Windows CoreAudio COM (`NativeAudioService`)**: Master speaker volume set/step/status and
  mute/unmute via `IMMDeviceEnumerator` + `IAudioEndpointVolume` with hardware/mixer read-back
  verification and clean degradation on headless VMs (`AUDIO_ENDPOINT_UNAVAILABLE`).
- **Native Win32 System & Issue Diagnostics (`SystemDiagnosticsService`)**: `GlobalMemoryStatusEx`,
  `GetSystemTimes`, `IsHungAppWindow`, `GetSystemPowerStatus`, `DriveInfo`, `NetworkInterface`,
  and `EventLogReader` (`Application`/`System` 24h Critical/Error events), plus confirmation-gated
  `close unresponsive <app>` that verifies `!Responding || IsHungAppWindow` and refuses to
  force-kill responsive windows (`APPLICATION_STILL_RESPONSIVE`).
- **Window Layout, Screen Inspection, GDI Screenshots, Clipboard, Settings & File Search (`NativeDesktopService`, `ScreenWatchService`)**:
  `ShowWindow`/`SetWindowPos`/`MonitorFromWindow` minimize/maximize/restore/snap-left/snap-right/minimize-all,
  `what is on my screen` & `list open windows` (tracking last external foreground window),
  opt-in `ScreenWatchService` background frozen-window/RAM watch (disabled in `--safe-mode`),
  Win32 GDI `BitBlt` + `PngBitmapEncoder` desktop PNG screenshots, STA clipboard read/write,
  `ms-settings:` deep links, confirmation-gated `LockWorkStation`/`SetSuspendState`, bounded
  user-folder file search/open (`EXECUTABLE_MATCH_BLOCKED` bare-name spoofing defense), and
  UTF-8 local text file reading (blocking `%LocalAppData%\CIPHER` internal secret/audit files).

## Automated Verification Suites

1. **xUnit Unit & Policy Suite (`src/CIPHER.Tests/Stage13BrainAndOperatorTests.cs`)**:
   - `SpokenNumberNormalizer` (`0`–`100`, ordinals, percentages).
   - `WakeWordDetector` phonetic Vosk variants (`Hey Cypher`, `Hey Safer`) and `Hey Jarvis` / `Jarvis` aliases.
   - `DeterministicCommandParser` coverage across all 17 Stage 13 intents.
   - `DefaultActionPolicy` safety invariants (confirmation on sensitive discovered apps, `CloseUnresponsiveApp`,
     `SystemPowerSession`, executable `FindAndOpenFile`; hard block on `%LocalAppData%\CIPHER` secret/audit paths).
   - `EmbeddedNeuralIntentBrain`, `LocalSlmClient` loopback boundary enforcement, and `HybridLocalBrain`
     SLM validation + `RunCommand` hallucination rejection.
2. **Live Windows Native & Brain Integration Harness (`src/CIPHER.BrainTest`)**:
   - Executes all 10 live Windows OS & loopback SLM checks in `.github/workflows/ci.yml` on `windows-latest`.

## Measured Windows CI Verification Results

Verified in GitHub Actions `CIPHER CI` run **`46680987712`** (check-run `142761963579`, commit
`63141cf`, `Microsoft Windows 10.0.26100`, `.NET 10.0.15`, 4 logical CPUs):

- **`CIPHER.BrainTest`**: **`Passed 10/10 live checks`**
  1. `InstalledAppCatalog` live Windows Start Menu + Registry discovery (`list installed apps`).
  2. `SystemDiagnosticsService` Win32 CPU/RAM/Disk/Process telemetry (`GlobalMemoryStatusEx`, `GetSystemTimes`).
  3. Live target window enumeration (`list open windows`), `what is on my screen` content inspection, and Win32 `maximize` / `snap left` / `minimize` / `restore window` verification.
  4. Native GDI `BitBlt` + `PngBitmapEncoder` desktop PNG screenshot capture and PNG header verification.
  5. Native STA Windows Clipboard write & verified read-back.
  6. Smart file search (`find file`), UTF-8 local text file reading (`read file`), bare-name executable spoofing block (`EXECUTABLE_MATCH_BLOCKED`), and `%LocalAppData%\CIPHER` secret/audit path block (`Blocked`).
  7. `CloseUnresponsiveApp` refusal to force-kill a healthy responsive window (`APPLICATION_STILL_RESPONSIVE`).
  8. `NativeAudioService` Windows CoreAudio COM volume probe.
  9. Phonetic/Jarvis wake-word (`Hey Jarvis`) + `HybridLocalBrain` (`EmbeddedNLU`) compound multi-step workflow execution.
  10. Live `127.0.0.1` loopback OpenAI-compatible SLM server inference (`LocalSLM`) → policy-validated execution.
- **Post-Stage-13 Footprint & Latency (`CIPHER.Benchmark`)**:
  - Core + SQLite + Audit init managed heap delta: **`105.57 KiB`**
  - Deterministic parser (with 56 intents + spoken numbers): p50 **`1,095.8 µs`** / p95 **`2,868.7 µs`**
  - Action policy evaluation: p50 **`1.1 µs`** / p95 **`32.8 µs`**
  - `CIPHER.exe --safe-mode` cold start to window ready: **`705.4 ms`**
  - `CIPHER.exe --safe-mode` working set / private memory: **`148.34 MiB`** / **`65.39 MiB`** (`< 0.8 MiB` delta vs Stage 12)
  - Self-contained offline `CIPHER.msi`: **`471.99 MiB`** (`494,912,398` bytes) — silent per-user install, bundled payload verification, self-contained `CIPHER.exe` launch, Stage 4 UIA check against installed `CIPHER.exe`, clean uninstall, and `%LocalAppData%\CIPHER` user-data preservation all **PASSED**.

