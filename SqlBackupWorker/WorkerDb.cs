using Microsoft.Data.Sqlite;
using System.Globalization;

namespace SqlBackupWorker
{
    // ── Registro de histórico ─────────────────────────────────────────────
    internal record ExecucaoRecord(
        int      Id,
        DateTime DataHora,
        string   Status,
        string   TipoOp,
        string   Mensagem,
        int      DuracaoSeg);

    /// <summary>
    /// Camada SQLite do serviço.
    /// Schema idêntico ao BackupDb do SqlBackupTray — mesmo arquivo de banco,
    /// facilitando migração entre modos (Tray ↔ Serviço).
    /// </summary>
    internal sealed class WorkerDb
    {
        private readonly string _dbPath;

        public WorkerDb(string pastaBase)
        {
            Directory.CreateDirectory(pastaBase);
            _dbPath = Path.Combine(pastaBase, "sqlbackup_controle.db");
            Inicializar();
        }

        // ── Conexão ──────────────────────────────────────────────────────
        private SqliteConnection Abrir()
        {
            var conn = new SqliteConnection($"Data Source={_dbPath}");
            conn.Open();
            using var wal = conn.CreateCommand();
            wal.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            wal.ExecuteNonQuery();
            return conn;
        }

        // ── Schema ───────────────────────────────────────────────────────
        private void Inicializar()
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            // OrchestratorState tem sempre 1 linha (Id=1).
            // UltimaExecucaoFull: horário real em que o último FULL concluiu —
            // usado como âncora para calcular os slots incrementais.
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS OrchestratorState (
                    Id                 INTEGER PRIMARY KEY CHECK (Id = 1),
                    ProximaExecucao    TEXT,
                    UltimaExecucao     TEXT,
                    UltimoStatus       TEXT DEFAULT 'Aguardando',
                    UltimaMensagem     TEXT,
                    EstaRodando        INTEGER DEFAULT 0,
                    UltimaExecucaoFull TEXT
                );

                INSERT OR IGNORE INTO OrchestratorState (Id, EstaRodando, UltimoStatus)
                VALUES (1, 0, 'Aguardando');

                CREATE TABLE IF NOT EXISTS Execucoes (
                    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    DataHora    TEXT NOT NULL,
                    Status      TEXT NOT NULL,
                    TipoOp      TEXT DEFAULT '',
                    Mensagem    TEXT DEFAULT '',
                    DuracaoSeg  INTEGER DEFAULT 0
                );

                CREATE INDEX IF NOT EXISTS idx_exec_data ON Execucoes (DataHora DESC);

                CREATE TABLE IF NOT EXISTS MedicoesAtividade (
                    Id         INTEGER PRIMARY KEY AUTOINCREMENT,
                    DataHora   TEXT NOT NULL,
                    DiaSemana  TEXT NOT NULL,
                    Hora       INTEGER NOT NULL,
                    Conexoes   INTEGER DEFAULT 0,
                    CpuPercent INTEGER DEFAULT 0
                );
                CREATE INDEX IF NOT EXISTS idx_med_dia_hora ON MedicoesAtividade (DiaSemana, Hora);
            ";
            cmd.ExecuteNonQuery();

            // Migration segura: banco existente sem a coluna recebe o ALTER silencioso
            try
            {
                using var mig = conn.CreateCommand();
                mig.CommandText = "ALTER TABLE OrchestratorState ADD COLUMN UltimaExecucaoFull TEXT";
                mig.ExecuteNonQuery();
            }
            catch { /* coluna já existe — ignorar */ }
        }

        // ── Estado do orquestrador ────────────────────────────────────────
        public (bool estaRodando, DateTime? proxima, DateTime? ultima, string status, string mensagem)
            LerEstado()
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT EstaRodando, ProximaExecucao, UltimaExecucao,
                       UltimoStatus, UltimaMensagem
                FROM OrchestratorState WHERE Id = 1";
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return (false, null, null, "Aguardando", "");

            bool      rodando  = r.GetInt32(0) == 1;
            DateTime? proxima  = r.IsDBNull(1) ? null : DateTime.Parse(r.GetString(1));
            DateTime? ultima   = r.IsDBNull(2) ? null : DateTime.Parse(r.GetString(2));
            string    status   = r.IsDBNull(3) ? "Aguardando" : r.GetString(3);
            string    mensagem = r.IsDBNull(4) ? "" : r.GetString(4);
            return (rodando, proxima, ultima, status, mensagem);
        }

        public void MarcarRodando(bool rodando)
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = "UPDATE OrchestratorState SET EstaRodando=@r WHERE Id=1";
            cmd.Parameters.AddWithValue("@r", rodando ? 1 : 0);
            cmd.ExecuteNonQuery();
        }

        public void DefinirProximaExecucao(DateTime proxima)
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = "UPDATE OrchestratorState SET ProximaExecucao=@p WHERE Id=1";
            cmd.Parameters.AddWithValue("@p", proxima.ToString("s"));
            cmd.ExecuteNonQuery();
        }

        public void AtualizarAposExecucao(DateTime ultima, DateTime proxima,
                                          string status, string mensagem)
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = @"
                UPDATE OrchestratorState SET
                    UltimaExecucao  = @ult,
                    ProximaExecucao = @prox,
                    UltimoStatus    = @st,
                    UltimaMensagem  = @msg,
                    EstaRodando     = 0
                WHERE Id = 1";
            cmd.Parameters.AddWithValue("@ult",  ultima.ToString("s"));
            cmd.Parameters.AddWithValue("@prox", proxima.ToString("s"));
            cmd.Parameters.AddWithValue("@st",   status);
            cmd.Parameters.AddWithValue("@msg",  mensagem);
            cmd.ExecuteNonQuery();
        }

        // ── Histórico de execuções ────────────────────────────────────────
        public void InserirExecucao(DateTime dataHora, string status, string tipoOp,
                                    string mensagem, int duracaoSeg)
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO Execucoes (DataHora, Status, TipoOp, Mensagem, DuracaoSeg)
                VALUES (@dt, @st, @tipo, @msg, @dur)";
            cmd.Parameters.AddWithValue("@dt",   dataHora.ToString("s"));
            cmd.Parameters.AddWithValue("@st",   status);
            cmd.Parameters.AddWithValue("@tipo", tipoOp);
            cmd.Parameters.AddWithValue("@msg",  mensagem);
            cmd.Parameters.AddWithValue("@dur",  duracaoSeg);
            cmd.ExecuteNonQuery();
        }

        // ── Âncora de alinhamento — horário real do último FULL ──────────
        /// <summary>
        /// Persiste o instante em que o FULL concluiu.
        /// Usado como âncora para calcular os próximos slots incrementais.
        /// </summary>
        public void SalvarUltimaExecucaoFull(DateTime dt)
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = "UPDATE OrchestratorState SET UltimaExecucaoFull=@dt WHERE Id=1";
            cmd.Parameters.AddWithValue("@dt", dt.ToString("s"));
            cmd.ExecuteNonQuery();
        }

        /// <summary>
        /// Retorna o instante do último FULL concluído, ou null se nunca houve.
        /// </summary>
        public DateTime? LerUltimaExecucaoFull()
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = "SELECT UltimaExecucaoFull FROM OrchestratorState WHERE Id=1";
            var val = cmd.ExecuteScalar();
            if (val == null || val == DBNull.Value) return null;
            return DateTime.TryParse(val.ToString(), out var dt) ? dt : null;
        }

        public void LimparAntigos(int diasRetencao = 15)
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = $@"
                DELETE FROM Execucoes         WHERE DataHora < datetime('now', '-{diasRetencao} days');
                DELETE FROM MedicoesAtividade WHERE DataHora < datetime('now', '-30 days');";
            cmd.ExecuteNonQuery();
        }

        // ── Medições de atividade do servidor ────────────────────────────
        public void GravarMedicao(int conexoes, int cpuPercent)
        {
            try
            {
                var agora     = DateTime.Now;
                var diaSemana = CultureInfo.GetCultureInfo("pt-BR")
                                           .DateTimeFormat.GetDayName(agora.DayOfWeek);
                diaSemana = char.ToUpper(diaSemana[0]) + diaSemana[1..];

                using var conn = Abrir();
                using var cmd  = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO MedicoesAtividade (DataHora, DiaSemana, Hora, Conexoes, CpuPercent)
                    VALUES (@dt, @dia, @hora, @con, @cpu)";
                cmd.Parameters.AddWithValue("@dt",   agora.ToString("s"));
                cmd.Parameters.AddWithValue("@dia",  diaSemana);
                cmd.Parameters.AddWithValue("@hora", agora.Hour);
                cmd.Parameters.AddWithValue("@con",  conexoes);
                cmd.Parameters.AddWithValue("@cpu",  cpuPercent);
                cmd.ExecuteNonQuery();
            }
            catch { }
        }
    }
}
