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

# Mata qualquer instancia manual do Worker que ainda esteja rodando
$procs = Get-Process -Name "SqlBackupWorker" -ErrorAction SilentlyContinue
if ($procs) {
    Write-Log "Encerrando $($procs.Count) instancia(s) manual(is) do SqlBackupWorker..."
    $procs | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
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
    try {
        Copy-Item $_.FullName (Join-Path $BaseDir $_.Name) -Force
        Write-Log "  OK: $($_.Name)"
        $copiados++
    } catch {
        Write-Log "  ERRO ao copiar $($_.Name): $_"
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
