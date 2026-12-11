@echo off
chcp 65001 >nul
echo =================================================================
echo   ReadRead 一键下载离线中文自然语音（晓晓女声 + 云希男声）
echo =================================================================
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\setup-voices.ps1"
echo.
pause
