@echo off
cd /d "%~dp0"
powershell -NoProfile -File "eng\Build-DesktopInstaller.ps1"
exit /b %errorlevel%
