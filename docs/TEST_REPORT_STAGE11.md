# CIPHER Test Report — Stage 11 (Performance, Memory Footprint & MSI Timings)

**Branch:** `arena/50128e3e-cipher`
**Verified commit:** `2a1feff` ("Support 'read window <target>' phrasing in DeterministicCommandParser")
**CI verification:** GitHub Actions `windows-latest` — push run `46475265483` ✓ fully green.
**Environment:** `Microsoft Windows 10.0.26100` (`X64`, 4 logical CPUs, `.NET 10.0.15`).
**Harness:** `src/CIPHER.Benchmark` (`benchmark.bat`), emitting `artifacts/benchmark-report.md` and `artifacts/benchmark-report.json`.

## What Stage 11 delivered

- **Automated benchmark harness (`src/CIPHER.Benchmark`)**: measures deterministic command parsing,
  action policy evaluation, stateless and SQLite WAL-journaled `TaskEngine` execution, SQLite memory
  retrieval (aliases, learned app paths, command history), SHA-256 hash-chained audit append and
  full 100-entry chain verification, `CIPHER.exe --safe-mode` cold launch + working-set/private
  memory + CPU window, and `CIPHER.msi` package size + SHA-256 + silent per-user install/uninstall
  durations.
- **Lazy-load & memory-release hardening**:
  - `CIPHER.Voice` (`StopListening`) disposes `VoskMicrophoneListener` immediately after flushing
    buffered audio so native Kaldi/Vosk memory is released when listening stops.
  - `CIPHER.Browser` starts Playwright Chromium only on the first browser command and self-heals if
    closed.
  - `CIPHER.Vision` initializes `Windows.Media.Ocr.OcrEngine` only on the first OCR or UIA-fallback
    request, keeping zero vision footprint during normal startup and desktop/file commands.

## Measured CI results (run `46475265483`, commit `2a1feff`)

### 1. Core + SQLite + Audit initialization delta

- **Managed heap delta across parser + policy + SQLite WAL + AuditLog init:** `109.35 KiB`

### 2. Command, Memory & Security Kernel Latencies

| Operation | p50 | p95 | Unit |
| --- | ---: | ---: | --- |
| Deterministic parser (12 command forms, 2,000 samples) | **727.300** | 1,291.900 | µs |
| Action policy evaluation (2,000 samples) | **1.200** | 34.000 | µs |
| Simple command via `TaskEngine` (stateless, 300 samples) | **0.005** | 0.006 | ms |
| Simple command via `TaskEngine` (SQLite WAL journaled, 100 samples) | **8.944** | 13.214 | ms |
| SQLite alias lookup (50 stored aliases, 200 samples) | **0.011** | 0.014 | ms |
| SQLite learned app-path lookup (25 stored apps, 200 samples) | **0.011** | 0.014 | ms |
| SQLite recent history retrieval (top 20 of 100, 200 samples) | **0.072** | 0.085 | ms |
| Audit log redacted SHA-256 append (100 samples) | **0.223** | — | ms |
| Audit log full chain verify (100 entries, 50 samples) | **0.814** | — | ms |

### 3. WPF Desktop Shell (`CIPHER.exe --safe-mode`) Startup & Footprint

| Metric | Measured Value |
| --- | ---: |
| Cold launch to main window handle ready | `708.0 ms` |
| Working set RAM (post-startup 3 s window) | `147.63 MiB` |
| Private memory | `65.22 MiB` |
| Peak working set RAM | `147.63 MiB` |
| Post-launch 3 s settle CPU (1 s after cold window creation, 4 vCPUs) | `13.931%` |

_Note on post-launch CPU:_ CI samples a short 3-second window starting 1 second after cold process
start so the entire benchmark step completes quickly; this window includes .NET 10 TieredPGO JIT
promotion and initial WPF/SQLite background settle. Long-horizon (10-minute) steady-state idle CPU
should additionally be recorded on an interactive physical laptop before `v1.0.0`.

### 4. Offline MSI Package (`CIPHER.msi`)

| Metric | Measured Value |
| --- | ---: |
| Self-contained MSI size (`.NET 10` + WinRT projection + Vosk + eSpeak NG + Chromium) | `471.84 MiB` (`494,760,652` bytes) |
| Per-user silent install (`msiexec /i /qn`) | `18,334.5 ms` (`18.33 s`) |
| Per-user silent uninstall (`msiexec /x /qn`) | `10,612.7 ms` (`10.61 s`) |
