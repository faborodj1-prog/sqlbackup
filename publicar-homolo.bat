@echo off
setlocal enabledelayedexpansion

title SqlBackup -- Build de Homologacao (local)
color 0B

echo.
echo =====================================================
echo   SqlBackup -- Build de Homologacao
echo   Modo   : Release, Self-Contained, Single File, x86
echo   Saida  : dist-homolo\deploy\
echo   Git    : nenhuma alteracao -- somente build local
echo =====================================================
echo.

set "ROOT=%~dp0"
set "OUT=%ROOT%dist-homolo"

where dotnet >nul 2>&1
if errorlevel 1 (
    echo [ERRO] dotnet CLI nao encontrado no PATH.
    echo        Instale o .NET 8 SDK em https://dotnet.microsoft.com/download
    pause & exit /b 1
)

for /f "tokens=*" %%v in ('dotnet --version') do set "DOTNET_VER=%%v"
echo [INFO] dotnet versao: %DOTNET_VER%
echo.

if exist "%OUT%" (
    echo [INFO] Limpando dist-homolo\ anterior...
    rd /s /q "%OUT%"
)
mkdir "%OUT%"

:: ---------------------------------------------------------
:: 1. SqlBackup.exe  (motor de backup)
:: ---------------------------------------------------------
echo [1/3] Publicando SqlBackup.exe (motor) ...

dotnet publish "%ROOT%SqlBackup\SqlBackup.csproj" ^
    -c Release -r win-x86 --self-contained true ^
    /p:PublishSingleFile=true ^
    /p:EnableCompressionInSingleFile=true ^
    /p:IncludeNativeLibrariesForSelfExtract=true ^
    /p:PublishReadyToRun=true ^
    -o "%OUT%\motor" --nologo

if errorlevel 1 ( echo [ERRO] Falha ao publicar SqlBackup.exe & pause & exit /b 1 )

if exist "%ROOT%SqlBackup\appsettings.json" (
    copy /Y "%ROOT%SqlBackup\appsettings.json" "%OUT%\motor\appsettings.json" >nul
)
echo [OK] SqlBackup.exe publicado.
echo.

:: ---------------------------------------------------------
:: 2. SqlBackupConfig.exe  (painel de configuracao)
:: ---------------------------------------------------------
echo [2/3] Publicando SqlBackupConfig.exe (painel) ...

dotnet publish "%ROOT%SqlBackupConfig\SqlBackupConfig.csproj" ^
    -c Release -r win-x86 --self-contained true ^
    /p:PublishSingleFile=true ^
    /p:EnableCompressionInSingleFile=true ^
    /p:IncludeNativeLibrariesForSelfExtract=true ^
    /p:PublishReadyToRun=true ^
    -o "%OUT%\config" --nologo

if errorlevel 1 ( echo [ERRO] Falha ao publicar SqlBackupConfig.exe & pause & exit /b 1 )
echo [OK] SqlBackupConfig.exe publicado.
echo.

:: ---------------------------------------------------------
:: 3. SqlBackupWorker.exe  (servico Windows)
:: ---------------------------------------------------------
echo [3/3] Publicando SqlBackupWorker.exe (servico) ...

dotnet publish "%ROOT%SqlBackupWorker\SqlBackupWorker.csproj" ^
    -c Release -r win-x86 --self-contained true ^
    /p:PublishSingleFile=true ^
    /p:EnableCompressionInSingleFile=true ^
    /p:IncludeNativeLibrariesForSelfExtract=true ^
    /p:PublishReadyToRun=true ^
    -o "%OUT%\worker" --nologo

if errorlevel 1 ( echo [ERRO] Falha ao publicar SqlBackupWorker.exe & pause & exit /b 1 )
echo [OK] SqlBackupWorker.exe publicado.
echo.

:: ---------------------------------------------------------
:: Monta pasta de deploy final
:: ---------------------------------------------------------
echo [INFO] Montando dist-homolo\deploy\ ...
mkdir "%OUT%\deploy"

copy /Y "%OUT%\motor\SqlBackup.exe"         "%OUT%\deploy\SqlBackup.exe"        >nul
copy /Y "%OUT%\motor\appsettings.json"      "%OUT%\deploy\appsettings.json"     >nul
copy /Y "%OUT%\config\SqlBackupConfig.exe"  "%OUT%\deploy\SqlBackupConfig.exe"  >nul
copy /Y "%OUT%\worker\SqlBackupWorker.exe"  "%OUT%\deploy\SqlBackupWorker.exe"  >nul

echo.
echo =====================================================
echo   BUILD DE HOMOLOGACAO CONCLUIDO!
echo =====================================================
echo.
echo   Pasta: dist-homolo\deploy\
echo.
echo   Arquivos gerados:
echo     SqlBackup.exe          motor de backup
echo     SqlBackupConfig.exe    painel de configuracao
echo     SqlBackupWorker.exe    servico Windows
echo     appsettings.json       configuracoes atuais
echo.
echo   Nenhuma alteracao foi feita no git.
echo   Use publicar.bat para gerar o build de producao
echo   quando estiver pronto para subir.
echo.
echo =====================================================

explorer "%OUT%\deploy"
pause
