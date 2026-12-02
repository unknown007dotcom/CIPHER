@echo off
setlocal EnableExtensions DisableDelayedExpansion

set "ROOT=%~dp0"
set "CONFIG=%~1"
if "%CONFIG%"=="" set "CONFIG=Release"

if not exist "%ROOT%CIPHER.sln" (
  echo [ERROR] CIPHER.sln was not found. Run this script from the CIPHER repository root.
  exit /b 2
)

where dotnet >nul 2>&1
if errorlevel 1 (
  echo [ERROR] The .NET SDK was not found on PATH. Run setup-dev.bat for details.
  exit /b 2
)

if not exist "%ROOT%logs" mkdir "%ROOT%logs" >nul 2>&1
if not exist "%ROOT%artifacts" mkdir "%ROOT%artifacts" >nul 2>&1

set "LOG=%ROOT%logs\benchmark-%CONFIG%.log"
set "MD_OUT=%ROOT%artifacts\benchmark-report.md"
set "JSON_OUT=%ROOT%artifacts\benchmark-report.json"
set "APP_EXE=%ROOT%src\CIPHER.App\bin\%CONFIG%\net10.0-windows10.0.19041.0\win-x64\CIPHER.exe"
set "MSI_FILE=%ROOT%artifacts\CIPHER.msi"

echo [CIPHER] Building CIPHER.Benchmark (%CONFIG%)...
dotnet build "%ROOT%src\CIPHER.Benchmark\CIPHER.Benchmark.csproj" -c %CONFIG% > "%LOG%" 2>&1
if errorlevel 1 (
  echo [ERROR] Building CIPHER.Benchmark failed. See %LOG%
  exit /b 3
)

set "EXTRA_ARGS="
if exist "%APP_EXE%" set "EXTRA_ARGS=%EXTRA_ARGS% --app "%APP_EXE%""
if exist "%MSI_FILE%" set "EXTRA_ARGS=%EXTRA_ARGS% --msi "%MSI_FILE%""

echo [CIPHER] Running Stage 11 performance benchmark...
dotnet run --no-build -c %CONFIG% --project "%ROOT%src\CIPHER.Benchmark\CIPHER.Benchmark.csproj" -- --markdown "%MD_OUT%" --json "%JSON_OUT%" %EXTRA_ARGS%
if errorlevel 1 (
  echo [ERROR] Benchmark harness reported failure.
  exit /b 4
)

echo [PASSED] Benchmark report written to %MD_OUT% and %JSON_OUT%
exit /b 0
