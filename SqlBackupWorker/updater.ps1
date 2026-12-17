# SqlBackup Auto-Updater
# Invocado pelo BackupWorker apos download e extracao do pacote.
# Fluxo: aguarda servico parar -> copia arquivos -> inicia servico

param(
    [string]$ServiceName = "SqlBackupService"
)

$BaseDir   = $PSScriptRoot
$UpdateDir = Join-Path $BaseDir "update"
$LogFile   = Join-Path $BaseDir "update.log"

function Write-Log {
    param([string]$msg)
    $line = "$(Get-Date -Format 'dd/MM/yyyy HH:mm:ss') $msg"
    Add-Content -Path $LogFile -Value $line -Encoding UTF8
    Write-Host $line
}

Write-Log "=== Updater iniciado ==="

# 1. Aguarda o servico parar (timeout 60s)
$waited = 0
while ($waited -lt 60) {
    $svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
    if ($null -eq $svc -or $svc.Status -eq 'Stopped') { break }
    Start-Sleep -Seconds 2
    $waited += 2
}

if ($waited -ge 60) {
    Write-Log "Timeout aguardando parada. Forcando stop..."
    Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 3
} else {
    Write-Log "Servico parado apos ${waited}s."
}

# Mata qualquer instancia do Worker ainda rodando (manual ou servico)
$procs = Get-Process -Name "SqlBackupWorker" -ErrorAction SilentlyContinue
if ($procs) {
    Write-Log "Encerrando $($procs.Count) instancia(s) do SqlBackupWorker..."
    $procs | Stop-Process -Force -ErrorAction SilentlyContinue
    # Aguarda ate 10s para o SO liberar o handle do arquivo
    $t = 0
    while ($t -lt 10) {
        Start-Sleep -Seconds 1
        $t++
        if (-not (Get-Process -Name "SqlBackupWorker" -ErrorAction SilentlyContinue)) { break }
    }
    Write-Log "Processos encerrados apos ${t}s."
}

# 2. Verifica pasta update\
if (-not (Test-Path $UpdateDir)) {
    Write-Log "ERRO: pasta update\ nao encontrada em $UpdateDir"
    exit 1
}

# Arquivos preservados (nunca substituidos pelo update)
$preservar = @("appsettings.json", "sqlbackup_controle.db", "update.log")

Write-Log "Copiando arquivos de $UpdateDir para $BaseDir..."
$copiados = 0
Get-ChildItem $UpdateDir -File | Where-Object { $_.Name -notin $preservar } | ForEach-Object {
    $src      = $_.FullName
    $dest     = Join-Path $BaseDir $_.Name
    $fileName = $_.Name
    $ok       = $false

    # Tentativa com retry: até 60s aguardando o SO liberar o handle
    for ($r = 1; $r -le 30; $r++) {
        try {
            Copy-Item $src $dest -Force -ErrorAction Stop
            Write-Log "  OK: $fileName$(if ($r -gt 1) { " (tentativa $r)" })"
            $copiados++
            $ok = $true
            break
        } catch {
            if ($r -eq 30) {
                # Tentativa final: rename + copy (funciona se o handle nao for exclusivo)
                try {
                    $old = $dest + ".old"
                    if (Test-Path $old) { Remove-Item $old -Force -ErrorAction SilentlyContinue }
                    Rename-Item $dest $old -ErrorAction Stop
                    Copy-Item $src $dest -Force -ErrorAction Stop
                    Write-Log "  OK (via rename): $fileName"
                    $copiados++
                    $ok = $true
                } catch {
                    Write-Log "  ERRO ao copiar ${fileName}: $($_.Exception.Message)"
                }
            } else {
                Start-Sleep -Seconds 2
            }
        }
    }
}
Write-Log "$copiados arquivo(s) copiado(s)."

# 3. Remove pasta temporaria
Remove-Item $UpdateDir -Recurse -Force -ErrorAction SilentlyContinue
Write-Log "Pasta update\ removida."

# 4. Inicia o servico
Write-Log "Iniciando servico $ServiceName..."
Start-Service $ServiceName -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3

$svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
if ($null -ne $svc -and $svc.Status -eq 'Running') {
    Write-Log "Servico iniciado com sucesso."
} else {
    Write-Log "AVISO: servico pode nao ter iniciado. Verifique o Gerenciador de Servicos."
}

# Lê versão instalada para log final
$versionFile = Join-Path $BaseDir "version.txt"
$versao = if (Test-Path $versionFile) { Get-Content $versionFile -Raw } else { "?" }
Write-Log "=== Atualizacao concluida. Versao instalada: $($versao.Trim()) ==="
exit 0
