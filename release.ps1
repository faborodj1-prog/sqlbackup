# SqlBackup — Script de release
# Uso: .\release.ps1
# Fluxo: compila Worker → cria ZIP → cria GitHub Release → exibe env vars para o Render

$ErrorActionPreference = "Stop"
$gh = "C:\Program Files\GitHub CLI\gh.exe"
$repo = "faborodj1-prog/sqlbackup-monitor"

# ── 1. Lê versão atual ──────────────────────────────────────────────────────
$versionFile = "$PSScriptRoot\SqlBackupWorker\version.txt"
$version = (Get-Content $versionFile -Raw).Trim()
Write-Host "Versao: $version"

# ── 2. Compila Worker ────────────────────────────────────────────────────────
Write-Host "`nCompilando SqlBackupWorker..."
dotnet publish "$PSScriptRoot\SqlBackupWorker\SqlBackupWorker.csproj" `
    -c Release -r win-x86 --self-contained true `
    -o "$PSScriptRoot\dist\worker\" | Select-Object -Last 3

# Copia worker atualizado para dist\deploy
Copy-Item "$PSScriptRoot\dist\worker\SqlBackupWorker.exe" "$PSScriptRoot\dist\deploy\" -Force
Copy-Item "$PSScriptRoot\dist\worker\updater.ps1"         "$PSScriptRoot\dist\deploy\" -Force

# Garante version.txt correto em todos os lugares (fonte = SqlBackupWorker\version.txt)
$version | Out-File "$PSScriptRoot\dist\worker\version.txt"  -Encoding utf8 -NoNewline
$version | Out-File "$PSScriptRoot\dist\deploy\version.txt"  -Encoding utf8 -NoNewline

# ── 3. Cria ZIP de atualização ───────────────────────────────────────────────
$zipPath = "$PSScriptRoot\dist\sqlbackup_v${version}.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

$excludes = @("appsettings.json","appsettings-ol.json","sqlbackup_controle.db","LEIAME.txt")
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($zipPath, 'Create')
Get-ChildItem "$PSScriptRoot\dist\deploy" -File | Where-Object { $_.Name -notin $excludes } | ForEach-Object {
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
        $archive, $_.FullName, $_.Name,
        [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    Write-Host "  + $($_.Name) ($([math]::Round($_.Length/1MB,1)) MB)"
}
$archive.Dispose()
$zipMB = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
Write-Host "ZIP: $zipPath ($zipMB MB)"

# ── 4. Cria GitHub Release ───────────────────────────────────────────────────
Write-Host "`nCriando GitHub Release v$version..."

# Remove release anterior com a mesma tag se existir
& $gh release delete "v$version" --repo $repo --yes 2>$null

$releaseUrl = & $gh release create "v$version" "$zipPath#sqlbackup_v${version}.zip" `
    --repo $repo `
    --title "v$version" `
    --notes "Release v$version do SqlBackup"

Write-Host "Release: $releaseUrl"

# ── 5. Exibe env vars para configurar no Render ──────────────────────────────
$downloadUrl = "https://github.com/$repo/releases/download/v${version}/sqlbackup_v${version}.zip"
Write-Host "`n========================================================="
Write-Host "Configure no painel do Render (Environment > Edit):"
Write-Host "  VERSAO_ATUAL  = $version"
Write-Host "  UPDATE_URL    = $downloadUrl"
Write-Host "=========================================================`n"
