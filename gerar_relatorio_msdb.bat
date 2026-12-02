@echo off
setlocal enabledelayedexpansion
REM ============================================================
REM Gera relatorio em TXT com o resultado das queries de
REM investigacao do msdb (cadeia de LOG / arquivo "fantasma").
REM Saida: C:\Infototal\investigacao_msdb_food.txt
REM ============================================================

set INSTANCIA=localhost,1433
set USUARIO=user_infototal
set SENHA=123@info99
set SQLFILE=%~dp0investigar_msdb_log_fantasma.sql
set SAIDA=C:\Infototal\investigacao_msdb_food.txt

if not exist C:\Infototal (
    mkdir C:\Infototal
)

REM ── Localiza o sqlcmd.exe (pode nao estar no PATH) ──────────
set SQLCMD=
where sqlcmd >nul 2>nul
if %ERRORLEVEL% EQU 0 (
    set SQLCMD=sqlcmd
) else (
    for %%P in (
        "C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE"
        "C:\Program Files\Microsoft SQL Server\150\Tools\Binn\SQLCMD.EXE"
        "C:\Program Files\Microsoft SQL Server\140\Tools\Binn\SQLCMD.EXE"
        "C:\Program Files\Microsoft SQL Server\130\Tools\Binn\SQLCMD.EXE"
        "C:\Program Files\Microsoft SQL Server\120\Tools\Binn\SQLCMD.EXE"
        "C:\Program Files (x86)\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE"
        "C:\Program Files (x86)\Microsoft SQL Server\140\Tools\Binn\SQLCMD.EXE"
        "C:\Program Files (x86)\Microsoft SQL Server\130\Tools\Binn\SQLCMD.EXE"
    ) do (
        if exist %%P (
            set SQLCMD=%%~P
            goto :achou
        )
    )
)
:achou

if "%SQLCMD%"=="" (
    echo.
    echo ERRO: sqlcmd.exe nao foi encontrado neste computador.
    echo Instale o "Microsoft Command Line Utilities for SQL Server" ou
    echo execute o arquivo .sql diretamente pelo SQL Server Management Studio
    echo ^(abra investigar_msdb_log_fantasma.sql, aperte F5 e salve os
    echo resultados como .txt em C:\Infototal^).
    echo.
    pause
    exit /b 1
)

echo Usando: %SQLCMD%
echo Conectando em %INSTANCIA% (login SQL: %USUARIO%) e executando consultas...
"%SQLCMD%" -S %INSTANCIA% -U %USUARIO% -P "%SENHA%" -i "%SQLFILE%" -o "%SAIDA%" -w 250 -W

if %ERRORLEVEL% EQU 0 (
    echo.
    echo Relatorio gerado com sucesso em: %SAIDA%
    echo Abrindo o arquivo...
    notepad "%SAIDA%"
) else (
    echo.
    echo ERRO ao executar a consulta. Verifique:
    echo  - Instancia/porta: %INSTANCIA%
    echo  - Usuario/senha SQL: %USUARIO%
    echo  - Se o servico SQL Server esta rodando e aceitando conexoes TCP/IP na porta 1433
)

pause
