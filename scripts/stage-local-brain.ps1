[CmdletBinding()]
param(
    [string]$ModelUrl = 'https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf',
    [string]$ModelFileName = 'qwen2.5-1.5b-instruct-q4_k_m.gguf',
    [string]$LlamaCppReleaseApi = 'https://api.github.com/repos/ggml-org/llama.cpp/releases/latest'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$cipherRoot = Join-Path $env:LOCALAPPDATA 'CIPHER'
$brainDir = Join-Path $cipherRoot 'models\llm'
$llamaDir = Join-Path $cipherRoot 'tools\llama'

New-Item -ItemType Directory -Force -Path $brainDir | Out-Null
New-Item -ItemType Directory -Force -Path $llamaDir | Out-Null

$modelDest = Join-Path $brainDir $ModelFileName
if (Test-Path -LiteralPath $modelDest) {
    Write-Host "[CIPHER Brain] Local GGUF model already staged at: $modelDest"
} else {
    Write-Host "[CIPHER Brain] Downloading lightweight quantized GGUF model (~1.0 GB)..."
    Write-Host "               Source: $ModelUrl"
    $tmpModel = "$modelDest.download"
    Invoke-WebRequest -Uri $ModelUrl -OutFile $tmpModel -UseBasicParsing
    Move-Item -LiteralPath $tmpModel -Destination $modelDest -Force
    Write-Host "[CIPHER Brain] Staged GGUF model: $modelDest"
}

$serverExe = Join-Path $llamaDir 'llama-server.exe'
if (Test-Path -LiteralPath $serverExe) {
    Write-Host "[CIPHER Brain] llama-server.exe already staged at: $serverExe"
} else {
    Write-Host "[CIPHER Brain] Resolving latest Windows x64 CPU llama-server release..."
    $release = Invoke-RestMethod -Uri $LlamaCppReleaseApi -Headers @{ 'User-Agent' = 'CIPHER-StageLocalBrain' }
    $asset = $release.assets | Where-Object {
        $_.name -match 'bin-win-avx2-x64\.zip$' -or $_.name -match 'bin-win-cpu-x64\.zip$'
    } | Select-Object -First 1

    if (-not $asset) {
        throw "Could not locate a Windows x64 CPU zip asset in llama.cpp release $($release.tag_name)."
    }

    $zipPath = Join-Path $env:TEMP $asset.name
    Write-Host "[CIPHER Brain] Downloading $($asset.name)..."
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $zipPath -UseBasicParsing
    Expand-Archive -LiteralPath $zipPath -DestinationPath $llamaDir -Force
    Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue

    $foundServer = Get-ChildItem -Path $llamaDir -Filter 'llama-server.exe' -Recurse -File | Select-Object -First 1
    if (-not $foundServer) {
        throw "Extracted $($asset.name) into $llamaDir, but llama-server.exe was not found."
    }

    if ($foundServer.DirectoryName -ne $llamaDir) {
        Get-ChildItem -Path $foundServer.DirectoryName -File | Move-Item -Destination $llamaDir -Force
    }
    Write-Host "[CIPHER Brain] Staged llama-server.exe at: $serverExe"
}

Write-Host ""
Write-Host "[OK] CIPHER Local AI Brain is staged for 100% offline execution on 127.0.0.1:11435."
Write-Host "     Model : $modelDest"
Write-Host "     Engine: $serverExe"
