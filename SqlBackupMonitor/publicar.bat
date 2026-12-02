@echo off
chcp 65001 >nul
setlocal

echo.
echo ============================================
echo   SqlBackup — Build + Empacotamento
echo ============================================
echo.

set ROOT=%~dp0
set OUT=%ROOT%dist
set MONITOR_OUT=%OUT%\SqlBackupMonitor

:: ── Limpa dist anterior ─────────────────────────────────────
if exist "%OUT%" rd /s /q "%OUT%"
mkdir "%OUT%"
mkdir "%MONITOR_OUT%"

:: ── Build SqlBackup (motor) ──────────────────────────────────
echo [1/4] Build SqlBackup...
dotnet publish "%ROOT%SqlBackup\SqlBackup.csproj" ^
    -c Release -r win-x64 --self-contained false ^
    -o "%OUT%\bin" /p:PublishSingleFile=false
if errorlevel 1 ( echo ERRO no build SqlBackup. & pause & exit /b 1 )

:: ── Build SqlBackupConfig (painel) ──────────────────────────
echo [2/4] Build SqlBackupConfig...
dotnet publish "%ROOT%SqlBackupConfig\SqlBackupConfig.csproj" ^
    -c Release -r win-x64 --self-contained false ^
    -o "%OUT%\bin" /p:PublishSingleFile=false
if errorlevel 1 ( echo ERRO no build SqlBackupConfig. & pause & exit /b 1 )

:: ── Build SqlBackupTray ──────────────────────────────────────
echo [3/4] Build SqlBackupTray...
dotnet publish "%ROOT%SqlBackupTray\SqlBackupTray.csproj" ^
    -c Release -r win-x64 --self-contained false ^
    -o "%OUT%\bin" /p:PublishSingleFile=false
if errorlevel 1 ( echo ERRO no build SqlBackupTray. & pause & exit /b 1 )

:: ── Copia arquivos do Monitor (API) ─────────────────────────
echo [4/4] Copiando arquivos do Monitor API...
xcopy /e /i /q "%ROOT%SqlBackupMonitor\SqlBackupMonitor\*"     "%MONITOR_OUT%\SqlBackupMonitor\"
xcopy /q "%ROOT%SqlBackupMonitor\Dockerfile"                    "%MONITOR_OUT%\"
xcopy /q "%ROOT%SqlBackupMonitor\render.yaml"                   "%MONITOR_OUT%\"
xcopy /q "%ROOT%SqlBackupMonitor\deploy.sh"                     "%MONITOR_OUT%\"
if exist "%ROOT%SqlBackupMonitor\LEIAME_MONITOR.txt" ^
    xcopy /q "%ROOT%SqlBackupMonitor\LEIAME_MONITOR.txt"        "%MONITOR_OUT%\"

:: ── Copia appsettings de exemplo ────────────────────────────
if exist "%ROOT%SqlBackup\appsettings.json" ^
    xcopy /q "%ROOT%SqlBackup\appsettings.json"                 "%OUT%\bin\"

:: ── Resultado ───────────────────────────────────────────────
echo.
echo ============================================
echo   Build concluído!
echo ============================================
echo.
echo   Executáveis : %OUT%\bin\
echo   Monitor API : %OUT%\SqlBackupMonitor\
echo.

:: ── Abre a pasta de saída ────────────────────────────────────
explorer "%OUT%"

echo Pressione qualquer tecla para fechar...
pause >nul
