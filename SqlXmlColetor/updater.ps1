# updater.ps1 — atualiza SqlXmlColetor.exe
# Executado pelo proprio app apos baixar o ZIP em update\
# Arquivos preservados (nunca sobrescritos): xmlcoletor.db (fica em %AppData%), update.log

$exeDir    = Split-Path -Parent $MyInvocation.MyCommand.Path
$updateDir = Join-Path $exeDir "update"
$logFile   = Join-Path $exeDir "update.log"

function Log($msg) {
    $ts = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    "$ts  $msg" | Out-File $logFile -Append -Encoding utf8
}

Log "=== Updater iniciado ==="

# Para o processo se ainda estiver rodando
$proc = Get-Process "SqlXmlColetor" -ErrorAction SilentlyContinue
if ($proc) {
    Log "Encerrando SqlXmlColetor.exe (PID $($proc.Id))"
    $proc.CloseMainWindow() | Out-Null
    Start-Sleep -Seconds 3
    if (!$proc.HasExited) {
        $proc | Stop-Process -Force
        Start-Sleep -Seconds 2
    }
    Log "Processo encerrado"
}

# Aguarda o arquivo ser liberado
Start-Sleep -Seconds 1

# Copia arquivos do update\ para a pasta principal
$arquivos = @("SqlXmlColetor.exe", "version.txt", "updater.ps1")
foreach ($arq in $arquivos) {
    $src = Join-Path $updateDir $arq
    $dst = Join-Path $exeDir $arq
    if (Test-Path $src) {
        try {
            Copy-Item $src $dst -Force
            Log "Copiado: $arq"
        } catch {
            Log "ERRO ao copiar $arq`: $_"
        }
    }
}

# Remove pasta update apos copiar
try {
    Remove-Item $updateDir -Recurse -Force -ErrorAction SilentlyContinue
    Log "Pasta update\ removida"
} catch {}

# Reinicia o app
$exe = Join-Path $exeDir "SqlXmlColetor.exe"
if (Test-Path $exe) {
    Log "Reiniciando SqlXmlColetor.exe"
    Start-Process $exe
} else {
    Log "ERRO: SqlXmlColetor.exe nao encontrado em $exeDir"
}

Log "=== Updater concluido ==="
