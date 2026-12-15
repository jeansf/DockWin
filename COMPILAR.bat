@echo off
setlocal
cd /d "%~dp0"
title DockWin - compilando

dotnet --list-sdks 2>nul | findstr /r "[0-9]" >nul
if errorlevel 1 (
  echo.
  echo  O .NET SDK nao esta instalado.
  echo  Abra o Terminal e rode:
  echo.
  echo      winget install Microsoft.DotNet.SDK.10
  echo.
  echo  Depois feche e abra este arquivo de novo.
  echo.
  pause
  exit /b 1
)

rem fecha o DockWin aberto do jeito certo (devolve a barra de tarefas do Windows); se nao der, a forca
if exist "dist\DockWin.exe" start "" /wait "dist\DockWin.exe" --sair
timeout /t 2 >nul
taskkill /im DockWin.exe /f >nul 2>&1

echo Compilando o DockWin...
dotnet publish "src\DockWin.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "dist"
if errorlevel 1 (
  echo.
  echo  A compilacao falhou. Copie a mensagem de erro acima e me mande.
  pause
  exit /b 1
)

echo.
echo  Pronto! O programa esta em: %~dp0dist\DockWin.exe
echo  Abrindo agora...
start "" "%~dp0dist\DockWin.exe"
timeout /t 4 >nul
