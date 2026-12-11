@echo off
chcp 65001 >nul
echo =================================================================
echo   可选：将本地离线语音（晓晓 / 云希）注册为 Windows 全系统 SAPI5 语音
echo =================================================================
echo.
echo 说明：
echo   1. 直接运行 ReadRead.exe 无需执行此脚本，已内置免注册离线朗读。
echo   2. 仅当你希望其他软件（如 Calibre / Koodo / Balabolka 等）也能用
echo      晓晓、云希离线语音时，才需要运行本脚本。
echo   3. 在弹出的安装窗口中，将“本地语音路径 (Local voice path)”设为：
echo      %~dp0voices
echo.
pause
powershell -NoProfile -Command "Start-Process -FilePath '%~dp0adapter\Installer.exe' -Verb RunAs"
