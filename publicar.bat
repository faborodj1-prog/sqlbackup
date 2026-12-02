@echo off
setlocal enabledelayedexpansion

title SqlBackup -- Publicacao dos Executaveis
color 0A

echo.
echo =====================================================
echo   SqlBackup -- Geracao dos Executaveis de Producao
echo   Modo   : Self-Contained, Single File, x86
echo   Runtime: win-x86
echo =====================================================
echo.

set "ROOT=%~dp0"
set "OUT=%ROOT%dist"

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
    echo [INFO] Limpando dist\ anterior...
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
:: 3. SqlBackupWorker.exe  (servico Windows -- agente unico)
:: ---------------------------------------------------------
echo [3/3] Publicando SqlBackupWorker.exe (servico Windows) ...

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
:: Monta pasta de deploy final (tudo junto numa unica pasta)
:: ---------------------------------------------------------
echo [INFO] Montando pasta de deploy...
mkdir "%OUT%\deploy"

copy /Y "%OUT%\motor\SqlBackup.exe"          "%OUT%\deploy\SqlBackup.exe"        >nul
copy /Y "%OUT%\motor\appsettings.json"       "%OUT%\deploy\appsettings.json"     >nul
copy /Y "%OUT%\config\SqlBackupConfig.exe"   "%OUT%\deploy\SqlBackupConfig.exe"  >nul
copy /Y "%OUT%\worker\SqlBackupWorker.exe"   "%OUT%\deploy\SqlBackupWorker.exe"  >nul
if exist "%ROOT%LEIAME.txt" copy /Y "%ROOT%LEIAME.txt" "%OUT%\deploy\LEIAME.txt" >nul

echo.
echo =====================================================
echo   PUBLICACAO CONCLUIDA!
echo =====================================================
echo.
echo   Pasta de deploy: dist\deploy\
echo.
echo   Arquivos gerados:
echo     SqlBackup.exe          motor de backup (chamado pelo servico)
echo     SqlBackupConfig.exe    painel de configuracao e gerencia do servico
echo     SqlBackupWorker.exe    agente unico -- servico Windows automatico
echo     appsettings.json       configuracoes (editado pelo Config)
echo.
echo   Como instalar no servidor:
echo     1. Copie dist\deploy\ para C:\Infototal\SqlBackup\
echo     2. Execute SqlBackupConfig.exe como Administrador
echo     3. Configure: Banco de Dados, Pastas, Agendamento
echo     4. Na aba Agendamento, clique em "Instalar Servico"
echo        O SqlBackupWorker.exe e registrado automaticamente
echo        e inicia com o Windows, sem necessidade de login.
echo     5. Pronto. Acompanhe pelo monitor web ou logs locais.
echo.
echo =====================================================

explorer "%OUT%\deploy"
pause
