param(
    [string]$MsiPath = 'artifacts\CIPHER.msi',
    [string]$MilestoneHarness = '',
    [switch]$KeepInstalled
)

$ErrorActionPreference = 'Stop'

$resolvedMsi = [System.IO.Path]::GetFullPath($MsiPath)
if (-not (Test-Path $resolvedMsi)) {
    throw "MSI package not found at '$resolvedMsi'. Build it first with package.bat Release."
}

$msiItem = Get-Item $resolvedMsi
if ($msiItem.Length -lt 50MB) {
    throw "MSI package '$resolvedMsi' is unexpectedly small ($($msiItem.Length) bytes); offline dependencies may be missing."
}

# Ensure no running CIPHER instance holds locks before install/launch checks.
Get-Process -Name 'CIPHER' -ErrorAction SilentlyContinue | ForEach-Object {
    try {
        $_.Kill()
        $_.WaitForExit(3000) | Out-Null
    } catch {}
}

$installDir = Join-Path $env:LOCALAPPDATA 'CIPHERProgram'
$installedExe = Join-Path $installDir 'CIPHER.exe'
$shortcutPath = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\CIPHER.lnk'
$userDataDir = Join-Path $env:LOCALAPPDATA 'CIPHER'
$userDataExistedBefore = Test-Path $userDataDir
$markerFile = Join-Path $userDataDir "offline-verify-$([Guid]::NewGuid().ToString('N')).marker"

Write-Host "[1/5] Installing $resolvedMsi per-user silently..."
$installWatch = [System.Diagnostics.Stopwatch]::StartNew()
$installProc = Start-Process msiexec.exe -ArgumentList "/i `"$resolvedMsi`" /qn /norestart" -Wait -PassThru
$installWatch.Stop()
if ($installProc.ExitCode -ne 0) {
    throw "MSI silent install failed with exit code $($installProc.ExitCode)."
}
$installMs = [math]::Round($installWatch.Elapsed.TotalMilliseconds, 1)
Write-Host "      Installed in $installMs ms."

try {
    Write-Host "[2/5] Verifying installed offline payload & Start Menu shortcut..."
    if (-not (Test-Path $installedExe)) {
        throw "Installed executable missing: $installedExe"
    }
    if (-not (Test-Path $shortcutPath)) {
        throw "Start Menu shortcut missing: $shortcutPath"
    }

    foreach ($rel in @(
        'models\vosk-model-small-en-us-0.15\conf\model.conf',
        'tools\espeak-ng\espeak-ng.exe',
        'licenses\LICENSE-VOSK.txt',
        'licenses\LICENSE-ESPEAK-NG.txt',
        'licenses\LICENSE-PLAYWRIGHT.txt'
    )) {
        $target = Join-Path $installDir $rel
        if (-not (Test-Path $target)) {
            throw "Required offline asset missing after MSI install: $target"
        }
    }

    $chromeExe = Get-ChildItem -Path (Join-Path $installDir 'playwright\browsers') -Recurse -Filter 'chrome.exe' -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if (-not $chromeExe) {
        throw "Bundled Playwright Chromium (chrome.exe) not found under $installDir\playwright\browsers"
    }

    Write-Host "[3/5] Launching installed self-contained CIPHER.exe (--safe-mode)..."
    New-Item -ItemType Directory -Path $userDataDir -Force | Out-Null
    Set-Content -Path $markerFile -Value 'preserve-user-data-check' -Encoding utf8

    $appProc = Start-Process -FilePath $installedExe -ArgumentList '--safe-mode' -WorkingDirectory $installDir -PassThru
    try {
        Start-Sleep -Milliseconds 2500
        $appProc.Refresh()
        if ($appProc.HasExited) {
            throw "Installed CIPHER.exe exited prematurely with code $($appProc.ExitCode)."
        }
        $ramMiB = [math]::Round($appProc.WorkingSet64 / 1MB, 2)
        Write-Host "      Installed CIPHER.exe stayed healthy (PID=$($appProc.Id), WorkingSet=${ramMiB} MiB)."
    } finally {
        if (-not $appProc.HasExited) {
            $appProc.Kill()
            $appProc.WaitForExit(3000) | Out-Null
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($MilestoneHarness) -and (Test-Path $MilestoneHarness)) {
        Write-Host "[4/5] Running Stage 4 UIA harness against installed CIPHER.exe..."
        & $MilestoneHarness stage4 --app $installedExe
        if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 3) {
            throw "Stage 4 harness failed against installed CIPHER.exe with exit code $LASTEXITCODE."
        }
    } else {
        Write-Host "[4/5] Skipping optional MilestoneTest UIA step (no -MilestoneHarness supplied)."
    }
} finally {
    if (-not $KeepInstalled) {
        Write-Host "[5/5] Uninstalling MSI and verifying clean removal + user-data preservation..."
        $uninstallWatch = [System.Diagnostics.Stopwatch]::StartNew()
        $uninstallProc = Start-Process msiexec.exe -ArgumentList "/x `"$resolvedMsi`" /qn /norestart" -Wait -PassThru
        $uninstallWatch.Stop()
        if ($uninstallProc.ExitCode -ne 0) {
            throw "MSI silent uninstall failed with exit code $($uninstallProc.ExitCode)."
        }
        $uninstallMs = [math]::Round($uninstallWatch.Elapsed.TotalMilliseconds, 1)

        if (Test-Path $installDir) {
            throw "Program directory '$installDir' remained after MSI uninstall."
        }
        if (Test-Path $shortcutPath) {
            throw "Start Menu shortcut '$shortcutPath' remained after MSI uninstall."
        }
        if (-not (Test-Path $markerFile)) {
            throw "User data directory '$userDataDir' was unexpectedly deleted during MSI uninstall!"
        }

        Remove-Item -LiteralPath $markerFile -Force -ErrorAction SilentlyContinue
        if (-not $userDataExistedBefore) {
            $remaining = Get-ChildItem -Path $userDataDir -Force -ErrorAction SilentlyContinue
            if (-not $remaining) {
                Remove-Item -LiteralPath $userDataDir -Force -ErrorAction SilentlyContinue
            }
        }

        if ($env:GITHUB_ENV) {
            "CIPHER_MSI_INSTALL_MS=$installMs" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
            "CIPHER_MSI_UNINSTALL_MS=$uninstallMs" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
        }

        Write-Host "::notice title=CIPHER Offline MSI Install Verification::PASS | installMs=$installMs; uninstallMs=$uninstallMs; selfContainedLaunch=OK; payloadVerified=OK; userDataPreserved=OK"
        Write-Host "[PASSED] Offline MSI install/launch/uninstall verification succeeded (install=${installMs}ms, uninstall=${uninstallMs}ms)."
    }
}
