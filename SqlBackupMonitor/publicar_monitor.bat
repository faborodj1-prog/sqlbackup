@echo off
chcp 65001 >nul
setlocal

echo.
echo ============================================
echo   SqlBackup Monitor — Deploy para Render
echo ============================================
echo.

:: ROOT = pasta SqlBackupMonitor\ (onde este bat está)
set "ROOT=%~dp0"

:: ── Verifica se git está disponível ──────────────────────────
where git >nul 2>&1
if errorlevel 1 (
    echo [ERRO] git nao encontrado no PATH.
    echo        Instale o Git em https://git-scm.com
    pause & exit /b 1
)

:: ── Pede mensagem de commit ──────────────────────────────────
set "MSG=deploy: atualizacao SqlBackup Monitor"
set /p "MSG=Mensagem do commit [%MSG%]: "
if "%MSG%"=="" set "MSG=deploy: atualizacao SqlBackup Monitor"

:: ── Vai para a raiz do repositório (um nível acima) ─────────
cd /d "%ROOT%.."

echo.
echo [1/3] Adicionando arquivos ao git...
git add SqlBackupMonitor/
git status --short

echo.
echo [2/3] Commitando: "%MSG%"
git commit -m "%MSG%"
if errorlevel 1 (
    echo [INFO] Nada novo para commitar — continuando.
)

echo.
echo [3/3] Enviando para GitHub (branch main)...
git push origin main
if errorlevel 1 (
    echo [ERRO] Falha no push. Verifique a conexao e as credenciais do git.
    pause & exit /b 1
)

echo.
echo ============================================
echo   Push concluido!
echo ============================================
echo.
echo   O Render detectará o push automaticamente
echo   e iniciará o deploy em ~2 minutos.
echo.
echo   Acompanhe em: https://dashboard.render.com
echo.
echo Pressione qualquer tecla para fechar...
pause >nul
