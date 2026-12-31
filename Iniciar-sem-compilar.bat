@echo off
rem Abre a Claude Island ja instalada (sem compilar de novo), independente desta janela.
if not exist "%LOCALAPPDATA%\ClaudeIsland\app\ClaudeIsland.exe" (
  echo Ainda nao instalada. Rode primeiro o Abrir-Claude-Island.bat
  pause
  exit /b 1
)
explorer.exe "%LOCALAPPDATA%\ClaudeIsland\app\ClaudeIsland.exe"
