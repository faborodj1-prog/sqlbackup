using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System.Diagnostics;

namespace SqlBackupWorker
{
    /// <summary>
    /// Serviço Windows que substitui o SqlBackupTray em servidores sem sessão de usuário.
    /// Lógica idêntica ao BackupOrquestrador do Tray — timer de 60s, SQLite de estado,
    /// spawn do SqlBackup.exe, timeout de 4h, limpeza automática de 15 dias.
    /// </summary>
    public sealed class BackupWorker : BackgroundService
    {
        private readonly ILogger<BackupWorker> _logger;
        private readonly IConfiguration        _cfg;

        // Caminhos derivados do diretório do exe (não do CWD, que em serviços = System32)
        private readonly string _baseDir;
        private readonly string _motorPath;
        private readonly string _appsettingsPath;

        // 0 = livre · 1 = motor em execução. Interlocked garante atomicidade.
        private int _rodando = 0;

        private WorkerDb? _db;

        // Controle do intervalo de sync de XMLs
        private DateTime _ultimoXmlSync = DateTime.MinValue;

        // Controle de verificação de versão (auto-update)
        private DateTime _ultimaVersaoCheck = DateTime.MinValue;
        private readonly IHostApplicationLifetime _lifetime;
        private static readonly HttpClient _httpUpdate = new() { Timeout = TimeSpan.FromMinutes(10) };

        public BackupWorker(ILogger<BackupWorker> logger, IConfiguration cfg, IHostApplicationLifetime lifetime)
        {
            _logger          = logger;
            _cfg             = cfg;
            _lifetime        = lifetime;
            _baseDir         = AppContext.BaseDirectory;
            _motorPath       = Path.Combine(_baseDir, "SqlBackup.exe");
            _appsettingsPath = Path.Combine(_baseDir, "appsettings.json");
        }

        // ================================================================
        // INICIALIZAÇÃO DO SERVIÇO
        // ================================================================
        public override Task StartAsync(CancellationToken cancellationToken)
        {
            var versao = File.Exists(Path.Combine(_baseDir, "version.txt"))
                ? File.ReadAllText(Path.Combine(_baseDir, "version.txt")).Trim()
                : "?";
            _logger.LogInformation("SqlBackup Worker Service v{Versao} iniciando...", versao);

            // SQLite → pasta de controle (PastaBase\logs não existe ainda, usa PastaBase)
            var pastaBase = LerPastaBase() ?? _baseDir;
            _db = new WorkerDb(pastaBase);

            // Se o motor travou na sessão anterior (crash/kill), libera o lock
            bool motorVivo = Process.GetProcessesByName("SqlBackup").Length > 0;
            if (!motorVivo)
            {
                _db.MarcarRodando(false);
                _logger.LogInformation("Lock de execução anterior liberado (motor não está rodando).");
            }

            // Agenda primeira execução se não há registro
            var (_, proxima, _, _, _) = _db.LerEstado();
            if (proxima == null)
            {
                var primeira = DateTime.Now.AddMinutes(5);
                _db.DefinirProximaExecucao(primeira);
                _logger.LogInformation("Primeira execução agendada para {Hora:HH:mm}", primeira);
            }
            else
            {
                _logger.LogInformation("Próxima execução agendada para {Hora:dd/MM HH:mm}", proxima.Value);
            }

            _logger.LogInformation("Motor: {Motor} | PastaBase: {Pasta}", _motorPath, pastaBase);
            return base.StartAsync(cancellationToken);
        }

        // ================================================================
        // LOOP PRINCIPAL — verifica a cada 60 segundos
        // ================================================================
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    Verificar();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Erro inesperado no ciclo de verificação.");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break; // serviço sendo parado
                }
            }

            _logger.LogInformation("Worker encerrado.");
        }

        // ================================================================
        // VERIFICAÇÃO — determina se é hora de disparar o motor
        // ================================================================
        private void Verificar()
        {
            if (_db == null) return;

            // Impede double-spawn via Interlocked (thread-safe entre Verificar e Task.Run)
            if (Interlocked.CompareExchange(ref _rodando, 0, 0) == 1) return;

            var (estaRodando, proxima, _, _, _) = _db.LerEstado();

            if (estaRodando)
            {
                // Verifica se SqlBackup.exe ainda está rodando de verdade
                bool motorVivo = Process.GetProcessesByName("SqlBackup").Length > 0;
                if (!motorVivo)
                {
                    // Motor terminou sem atualizar SQLite (crash/kill)
                    _logger.LogWarning("Motor marcado como rodando mas processo não encontrado. Liberando lock.");
                    _db.MarcarRodando(false);
                }
                else
                {
                    return; // motor realmente em execução
                }
            }

            // ── Medição de carga do SQL Server (a cada tick) ──────────
            MedirCargaSqlServer();

            // ── Sync de XMLs (NF-e / NFC-e) ───────────────────────────
            VerificarXmlSync();

            // ── Verificação de atualização (1× por dia) ────────────────
            if ((DateTime.Now - _ultimaVersaoCheck).TotalHours >= 24 && Ativo("AutoUpdateAtivo"))
                Task.Run(VerificarAtualizacao);

            if (proxima == null || DateTime.Now < proxima) return;

            if (!File.Exists(_motorPath))
            {
                _logger.LogWarning("SqlBackup.exe não encontrado em: {Path}", _motorPath);
                return;
            }

            // Marca como rodando (atomicamente)
            if (Interlocked.CompareExchange(ref _rodando, 1, 0) != 0) return;
            _db.MarcarRodando(true);
            _logger.LogInformation("Disparando motor de backup...");

            Task.Run(ExecutarMotor);
        }

        /// <summary>Chave Sim/Não do appsettings (Backup:{chave}). Ausente = ligada (padrão).</summary>
        private bool Ativo(string chave) =>
            !bool.TryParse(_cfg[$"Backup:{chave}"], out var v) || v;

        // ── Sync de XMLs — executa em background sem bloquear o timer ──
        private void VerificarXmlSync()
        {
            // Usa intervalo do monitor remoto se disponível; senão usa appsettings.json
            int interval = XmlSync.IntervalOverride > 0
                ? XmlSync.IntervalOverride
                : (int.TryParse(_cfg["Backup:XmlSyncIntervalMinutos"], out var xi) && xi > 0 ? xi : 15);

            if ((DateTime.Now - _ultimoXmlSync).TotalMinutes < interval) return;

            // XmlSyncAtivo = false desativa explicitamente; se ausente, usa comportamento legado (URL vazia = pula)
            if (bool.TryParse(_cfg["Backup:XmlSyncAtivo"], out var ativo) && !ativo) return;

            // Verifica se há alguma URL configurada (XmlMonitorUrl ou fallback MonitorUrl)
            var xmlUrl = (_cfg["Backup:XmlMonitorUrl"] ?? "").Trim();
            if (string.IsNullOrEmpty(xmlUrl))
                xmlUrl = (_cfg["Backup:MonitorUrl"] ?? "").Trim();
            if (string.IsNullOrWhiteSpace(xmlUrl)) return;

            _ultimoXmlSync = DateTime.Now;
            Task.Run(() =>
            {
                try { new XmlSync(_cfg, _logger).Sincronizar(); }
                catch (Exception ex) { _logger.LogWarning("[XmlSync] Falha: {Msg}", ex.Message); }
            });
        }

        // ================================================================
        // EXECUÇÃO DO MOTOR (thread do Task.Run — não bloqueia o timer)
        // ================================================================
        private void ExecutarMotor()
        {
            var inicio = DateTime.Now;
            try
            {
                var psi = new ProcessStartInfo(_motorPath)
                {
                    UseShellExecute  = false,
                    CreateNoWindow   = true,
                    WorkingDirectory = _baseDir,
                };

                using var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException("Process.Start retornou null.");

                // Timeout máximo: 4h (cobre FULLs em bancos muito grandes)
                bool concluiu = proc.WaitForExit((int)TimeSpan.FromHours(4).TotalMilliseconds);

                if (!concluiu)
                {
                    proc.Kill(entireProcessTree: true);
                    _logger.LogError("Motor excedeu 4h — processo encerrado forçadamente.");
                    Finalizar(inicio, "Erro", "Timeout", "Motor excedeu 4h — encerrado forçadamente");
                    return;
                }

                int exitCode = proc.ExitCode;
                _logger.LogInformation("Motor concluído (exit={Code}) em {Seg:0}s.",
                    exitCode, (DateTime.Now - inicio).TotalSeconds);

                LerResultadoEFinalizar(inicio);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao executar SqlBackup.exe.");
                Finalizar(inicio, "Erro", "Exceção", ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _rodando, 0);
            }
        }

        // ── Lê ultimo_status.json e salva no SQLite ───────────────────────
        private void LerResultadoEFinalizar(DateTime inicio)
        {
            string status   = "OK";
            string mensagem = "Execução concluída";
            string tipoOp   = "Incremental";

            try
            {
                var pastaBase  = LerPastaBase();
                var statusPath = pastaBase != null
                    ? Path.Combine(pastaBase, "ultimo_status.json")
                    : Path.Combine(_baseDir, "ultimo_status.json");

                if (File.Exists(statusPath))
                {
                    dynamic? s = JsonConvert.DeserializeObject(File.ReadAllText(statusPath));
                    status   = (string?)s?.Estado       ?? status;
                    mensagem = (string?)s?.Mensagem     ?? mensagem;
                    tipoOp   = (string?)s?.TipoOperacao ?? tipoOp;
                }
            }
            catch { /* usa valores padrão se falhar */ }

            Finalizar(inicio, status, tipoOp, mensagem);
        }

        private void Finalizar(DateTime inicio, string status, string tipoOp, string mensagem)
        {
            if (_db == null) return;

            var duracao  = (int)(DateTime.Now - inicio).TotalSeconds;
            var interval = LerIntervalHoras();

            // ── Âncora para alinhamento incremental ────────────────────
            // Se o motor acabou de rodar um FULL, grava o instante real como âncora.
            // Próximas execuções usam esse horário como base dos slots (ex: 14:00, 16:00, 18:00…)
            // em vez do HoraFull configurado — que pode estar errado no primeiro uso
            // ou quando o operador dispara o FULL manualmente fora do horário padrão.
            bool foiFull = tipoOp == "Full" ||
                           tipoOp.StartsWith("Full", StringComparison.OrdinalIgnoreCase);
            if (foiFull)
            {
                _db.SalvarUltimaExecucaoFull(inicio);
                _logger.LogInformation("Âncora de alinhamento atualizada: FULL em {Hora:HH:mm}", inicio);
            }

            // Usa o horário real do último FULL como âncora; fallback para HoraFull do config
            var ultimaFull  = _db.LerUltimaExecucaoFull();
            var ancoraTempo = ultimaFull?.TimeOfDay ?? LerHoraFull();
            var proxima     = ProximoSlotAlinhado(DateTime.Now, ancoraTempo, interval);

            _db.InserirExecucao(inicio, status, tipoOp, mensagem, duracao);
            _db.AtualizarAposExecucao(inicio, proxima, status, mensagem);
            _db.LimparAntigos(diasRetencao: 15);

            _logger.LogInformation(
                "Resultado: {Status} | {Tipo} | Duração: {Seg}s | Próxima: {Prox:dd/MM HH:mm}",
                status, tipoOp, duracao, proxima);
        }

        // ================================================================
        // AUTO-UPDATE — verifica nova versão no monitor (1× por dia)
        // Fluxo: GET /api/versao → compara version.txt → baixa ZIP →
        //        extrai em update\ → copia updater.ps1 → inicia PS1 → para serviço
        // ================================================================
        private async Task VerificarAtualizacao()
        {
            _ultimaVersaoCheck = DateTime.Now;

            var logPath = Path.Combine(_baseDir, "update.log");
            void Log(string msg)
            {
                var linha = $"{DateTime.Now:dd/MM/yyyy HH:mm:ss} [Worker] {msg}";
                _logger.LogInformation("[Update] {Msg}", msg);
                try { File.AppendAllText(logPath, linha + "\n"); } catch { }
            }

            var monitorUrl = _cfg["Backup:MonitorUrl"];
            if (string.IsNullOrWhiteSpace(monitorUrl))
            {
                Log("MonitorUrl não configurado — verificação ignorada.");
                return;
            }

            var versionPath  = Path.Combine(_baseDir, "version.txt");
            var localVersion = File.Exists(versionPath)
                ? File.ReadAllText(versionPath).Trim()
                : "";

            Log($"Verificando atualização... versão local: {(string.IsNullOrEmpty(localVersion) ? "(sem version.txt)" : localVersion)}");

            try
            {
                var resp = await _httpUpdate.GetAsync($"{monitorUrl.TrimEnd('/')}/api/versao");
                if (!resp.IsSuccessStatusCode)
                {
                    Log($"Falha ao consultar /api/versao: HTTP {(int)resp.StatusCode}");
                    return;
                }

                var json = await resp.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root          = doc.RootElement;
                var remoteVersion = root.TryGetProperty("versao", out var vp) ? vp.GetString() ?? "" : "";
                var downloadUrl   = root.TryGetProperty("url",    out var up) ? up.GetString() ?? "" : "";

                Log($"Resposta monitor: versao={remoteVersion} url={downloadUrl}");

                if (string.IsNullOrWhiteSpace(remoteVersion) || string.IsNullOrWhiteSpace(downloadUrl))
                {
                    Log("VERSAO_ATUAL ou UPDATE_URL não configurados no monitor — nenhuma ação.");
                    return;
                }
                // Só atualiza se a versão remota for MAIOR que a local.
                // Evita downgrade acidental caso o servidor esteja desatualizado.
                if (Version.TryParse(remoteVersion, out var vRemota) &&
                    Version.TryParse(localVersion,  out var vLocal)  &&
                    vRemota <= vLocal)
                {
                    Log($"Versão já atualizada ({localVersion}) — nenhuma ação.");
                    return;
                }

                Log($"Nova versão disponível: {localVersion} → {remoteVersion}. Baixando...");

                var zipPath   = Path.Combine(_baseDir, "update.zip");
                var updateDir = Path.Combine(_baseDir, "update");

                using var dl = await _httpUpdate.GetAsync(downloadUrl);
                if (!dl.IsSuccessStatusCode)
                {
                    Log($"Download falhou: HTTP {(int)dl.StatusCode}");
                    return;
                }

                await using (var fs = File.Create(zipPath))
                    await dl.Content.CopyToAsync(fs);
                Log($"Download concluído: {new FileInfo(zipPath).Length / 1_048_576} MB");

                if (Directory.Exists(updateDir)) Directory.Delete(updateDir, true);
                System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, updateDir, overwriteFiles: true);
                File.Delete(zipPath);
                Log("Extração concluída.");

                // Proteção: o pacote do SqlBackup TEM que conter o próprio Worker. Se as URLs do monitor estiverem
                // trocadas (ex.: UPDATE_URL apontando para o ZIP do Coletor), aborta sem mexer na instalação.
                if (!File.Exists(Path.Combine(updateDir, "SqlBackupWorker.exe")))
                {
                    Log("Pacote inválido (SqlBackupWorker.exe ausente no ZIP) — verifique UPDATE_URL no monitor. Atualização cancelada.");
                    try { Directory.Delete(updateDir, true); } catch { }
                    return;
                }

                var updaterSrc = Path.Combine(updateDir, "updater.ps1");
                var updaterDst = Path.Combine(_baseDir,  "updater.ps1");
                if (File.Exists(updaterSrc))
                    File.Copy(updaterSrc, updaterDst, overwrite: true);

                Log($"Iniciando updater.ps1 para v{remoteVersion}...");
                Process.Start(new ProcessStartInfo("powershell.exe")
                {
                    Arguments        = $"-ExecutionPolicy Bypass -NonInteractive -File \"{updaterDst}\"",
                    UseShellExecute  = false,
                    CreateNoWindow   = true,
                    WorkingDirectory = _baseDir
                });

                // Aguarda 2s para o updater iniciar e então força saída imediata
                // Isso libera o handle do SqlBackupWorker.exe para o updater copiar o novo exe
                await Task.Delay(2000);
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                Log($"Erro: {ex.Message}");
            }
        }

        // ================================================================
        // HELPERS DE CONFIGURAÇÃO (lê appsettings.json diretamente)
        // ================================================================
        private string? LerPastaBase()
        {
            try
            {
                return _cfg["Backup:PastaBase"];
            }
            catch { return null; }
        }

        private int LerIntervalHoras()
        {
            try
            {
                return int.TryParse(_cfg["Backup:IntervalHoras"], out var h) && h > 0 ? h : 2;
            }
            catch { return 2; }
        }

        private TimeSpan LerHoraFull()
        {
            try
            {
                string horaStr = _cfg["Backup:HoraFull"] ?? "01:00";
                return TimeSpan.TryParse(horaStr, out var ts) ? ts : TimeSpan.Zero;
            }
            catch { return TimeSpan.Zero; }
        }

        // ================================================================
        // MEDIÇÃO DE CARGA DO SQL SERVER
        // Executa a cada tick (60s) em background, falha silenciosamente.
        // Grava conexões e CPU no SQLite para histórico de atividade.
        // ================================================================
        private void MedirCargaSqlServer()
        {
            if (_db == null) return;
            Task.Run(() =>
            {
                try
                {
                    var connStr = MontarConnectionStringSql();
                    if (string.IsNullOrEmpty(connStr)) return;

                    using var conn = new Microsoft.Data.SqlClient.SqlConnection(connStr);
                    conn.Open();

                    int conexoes;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandTimeout = 5;
                        cmd.CommandText    = "SELECT COUNT(*) FROM sys.dm_exec_sessions " +
                                            "WHERE is_user_process = 1 AND session_id <> @@SPID";
                        conexoes = Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
                    }

                    int cpu = 0;
                    try
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandTimeout = 5;
                        cmd.CommandText    = @"
                            SELECT TOP 1 record.value(
                                '(./Record/SchedulerMonitorEvent/SystemHealth/ProcessUtilization)[1]','int')
                            FROM (SELECT TOP 1 CONVERT(XML, record) AS record
                                  FROM sys.dm_os_ring_buffers
                                  WHERE ring_buffer_type = N'RING_BUFFER_SCHEDULER_MONITOR'
                                    AND record LIKE '%<SystemHealth>%'
                                  ORDER BY timestamp DESC) AS t";
                        var r = cmd.ExecuteScalar();
                        cpu = r == null || r == DBNull.Value ? 0 : Convert.ToInt32(r);
                    }
                    catch { /* query de CPU não disponível em algumas edições */ }

                    _db.GravarMedicao(conexoes, cpu);
                }
                catch { /* SQL offline ou credenciais inválidas — falha silenciosa */ }
            });
        }

        private string MontarConnectionStringSql()
        {
            try
            {
                var instance = _cfg["Backup:Instance"];
                var porta    = _cfg["Backup:Porta"] ?? "1433";
                var usuario  = _cfg["Backup:Usuario"];
                var senha    = _cfg["Backup:Senha"];
                var dbName   = _cfg["Backup:DbName"] ?? "master";

                if (string.IsNullOrWhiteSpace(instance) ||
                    string.IsNullOrWhiteSpace(usuario)  ||
                    string.IsNullOrWhiteSpace(senha)) return "";

                var servidor = porta == "1433" ? instance : $"{instance},{porta}";
                return $"Server={servidor};Database={dbName};" +
                       $"User Id={usuario};Password={senha};" +
                       $"TrustServerCertificate=True;Connection Timeout=5;";
            }
            catch { return ""; }
        }

        /// <summary>
        /// Calcula o próximo slot incremental alinhado ao HoraFull.
        /// Slots = HoraFull + N × intervalHoras (ex: 02:00, 04:00, 06:00…)
        /// Se agora=09:48 com HoraFull=02:00, interval=2h → retorna 10:00.
        /// </summary>
        private static DateTime ProximoSlotAlinhado(DateTime agora, TimeSpan horaFull, int intervalHoras)
        {
            if (intervalHoras <= 0) intervalHoras = 2;
            // Âncora = último disparo esperado do FULL (horaFull no passado mais recente)
            var ancora = agora.Date.Add(horaFull);
            if (ancora > agora) ancora = ancora.AddDays(-1);
            // Quantos intervalos completos já passaram desde a âncora?
            int n = (int)Math.Floor((agora - ancora).TotalHours / intervalHoras);
            // Próximo slot
            var proximo = ancora.AddHours((n + 1) * intervalHoras);
            // Segurança: nunca retornar um instante no passado
            if (proximo <= agora) proximo = agora.AddMinutes(1);
            return proximo;
        }
    }
}
