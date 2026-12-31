@echo off
setlocal
title Claude Island - instalar
set "ORIGEM=%~dp0app"
set "PASTA=%LOCALAPPDATA%\ClaudeIsland"
set "CONFIG=%APPDATA%\ClaudeIsland"

if not exist "%ORIGEM%\ClaudeIsland.exe" (
  echo.
  echo  Primeiro extraia o ZIP inteiro: botao direito no arquivo, "Extrair tudo".
  echo  Depois abra o Instalar.bat que esta dentro da pasta extraida.
  echo.
  pause
  exit /b 1
)

echo.
echo  Instalando a Claude Island...
if exist "%PASTA%\app\ClaudeIsland.exe" "%PASTA%\app\ClaudeIsland.exe" --sair
ping -n 4 127.0.0.1 >nul
taskkill /f /im ClaudeIsland.exe >nul 2>&1

robocopy "%ORIGEM%" "%PASTA%\app" /MIR /R:3 /W:1 /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 (
  echo  Nao consegui copiar os arquivos. Feche a Claude Island e tente de novo.
  pause
  exit /b 1
)
copy /y "%~dp0Desinstalar.bat" "%PASTA%\Desinstalar.bat" >nul

if exist "%CONFIG%\settings.json" goto atalho
if not exist "%CONFIG%" mkdir "%CONFIG%"
echo.
echo  Quer usar tambem a barra nova e o menu Iniciar novo?
echo  Eles entram no lugar da barra de tarefas do Windows.
echo  Da para ligar ou desligar depois, nas Configuracoes da ilha.
echo.
choice /c SN /n /m " Digite S para sim ou N para nao: "
if errorlevel 2 (
  >"%CONFIG%\settings.json" echo {"DockEnabled":false,"MusicInPill":false}
) else (
  >"%CONFIG%\settings.json" echo {"DockEnabled":true,"MusicInPill":false}
)

:atalho
powershell -NoProfile -Command "$s=(New-Object -ComObject WScript.Shell).CreateShortcut($env:APPDATA+'\Microsoft\Windows\Start Menu\Programs\Claude Island.lnk'); $s.TargetPath=$env:LOCALAPPDATA+'\ClaudeIsland\app\ClaudeIsland.exe'; $s.Save()"

explorer.exe "%PASTA%\app\ClaudeIsland.exe"
echo.
echo  Pronto! A ilha aparece no topo da tela.
echo  Passe o mouse no centro do topo para abrir.
echo.
pause