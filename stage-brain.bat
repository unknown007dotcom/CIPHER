@echo off
setlocal EnableExtensions DisableDelayedExpansion

set "ROOT=%~dp0"
echo [CIPHER] Staging optional lightweight offline GGUF AI brain...
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%scripts\stage-local-brain.ps1" %*
exit /b %ERRORLEVEL%
