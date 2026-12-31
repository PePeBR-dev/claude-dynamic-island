@echo off
chcp 65001 >nul
title Claude Island - instalando
cd /d "%~dp0"

echo Fechando a Claude Island se estiver aberta...
taskkill /f /im ClaudeIsland.exe >nul 2>&1

echo Compilando (a primeira vez demora um pouco)...
dotnet publish -c Release -r win-x64 --self-contained false -o "%LOCALAPPDATA%\ClaudeIsland\app"
if errorlevel 1 (
  echo.
  echo ERRO ao compilar. Copie o texto acima e mande para o Claude.
  pause
  exit /b 1
)

rem Abre pelo Explorador: a ilha fica independente desta janela (fechar o cmd nao a fecha)
explorer.exe "%LOCALAPPDATA%\ClaudeIsland\app\ClaudeIsland.exe"
echo.
echo Pronto! A Claude Island abriu e continua rodando mesmo se voce fechar esta janela.
timeout /t 4 >nul
