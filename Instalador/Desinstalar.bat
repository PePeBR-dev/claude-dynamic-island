@echo off
setlocal
title Claude Island - desinstalar
set "PASTA=%LOCALAPPDATA%\ClaudeIsland"
set "CONFIG=%APPDATA%\ClaudeIsland"
echo.
choice /c SN /n /m " Remover a Claude Island deste computador? (S/N): "
if errorlevel 2 exit /b 0

if exist "%PASTA%\app\ClaudeIsland.exe" "%PASTA%\app\ClaudeIsland.exe" --sair
ping -n 5 127.0.0.1 >nul
taskkill /f /im ClaudeIsland.exe >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v ClaudeIsland /f >nul 2>&1
del /q "%APPDATA%\Microsoft\Windows\Start Menu\Programs\Claude Island.lnk" >nul 2>&1
if exist "%PASTA%\app\ClaudeIsland.dll" rd /s /q "%PASTA%\app"

if exist "%CONFIG%\settings.json" (
  echo.
  choice /c SN /n /m " Apagar tambem as configuracoes e contas conectadas? Nao da para desfazer. (S/N): "
  if not errorlevel 2 rd /s /q "%CONFIG%"
)
echo.
echo  Pronto, a Claude Island foi removida.
echo.
pause