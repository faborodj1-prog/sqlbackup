using Microsoft.Data.Sqlite;

namespace SqlBackupTray.Db
{
    internal class ExecucaoRecord
    {
        public int      Id         { get; set; }
        public DateTime DataHora   { get; set; }
        public string   Status     { get; set; } = "";
        public string   TipoOp     { get; set; } = "";
        public string   Mensagem   { get; set; } = "";
        public int      DuracaoSeg { get; set; }
    }

    internal class BackupDb
    {
        private readonly string _dbPath;

        public BackupDb(string pastaBase)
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
            // WAL: leitura (Tray) não bloqueia escrita (motor em background)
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

        // ── Estado do orquestrador (linha única) ─────────────────────────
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

            bool     rodando  = r.GetInt32(0) == 1;
            DateTime? proxima = r.IsDBNull(1) ? null : DateTime.Parse(r.GetString(1));
            DateTime? ultima  = r.IsDBNull(2) ? null : DateTime.Parse(r.GetString(2));
            string   status   = r.IsDBNull(3) ? "Aguardando" : r.GetString(3);
            string   mensagem = r.IsDBNull(4) ? "" : r.GetString(4);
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

        public void AtualizarAposExecucao(DateTime ultima, DateTime proxima, string status, string mensagem)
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

        public List<ExecucaoRecord> UltimasExecucoes(int quantidade = 15)
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, DataHora, Status, TipoOp, Mensagem, DuracaoSeg
                FROM Execucoes
                ORDER BY DataHora DESC
                LIMIT @q";
            cmd.Parameters.AddWithValue("@q", quantidade);
            using var r   = cmd.ExecuteReader();
            var lista = new List<ExecucaoRecord>();
            while (r.Read())
            {
                lista.Add(new ExecucaoRecord
                {
                    Id         = r.GetInt32(0),
                    DataHora   = DateTime.Parse(r.GetString(1)),
                    Status     = r.IsDBNull(2) ? "" : r.GetString(2),
                    TipoOp     = r.IsDBNull(3) ? "" : r.GetString(3),
                    Mensagem   = r.IsDBNull(4) ? "" : r.GetString(4),
                    DuracaoSeg = r.IsDBNull(5) ? 0  : r.GetInt32(5),
                });
            }
            return lista;
        }

        // ── Âncora de alinhamento — horário real do último FULL ──────────
        public void SalvarUltimaExecucaoFull(DateTime dt)
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = "UPDATE OrchestratorState SET UltimaExecucaoFull=@dt WHERE Id=1";
            cmd.Parameters.AddWithValue("@dt", dt.ToString("s"));
            cmd.ExecuteNonQuery();
        }

        public DateTime? LerUltimaExecucaoFull()
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = "SELECT UltimaExecucaoFull FROM OrchestratorState WHERE Id=1";
            var val = cmd.ExecuteScalar();
            if (val == null || val == DBNull.Value) return null;
            return DateTime.TryParse(val.ToString(), out var dt) ? dt : null;
        }

        // ── Limpeza automática (15 dias) ─────────────────────────────────
        public int LimparAntigos(int diasRetencao = 15)
        {
            using var conn = Abrir();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = $"DELETE FROM Execucoes WHERE DataHora < datetime('now', '-{diasRetencao} days')";
            return cmd.ExecuteNonQuery();
        }
    }
}
