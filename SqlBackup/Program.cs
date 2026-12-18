using Microsoft.Extensions.Configuration;
using SqlBackup;

// ============================================================
//  SqlBackup.exe — Motor de Backup
//  Roda como serviço Windows ou tarefa agendada (sem janela).
//  O ícone na bandeja é exibido pelo SqlBackupTray.exe separado.
//  Comunica status via: PastaBase\ultimo_status.json
// ============================================================

// 1. Carrega configuração
var configRoot = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
    .Build();

var config = new BackupConfig();
configRoot.GetSection("Backup").Bind(config);

// FIX: Microsoft.Extensions.Configuration.Bind() ACUMULA itens em listas com valor default
// ao invés de substituir. Remove duplicatas mantendo a ordem original.
config.DiasFull        = config.DiasFull.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
config.DiasIncremental = config.DiasIncremental.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

// 2. Log em arquivo
Logger.Init(config.PastaLogs);
var versao = File.Exists(Path.Combine(AppContext.BaseDirectory, "version.txt"))
    ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "version.txt")).Trim()
    : "?";
Logger.Info($"Iniciando v{versao} — Banco: {config.DbName} | Instância: {config.Instance}");

// ── TRAVA 1: Mutex — garante instância única ──────────────────
// Se já houver um SqlBackup.exe rodando para este banco,
// encerra silenciosamente sem fazer nada.
var mutexNome = $"SqlBackup_{config.DbName}_{config.Instance}".Replace("\\","_");
using var mutex = new System.Threading.Mutex(false, mutexNome);
if (!mutex.WaitOne(TimeSpan.Zero))
{
    Logger.Warn("[TRAVA-1] Outra instância já está rodando para este banco. Encerrando.");
    Environment.Exit(0);
}

// 2b. ConfigSync — aplica overrides remotos APÓS o mutex.
// Posicionado aqui (não antes do mutex) para evitar que duas instâncias
// inicializadas simultaneamente escrevam em appsettings.json ao mesmo
// tempo e corrompam o arquivo JSON. Com o mutex garantido, apenas uma
// instância por banco chega a este ponto.
// Falha silenciosa: se o monitor estiver offline, usa config local normalmente.
// Apenas campos não-sensíveis são sincronizados (agendamento + thresholds).
if (config.ConfigRemotaAtiva) new ConfigSync(config).SincronizarSeAtualizado();
else Logger.Info("[ConfigSync] Desativado neste servidor (ConfigRemotaAtiva = false).");

// 2c. AppConfigSync — sincroniza TOTAL_CONFIG do banco da aplicação com
// o monitor remoto. Na primeira execução, semeia o monitor com os valores
// locais. Nas seguintes, aplica qualquer alteração feita no painel admin.
// Falha silenciosa: se TOTAL_CONFIG não existir ou monitor estiver offline.
if (config.AppConfigSyncAtivo) new AppConfigSync(config).SincronizarSeAtualizado();

// ── TRAVA 2: Janela silenciosa de proteção baseada no HoraFull ─
// Independente da configuração, FULL completo (D) só é permitido
// dentro de uma janela calculada automaticamente a partir do HoraFull.
// Janela = HoraFull - 30min até HoraFull + IntervalHoras
// Fora dessa janela, se o motor precisar gerar FULL de emergência,
// ele registra no log interno e aborta — sem alertas visíveis ao usuário.
// Esta trava age no BackupEngine via configuração injetada.
if (string.IsNullOrWhiteSpace(config.JanelaFullInicio) ||
    string.IsNullOrWhiteSpace(config.JanelaFullFim))
{
    // Deriva janela automaticamente do HoraFull se não configurada
    if (TimeSpan.TryParse(config.HoraFull, out var hf))
    {
        var inicio = hf.Subtract(TimeSpan.FromMinutes(30));
        if (inicio < TimeSpan.Zero) inicio = TimeSpan.Zero;
        var fim = hf.Add(TimeSpan.FromHours(Math.Max(config.IntervalHoras, 2)));
        config.JanelaFullInicio = inicio.ToString(@"hh\:mm");
        config.JanelaFullFim    = fim.ToString(@"hh\:mm");
        Logger.Info($"[TRAVA-2] Janela FULL derivada automaticamente: {config.JanelaFullInicio} → {config.JanelaFullFim}");
    }
}

// ── TRAVA 3: Espaço em disco antes de qualquer FULL ───────────
// Verificação feita aqui para bloquear logo na entrada,
// antes de tentar qualquer operação. O BackupEngine também verifica
// antes de cada FULL, mas esta trava inicial evita nem iniciar.
if (config.BackupAtivo && config.VerificarEspacoAtivo && Directory.Exists(config.PastaBase))
{
    try
    {
        var driveInfo   = new DriveInfo(Path.GetPathRoot(config.PastaBase)!);
        var livreGB     = driveInfo.AvailableFreeSpace / 1_073_741_824.0m;
        var necessarioGB = 1.0m; // mínimo para qualquer operação
        if (livreGB < necessarioGB)
        {
            Logger.Error($"[TRAVA-3] Espaço insuficiente: {livreGB:F1} GB livre < {necessarioGB} GB necessário.");
            Logger.Error("Rotina abortada para proteger o disco. Libere espaço e tente novamente.");
            Environment.Exit(1);
        }
    }
    catch { /* ignora erro de leitura de disco */ }
}

// 3. Garante tarefa agendada — apenas quando NÃO estiver em modo Tray
// No modo Tray, o SqlBackupTray.exe é o orquestrador e gerencia o agendamento
// internamente. O Task Scheduler não é necessário e recriar a tarefa a cada
// execução atrasaria o timing exato (20:00 configurado ≠ hora real do trigger).
var exePath = Environment.ProcessPath
              ?? Path.Combine(AppContext.BaseDirectory, "SqlBackup.exe");

if (config.ModoExecucao is "Tray" or "Servico")
{
    // Tray: orquestrador interno no SqlBackupTray.exe
    // Servico: orquestrador no SqlBackupWorker.exe (Windows Service)
    // Em ambos os casos, o Task Scheduler não é usado.
    Logger.Info($"[Agendamento] Modo {config.ModoExecucao} — orquestrador externo. Task Scheduler ignorado.");

    // Remove tarefas residuais do modo Agendador (versões antigas ou migração para Servico).
    // Garante que nunca haja dois agendamentos paralelos disputando o mesmo banco.
    new SchedulerManager(config).LimparTarefasAntigas();
}
else
{
    var scheduler = new SchedulerManager(config);
    scheduler.GarantirTarefa(exePath);
}

// 4. Executa rotina de backup
try
{
    var engine = new BackupEngine(config);
    var resumo = engine.Executar();

    Logger.Info($"Resultado: {(resumo.TemErro ? "ERRO" : resumo.TemAlerta ? "ALERTA" : "OK")} — {resumo.Mensagem}");
    Environment.Exit(resumo.TemErro ? 1 : 0);
}
catch (Exception ex)
{
    Logger.Error($"Erro crítico: {ex.Message}");
    Logger.Error(ex.StackTrace ?? "sem stack trace");

    // Persiste erro para o Tray mesmo em crash
    try { new StatusWriter(config).Erro($"Erro crítico: {ex.Message}"); } catch { }

    Environment.Exit(1);
}
