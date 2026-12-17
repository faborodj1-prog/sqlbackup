using Microsoft.Data.Sqlite;

namespace SqlXmlColetor;

internal record XmlRecord(
    string  Chave,
    string  ClienteCNPJ,
    string  ClienteNome,
    string  Tipo,
    string  Status,
    int?    Numero,
    string? DataEmissao,
    string? XmlAutorizado,
    string? XmlCancelamento,
    string  ColetadoEm,
    string  AtualizadoEm);

internal record ClienteRecord(
    string  CNPJ,
    string  Nome,
    int     QtdXmls,
    string? UltimaColeta);

internal record ConfigRecord(
    string MonitorUrl,
    string AdminPassword,
    int    IntervalMinutos,
    string DataInicio,
    string DataFim,
    int    RetencaoDias,
    bool   IniciarComWindows,
    string PastaDestino = "");

internal record ClienteConfigRecord(
    string CNPJ,
    string DataInicio,
    string DataFim,
    int    RetencaoDias,
    int    IntervalMinutos);

internal sealed class ColetorDb
{
    private readonly string _path;

    private static readonly string _appDataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SqlXmlColetor");

    private static readonly string _ponteiroArq = Path.Combine(_appDataDir, "dbpath.txt");

    public static string ResolverCaminhoDB()
    {
        Directory.CreateDirectory(_appDataDir);
        if (File.Exists(_ponteiroArq))
        {
            var p = File.ReadAllText(_ponteiroArq).Trim();
            if (!string.IsNullOrEmpty(p))
            {
                var dir = Path.GetDirectoryName(p);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    return p;
            }
        }
        return Path.Combine(_appDataDir, "xmlcoletor.db");
    }

    public ColetorDb()
    {
        _path = ResolverCaminhoDB();
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        Inicializar();
    }

    public string DbPath => _path;

    private SqliteConnection Abrir()
    {
        var conn = new SqliteConnection($"Data Source={_path}");
        conn.Open();
        using var wal = conn.CreateCommand();
        wal.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
        wal.ExecuteNonQuery();
        return conn;
    }

    private void Inicializar()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS Config (
                Id              INTEGER PRIMARY KEY DEFAULT 1,
                MonitorUrl      TEXT NOT NULL DEFAULT 'https://sqlbackup-monitor.onrender.com',
                AdminPassword   TEXT NOT NULL DEFAULT '',
                IntervalMinutos INTEGER NOT NULL DEFAULT 30,
                DataInicio      TEXT NOT NULL DEFAULT '',
                DataFim         TEXT NOT NULL DEFAULT '',
                RetencaoDias    INTEGER NOT NULL DEFAULT 15,
                IniciarComWindows INTEGER NOT NULL DEFAULT 0,
                PastaDestino    TEXT NOT NULL DEFAULT ''
            );
            INSERT INTO Config (Id) VALUES (1) ON CONFLICT DO NOTHING;

            CREATE TABLE IF NOT EXISTS Clientes (
                CNPJ         TEXT PRIMARY KEY,
                Nome         TEXT NOT NULL DEFAULT '',
                QtdXmls      INTEGER NOT NULL DEFAULT 0,
                UltimaColeta TEXT
            );

            CREATE TABLE IF NOT EXISTS Xmls (
                Chave           TEXT PRIMARY KEY,
                ClienteCNPJ     TEXT NOT NULL DEFAULT '',
                ClienteNome     TEXT NOT NULL DEFAULT '',
                Tipo            TEXT NOT NULL DEFAULT 'NFC-e',
                Status          TEXT NOT NULL DEFAULT 'Autorizado',
                Numero          INTEGER,
                DataEmissao     TEXT,
                XmlAutorizado   TEXT,
                XmlCancelamento TEXT,
                ColetadoEm      TEXT NOT NULL,
                AtualizadoEm    TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS ClienteConfig (
                CNPJ            TEXT PRIMARY KEY,
                DataInicio      TEXT NOT NULL DEFAULT '',
                DataFim         TEXT NOT NULL DEFAULT '',
                RetencaoDias    INTEGER NOT NULL DEFAULT 15,
                IntervalMinutos INTEGER NOT NULL DEFAULT 30
            );

            CREATE INDEX IF NOT EXISTS idx_xmls_cnpj ON Xmls(ClienteCNPJ);
            CREATE INDEX IF NOT EXISTS idx_xmls_data ON Xmls(DataEmissao DESC);
            CREATE INDEX IF NOT EXISTS idx_xmls_tipo ON Xmls(Tipo);
        ";
        cmd.ExecuteNonQuery();

        // Migrations para bancos criados em versões anteriores
        foreach (var migration in new[]
        {
            "ALTER TABLE Config ADD COLUMN DataFim TEXT NOT NULL DEFAULT ''",
            "ALTER TABLE Config ADD COLUMN PastaDestino TEXT NOT NULL DEFAULT ''",
            "ALTER TABLE ClienteConfig ADD COLUMN IntervalMinutos INTEGER NOT NULL DEFAULT 30",
        })
        {
            try { using var m = conn.CreateCommand(); m.CommandText = migration; m.ExecuteNonQuery(); }
            catch { /* coluna já existe */ }
        }
    }

    // ── Migração do banco para nova pasta ─────────────────────────────────────
    public bool MigrarDB(string novaPasta)
    {
        if (string.IsNullOrWhiteSpace(novaPasta)) return false;
        var novoPath = Path.Combine(novaPasta, "xmlcoletor.db");
        if (string.Equals(novoPath, _path, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            Directory.CreateDirectory(novaPasta);
            if (!File.Exists(novoPath))
            {
                // VACUUM INTO cria uma cópia limpa e consistente do banco
                using var conn = Abrir();
                using var cmd  = conn.CreateCommand();
                cmd.CommandText = $"VACUUM INTO '{novoPath.Replace("'", "''")}'";
                cmd.ExecuteNonQuery();
            }
            File.WriteAllText(_ponteiroArq, novoPath);
            return true;
        }
        catch { return false; }
    }

    // ── Config ────────────────────────────────────────────────────────────────
    public ConfigRecord LerConfig()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT MonitorUrl, AdminPassword, IntervalMinutos,
                   DataInicio, DataFim, RetencaoDias, IniciarComWindows, PastaDestino
            FROM Config WHERE Id = 1";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new ConfigRecord("https://sqlbackup-monitor.onrender.com", "", 30, "", "", 15, false, "");
        return new ConfigRecord(
            r.IsDBNull(0) ? "https://sqlbackup-monitor.onrender.com" : r.GetString(0),
            r.IsDBNull(1) ? "" : r.GetString(1),
            r.GetInt32(2),
            r.IsDBNull(3) ? "" : r.GetString(3),
            r.IsDBNull(4) ? "" : r.GetString(4),
            r.GetInt32(5),
            r.GetInt32(6) == 1,
            r.IsDBNull(7) ? "" : r.GetString(7));
    }

    public void SalvarConfig(ConfigRecord c)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE Config SET
                MonitorUrl        = @url,
                AdminPassword     = @adminPw,
                IntervalMinutos   = @interval,
                DataInicio        = @dataIni,
                DataFim           = @dataFim,
                RetencaoDias      = @retencao,
                IniciarComWindows = @startup,
                PastaDestino      = @pasta
            WHERE Id = 1";
        cmd.Parameters.AddWithValue("@url",      c.MonitorUrl);
        cmd.Parameters.AddWithValue("@adminPw",  c.AdminPassword);
        cmd.Parameters.AddWithValue("@interval", c.IntervalMinutos);
        cmd.Parameters.AddWithValue("@dataIni",  c.DataInicio);
        cmd.Parameters.AddWithValue("@dataFim",  c.DataFim);
        cmd.Parameters.AddWithValue("@retencao", c.RetencaoDias);
        cmd.Parameters.AddWithValue("@startup",  c.IniciarComWindows ? 1 : 0);
        cmd.Parameters.AddWithValue("@pasta",    c.PastaDestino);
        cmd.ExecuteNonQuery();
    }

    // ── ClienteConfig ─────────────────────────────────────────────────────────
    public ClienteConfigRecord? LerClienteConfig(string cnpj)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT DataInicio, DataFim, RetencaoDias, IntervalMinutos FROM ClienteConfig WHERE CNPJ = @c";
        cmd.Parameters.AddWithValue("@c", cnpj);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new ClienteConfigRecord(
            cnpj,
            r.IsDBNull(0) ? "" : r.GetString(0),
            r.IsDBNull(1) ? "" : r.GetString(1),
            r.GetInt32(2),
            r.GetInt32(3));
    }

    public void SalvarClienteConfig(ClienteConfigRecord cfg)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO ClienteConfig (CNPJ, DataInicio, DataFim, RetencaoDias, IntervalMinutos)
            VALUES (@c, @ini, @fim, @ret, @interval)
            ON CONFLICT(CNPJ) DO UPDATE SET
                DataInicio      = EXCLUDED.DataInicio,
                DataFim         = EXCLUDED.DataFim,
                RetencaoDias    = EXCLUDED.RetencaoDias,
                IntervalMinutos = EXCLUDED.IntervalMinutos";
        cmd.Parameters.AddWithValue("@c",        cfg.CNPJ);
        cmd.Parameters.AddWithValue("@ini",      cfg.DataInicio);
        cmd.Parameters.AddWithValue("@fim",      cfg.DataFim);
        cmd.Parameters.AddWithValue("@ret",      cfg.RetencaoDias);
        cmd.Parameters.AddWithValue("@interval", cfg.IntervalMinutos);
        cmd.ExecuteNonQuery();
    }

    public void ExcluirClienteConfig(string cnpj)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ClienteConfig WHERE CNPJ = @c";
        cmd.Parameters.AddWithValue("@c", cnpj);
        cmd.ExecuteNonQuery();
    }

    // ── Xmls ──────────────────────────────────────────────────────────────────
    public void UpsertXml(XmlRecord x)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO Xmls (
                Chave, ClienteCNPJ, ClienteNome, Tipo, Status,
                Numero, DataEmissao, XmlAutorizado, XmlCancelamento,
                ColetadoEm, AtualizadoEm)
            VALUES (
                @chave, @cnpj, @nome, @tipo, @status,
                @numero, @data, @xmlAut, @xmlCanc,
                @coletado, @atualizado)
            ON CONFLICT(Chave) DO UPDATE SET
                Status          = EXCLUDED.Status,
                XmlAutorizado   = EXCLUDED.XmlAutorizado,
                XmlCancelamento = EXCLUDED.XmlCancelamento,
                ClienteNome     = CASE WHEN EXCLUDED.ClienteNome <> '' THEN EXCLUDED.ClienteNome ELSE Xmls.ClienteNome END,
                AtualizadoEm    = EXCLUDED.AtualizadoEm";
        cmd.Parameters.AddWithValue("@chave",    x.Chave);
        cmd.Parameters.AddWithValue("@cnpj",     x.ClienteCNPJ);
        cmd.Parameters.AddWithValue("@nome",     x.ClienteNome);
        cmd.Parameters.AddWithValue("@tipo",     x.Tipo);
        cmd.Parameters.AddWithValue("@status",   x.Status);
        cmd.Parameters.AddWithValue("@numero",   (object?)x.Numero ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@data",     (object?)x.DataEmissao ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@xmlAut",   (object?)x.XmlAutorizado ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@xmlCanc",  (object?)x.XmlCancelamento ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@coletado", x.ColetadoEm);
        cmd.Parameters.AddWithValue("@atualizado", x.AtualizadoEm);
        cmd.ExecuteNonQuery();
    }

    public List<XmlRecord> BuscarXmls(string? cnpj, string? tipo, string? status, int? mes, int? ano, int limite = 500)
    {
        using var conn   = Abrir();
        using var cmd    = conn.CreateCommand();
        var where = new List<string>();

        if (!string.IsNullOrWhiteSpace(cnpj))   { where.Add("ClienteCNPJ = @cnpj");   cmd.Parameters.AddWithValue("@cnpj", cnpj); }
        if (!string.IsNullOrWhiteSpace(tipo))   { where.Add("Tipo = @tipo");           cmd.Parameters.AddWithValue("@tipo", tipo); }
        if (!string.IsNullOrWhiteSpace(status)) { where.Add("Status = @status");       cmd.Parameters.AddWithValue("@status", status); }
        if (mes is not null)  { where.Add("CAST(strftime('%m', DataEmissao) AS INTEGER) = @mes"); cmd.Parameters.AddWithValue("@mes", mes); }
        if (ano is not null)  { where.Add("CAST(strftime('%Y', DataEmissao) AS INTEGER) = @ano"); cmd.Parameters.AddWithValue("@ano", ano); }

        var sql = "SELECT Chave, ClienteCNPJ, ClienteNome, Tipo, Status, Numero, DataEmissao, XmlAutorizado, XmlCancelamento, ColetadoEm, AtualizadoEm FROM Xmls";
        if (where.Count > 0) sql += " WHERE " + string.Join(" AND ", where);
        sql += " ORDER BY DataEmissao DESC, AtualizadoEm DESC LIMIT @lim";
        cmd.Parameters.AddWithValue("@lim", limite);
        cmd.CommandText = sql;

        var result = new List<XmlRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            result.Add(new XmlRecord(
                r.GetString(0),
                r.IsDBNull(1) ? "" : r.GetString(1),
                r.IsDBNull(2) ? "" : r.GetString(2),
                r.IsDBNull(3) ? "NFC-e" : r.GetString(3),
                r.IsDBNull(4) ? "Autorizado" : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetInt32(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                r.IsDBNull(9) ? "" : r.GetString(9),
                r.IsDBNull(10) ? "" : r.GetString(10)));
        return result;
    }

    public XmlRecord? BuscarXml(string chave)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Chave, ClienteCNPJ, ClienteNome, Tipo, Status, Numero,
                   DataEmissao, XmlAutorizado, XmlCancelamento, ColetadoEm, AtualizadoEm
            FROM Xmls WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@c", chave);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new XmlRecord(
            r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1),
            r.IsDBNull(2) ? "" : r.GetString(2),
            r.IsDBNull(3) ? "NFC-e" : r.GetString(3),
            r.IsDBNull(4) ? "Autorizado" : r.GetString(4),
            r.IsDBNull(5) ? null : r.GetInt32(5),
            r.IsDBNull(6) ? null : r.GetString(6),
            r.IsDBNull(7) ? null : r.GetString(7),
            r.IsDBNull(8) ? null : r.GetString(8),
            r.IsDBNull(9) ? "" : r.GetString(9),
            r.IsDBNull(10) ? "" : r.GetString(10));
    }

    public int ContarXmls(string? cnpj = null)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        if (string.IsNullOrEmpty(cnpj))
        {
            cmd.CommandText = "SELECT COUNT(*) FROM Xmls";
        }
        else
        {
            cmd.CommandText = "SELECT COUNT(*) FROM Xmls WHERE ClienteCNPJ = @c";
            cmd.Parameters.AddWithValue("@c", cnpj);
        }
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
    }

    // ── Clientes ──────────────────────────────────────────────────────────────
    public void AtualizarContadores()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM Clientes;
            INSERT INTO Clientes (CNPJ, Nome, QtdXmls, UltimaColeta)
            SELECT ClienteCNPJ, MAX(ClienteNome), COUNT(*), MAX(ColetadoEm)
            FROM Xmls
            GROUP BY ClienteCNPJ";
        cmd.ExecuteNonQuery();
    }

    public List<ClienteRecord> ListarClientes()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT CNPJ, Nome, QtdXmls, UltimaColeta
            FROM Clientes ORDER BY Nome";
        var result = new List<ClienteRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            result.Add(new ClienteRecord(
                r.GetString(0), r.GetString(1), r.GetInt32(2),
                r.IsDBNull(3) ? null : r.GetString(3)));
        return result;
    }

    // ── Limpeza local ─────────────────────────────────────────────────────────
    public int LimparAntigos(int dias)
    {
        if (dias <= 0) return 0;
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = $@"
            DELETE FROM Xmls
            WHERE DataEmissao < date('now', '-{dias} days')";
        int n = cmd.ExecuteNonQuery();
        AtualizarContadores();
        return n;
    }

    public List<string> ListarCNPJs()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT CNPJ FROM Clientes ORDER BY Nome";
        var result = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) result.Add(r.GetString(0));
        return result;
    }

    // ── Sincronização de clientes vindos do monitor ───────────────────────────
    public int SincronizarClientesExternos(IEnumerable<(string Cnpj, string Nome)> externos)
    {
        var cfg  = LerConfig();
        int novos = 0;
        using var conn = Abrir();
        foreach (var (cnpj, nome) in externos)
        {
            using var c1 = conn.CreateCommand();
            c1.CommandText = "INSERT INTO Clientes (CNPJ, Nome, QtdXmls) VALUES (@c, @n, 0) ON CONFLICT(CNPJ) DO NOTHING";
            c1.Parameters.AddWithValue("@c", cnpj);
            c1.Parameters.AddWithValue("@n", nome);
            c1.ExecuteNonQuery();

            using var c2 = conn.CreateCommand();
            c2.CommandText = @"INSERT INTO ClienteConfig (CNPJ, DataInicio, DataFim, RetencaoDias, IntervalMinutos)
                               VALUES (@c, @ini, '', @ret, @interval)
                               ON CONFLICT(CNPJ) DO NOTHING";
            c2.Parameters.AddWithValue("@c",        cnpj);
            c2.Parameters.AddWithValue("@ini",      cfg.DataInicio);
            c2.Parameters.AddWithValue("@ret",      cfg.RetencaoDias);
            c2.Parameters.AddWithValue("@interval", cfg.IntervalMinutos);
            int inserted = c2.ExecuteNonQuery();
            if (inserted > 0) novos++;
        }
        return novos;
    }
}
