@echo off
setlocal EnableExtensions DisableDelayedExpansion

set "ROOT=%~dp0"
set "CONFIG=%~1"
if "%CONFIG%"=="" set "CONFIG=Release"

if not exist "%ROOT%CIPHER.sln" (
  echo [ERROR] CIPHER.sln was not found. Run this script from the CIPHER repository root.
  exit /b 2
)

if not exist "%ROOT%logs" mkdir "%ROOT%logs" >nul 2>&1
set "LOG=%ROOT%logs\package-%CONFIG%.log"

echo CIPHER packaging check > "%LOG%"
echo Started: %DATE% %TIME% >> "%LOG%"

echo [CIPHER] Checking offline dependency bundle...
call "%ROOT%install-dependencies.bat"
if errorlevel 1 (
  echo [ERROR] Packaging is blocked because the offline dependency bundle is incomplete.
  echo [ERROR] No MSI was created. See %ROOT%logs\install-dependencies.log
  exit /b 2
)

if not exist "%ROOT%src\CIPHER.Installer\CIPHER.Installer.wixproj" (
  echo [ERROR] The WiX installer project does not exist yet.
  echo [ERROR] No MSI was created. The offline MSI is implemented in Stage 10.
  echo [INFO] Log: %LOG%
  exit /b 3
)

echo [CIPHER] Publishing CIPHER.App (win-x64, %CONFIG%, self-contained)...
dotnet publish "%ROOT%src\CIPHER.App\CIPHER.App.csproj" -c %CONFIG% -r win-x64 --self-contained true -o "%ROOT%artifacts\publish\win-x64" >> "%LOG%" 2>&1
if errorlevel 1 (
  echo [ERROR] dotnet publish failed. See %LOG%
  exit /b 4
)

echo [CIPHER] Building CIPHER.msi (%CONFIG%)...
dotnet build "%ROOT%src\CIPHER.Installer\CIPHER.Installer.wixproj" -c %CONFIG% >> "%LOG%" 2>&1
if errorlevel 1 (
  echo [ERROR] WiX MSI build failed. See %LOG%
  exit /b 5
)

set "MSI=%ROOT%artifacts\CIPHER.msi"
if not exist "%MSI%" (
  echo [ERROR] The WiX build reported success but artifacts\CIPHER.msi was not produced. >> "%LOG%"
  echo [ERROR] The WiX build reported success but artifacts\CIPHER.msi was not produced. See %LOG%
  exit /b 6
)

powershell -NoProfile -Command "$h=(Get-FileHash -LiteralPath '%MSI%' -Algorithm SHA256).Hash.ToLowerInvariant(); \"$h  CIPHER.msi\" | Set-Content -LiteralPath '%MSI%.sha256' -Encoding ascii" >> "%LOG%" 2>&1

echo [PASSED] CIPHER.msi built successfully: %MSI% >> "%LOG%"
echo [PASSED] CIPHER.msi built successfully: %MSI%
echo [INFO] Harvested MSI: %MSI%
echo [INFO] Checksum file: %MSI%.sha256
echo [INFO] Log: %LOG%
exit /b 0
