using Newtonsoft.Json;
using SqlBackupTray.Db;
using System.Diagnostics;

namespace SqlBackupTray.Orquestrador
{
    /// <summary>
    /// Orquestrador interno do Tray.
    /// Substitui o Windows Task Scheduler: dispara SqlBackup.exe no intervalo
    /// correto, mantém estado no SQLite e bloqueia execuções simultâneas.
    /// </summary>
    internal class BackupOrquestrador : IDisposable
    {
        // ── Timer de 60 segundos (roda na thread da UI) ──────────────────
        private readonly System.Windows.Forms.Timer _timer;
        private BackupDb? _db;

        // ── Caminhos ─────────────────────────────────────────────────────
        private string _appsettingsPath = "";
        private string _motorPath       = "";

        // ── Controle de execução concorrente ─────────────────────────────
        // 0 = livre, 1 = motor em execução. Interlocked garante atomicidade
        // entre a thread da UI (Tick) e a thread do Task.Run (ExecutarMotor).
        private int _rodando = 0;

        public BackupOrquestrador()
        {
            _timer = new System.Windows.Forms.Timer { Interval = 60_000 };
            _timer.Tick += (_, _) => Tick();
        }

        // ================================================================
        // INICIALIZAÇÃO
        // ================================================================
        public void Inicializar(string baseDir)
        {
            _appsettingsPath = Path.Combine(baseDir, "appsettings.json");
            _motorPath       = Path.Combine(baseDir, "SqlBackup.exe");

            var pastaBase = LerPastaBase() ?? baseDir;
            _db = new BackupDb(pastaBase);

            // Se o motor travou na última sessão (crash do Tray), libera o lock
            var nomeMotor = Path.GetFileNameWithoutExtension(_motorPath);
            bool motorVivo = Process.GetProcessesByName(nomeMotor).Length > 0;
            if (!motorVivo)
                _db.MarcarRodando(false);

            // Se não há próxima execução registrada, agenda para 2 min após start
            var (_, proxima, _, _, _) = _db.LerEstado();
            if (proxima == null)
                _db.DefinirProximaExecucao(DateTime.Now.AddMinutes(2));

            _timer.Start();
        }

        // ================================================================
        // TICK — executa a cada 60 segundos na thread da UI
        // ================================================================
        private void Tick()
        {
            if (_db == null) return;

            // Previne double-spawn via Interlocked (thread-safe)
            if (Interlocked.CompareExchange(ref _rodando, 0, 0) == 1) return;

            try
            {
                var (estaRodando, proxima, _, _, _) = _db.LerEstado();
                if (estaRodando)  return; // SQLite confirma motor em execução
                if (proxima == null || DateTime.Now < proxima) return; // ainda não é hora
                if (!File.Exists(_motorPath)) return; // SqlBackup.exe não encontrado

                // Marca como rodando atomicamente
                if (Interlocked.CompareExchange(ref _rodando, 1, 0) != 0) return;
                _db.MarcarRodando(true);

                Task.Run(() => ExecutarMotor());
            }
            catch { /* não interrompe o timer por erro inesperado */ }
        }

        // ================================================================
        // EXECUÇÃO DO MOTOR (thread do Task.Run)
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
                    WorkingDirectory = Path.GetDirectoryName(_motorPath)!,
                };

                using var proc = Process.Start(psi)!;
                // Timeout máximo: 4h (cobre FULLs em bancos muito grandes)
                bool concluiu = proc.WaitForExit((int)TimeSpan.FromHours(4).TotalMilliseconds);

                if (!concluiu)
                {
                    proc.Kill(entireProcessTree: true);
                    FinalizarExecucao(inicio, "Erro", "Timeout",
                        "Motor excedeu 4h — processo encerrado forçadamente");
                    return;
                }

                // Lê resultado do ultimo_status.json
                LerEAtualizar(inicio);
            }
            catch (Exception ex)
            {
                FinalizarExecucao(inicio, "Erro", "Exceção", ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _rodando, 0);
            }
        }

        private void LerEAtualizar(DateTime inicio)
        {
            string status   = "OK";
            string mensagem = "Execução concluída";
            string tipoOp   = "Incremental";

            try
            {
                var pastaBase  = LerPastaBase();
                var statusPath = pastaBase != null
                    ? Path.Combine(pastaBase, "ultimo_status.json")
                    : Path.Combine(Path.GetDirectoryName(_motorPath)!, "ultimo_status.json");

                if (File.Exists(statusPath))
                {
                    dynamic? s = JsonConvert.DeserializeObject(File.ReadAllText(statusPath));
                    status   = (string?)s?.Estado        ?? status;
                    mensagem = (string?)s?.Mensagem      ?? mensagem;
                    tipoOp   = (string?)s?.TipoOperacao  ?? tipoOp;
                }
            }
            catch { /* usa valores padrão */ }

            FinalizarExecucao(inicio, status, tipoOp, mensagem);
        }

        private void FinalizarExecucao(DateTime inicio, string status, string tipoOp, string mensagem)
        {
            if (_db == null) return;

            var duracao  = (int)(DateTime.Now - inicio).TotalSeconds;
            var interval = LerIntervalHoras();

            // ── Âncora de alinhamento incremental ────────────────────
            // Se o motor completou um FULL, grava o instante real como âncora.
            bool foiFull = tipoOp == "Full" ||
                           tipoOp.StartsWith("Full", StringComparison.OrdinalIgnoreCase);
            if (foiFull)
                _db.SalvarUltimaExecucaoFull(inicio);

            // Usa o horário real do último FULL; fallback para HoraFull do config
            var ultimaFull  = _db.LerUltimaExecucaoFull();
            var ancoraTempo = ultimaFull?.TimeOfDay ?? LerHoraFull();
            var proxima     = ScheduleCalculator.ProximoSlotAlinhado(DateTime.Now, ancoraTempo, interval);

            _db.InserirExecucao(inicio, status, tipoOp, mensagem, duracao);
            _db.AtualizarAposExecucao(inicio, proxima, status, mensagem);
            _db.LimparAntigos(diasRetencao: 15);
        }

        // ================================================================
        // EXECUÇÃO MANUAL (chamado pelo menu "Executar Agora")
        // ================================================================
        public bool ExecutarAgora()
        {
            if (_db == null || !File.Exists(_motorPath)) return false;
            if (Interlocked.CompareExchange(ref _rodando, 1, 0) != 0) return false; // já rodando

            _db.MarcarRodando(true);
            Task.Run(() => ExecutarMotor());
            return true;
        }

        // ================================================================
        // LEITURA DE ESTADO (chamado pelo Tray para exibir menu)
        // ================================================================
        public (bool estaRodando, DateTime? proxima, DateTime? ultima, string status, string mensagem)
            LerEstado() => _db?.LerEstado() ?? (false, null, null, "Aguardando", "");

        public List<ExecucaoRecord> UltimasExecucoes(int n = 15)
            => _db?.UltimasExecucoes(n) ?? new();

        public ProximosHorarios? LerAgenda()
        {
            var (_, _, ultima, _, _) = _db?.LerEstado() ?? (false, null, null, "", "");
            var ultimaFull = _db?.LerUltimaExecucaoFull();
            return ScheduleCalculator.Calcular(_appsettingsPath, ultima, LerIntervalHoras(), ultimaFull);
        }

        // ================================================================
        // HELPERS DE CONFIGURAÇÃO
        // ================================================================
        private int LerIntervalHoras()
        {
            try
            {
                if (!File.Exists(_appsettingsPath)) return 3;
                dynamic? cfg = JsonConvert.DeserializeObject(File.ReadAllText(_appsettingsPath));
                return (int?)cfg?.Backup?.IntervalHoras ?? 3;
            }
            catch { return 3; }
        }

        private TimeSpan LerHoraFull()
        {
            try
            {
                if (!File.Exists(_appsettingsPath)) return TimeSpan.Zero;
                dynamic? cfg = JsonConvert.DeserializeObject(File.ReadAllText(_appsettingsPath));
                string horaStr = (string?)cfg?.Backup?.HoraFull ?? "01:00";
                return TimeSpan.TryParse(horaStr, out var ts) ? ts : TimeSpan.Zero;
            }
            catch { return TimeSpan.Zero; }
        }

        private string? LerPastaBase()
        {
            try
            {
                if (!File.Exists(_appsettingsPath)) return null;
                dynamic? cfg = JsonConvert.DeserializeObject(File.ReadAllText(_appsettingsPath));
                return (string?)cfg?.Backup?.PastaBase;
            }
            catch { return null; }
        }

        public void Dispose()
        {
            _timer.Stop();
            _timer.Dispose();
        }
    }
}
