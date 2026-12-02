@echo off
setlocal EnableExtensions DisableDelayedExpansion

set "ROOT=%~dp0"
set "MSI=%~1"
if "%MSI%"=="" set "MSI=%ROOT%artifacts\CIPHER.msi"

if not exist "%MSI%" (
  echo [ERROR] MSI not found at "%MSI%". Build it first with package.bat Release.
  exit /b 2
)

set "HARNESS=%ROOT%src\CIPHER.MilestoneTest\bin\Release\net10.0-windows\CIPHER.MilestoneTest.exe"
if exist "%HARNESS%" (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%scripts\verify-offline-install.ps1" -MsiPath "%MSI%" -MilestoneHarness "%HARNESS%"
) else (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%scripts\verify-offline-install.ps1" -MsiPath "%MSI%"
)
exit /b %ERRORLEVEL%
