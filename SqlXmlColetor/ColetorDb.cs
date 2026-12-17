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
    string Login,
    string Senha,
    string AdminPassword,
    int    IntervalMinutos,
    string DataInicio,
    int    RetencaoDias,
    bool   IniciarComWindows,
    string BackupMonitorUrl = "https://sqlbackup-monitor.onrender.com");

internal sealed class ColetorDb
{
    private readonly string _path;

    public ColetorDb()
    {
        var pasta = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SqlXmlColetor");
        Directory.CreateDirectory(pasta);
        _path = Path.Combine(pasta, "xmlcoletor.db");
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
                MonitorUrl      TEXT NOT NULL DEFAULT '',
                Login           TEXT NOT NULL DEFAULT '',
                Senha           TEXT NOT NULL DEFAULT '',
                AdminPassword   TEXT NOT NULL DEFAULT '',
                IntervalMinutos INTEGER NOT NULL DEFAULT 30,
                DataInicio      TEXT NOT NULL DEFAULT '',
                RetencaoDias    INTEGER NOT NULL DEFAULT 15,
                IniciarComWindows INTEGER NOT NULL DEFAULT 0,
                BackupMonitorUrl TEXT NOT NULL DEFAULT 'https://sqlbackup-monitor.onrender.com'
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

            CREATE INDEX IF NOT EXISTS idx_xmls_cnpj ON Xmls(ClienteCNPJ);
            CREATE INDEX IF NOT EXISTS idx_xmls_data ON Xmls(DataEmissao DESC);
            CREATE INDEX IF NOT EXISTS idx_xmls_tipo ON Xmls(Tipo);
        ";
        cmd.ExecuteNonQuery();

        // Migration: adiciona BackupMonitorUrl se banco já existia sem ela (SQLite não suporta IF NOT EXISTS)
        try
        {
            using var mig = conn.CreateCommand();
            mig.CommandText = "ALTER TABLE Config ADD COLUMN BackupMonitorUrl TEXT NOT NULL DEFAULT 'https://sqlbackup-monitor.onrender.com'";
            mig.ExecuteNonQuery();
        }
        catch { /* coluna já existe — ignora */ }
    }

    // ── Config ────────────────────────────────────────────────────────────────
    public ConfigRecord LerConfig()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT MonitorUrl, Login, Senha, AdminPassword,
                   IntervalMinutos, DataInicio, RetencaoDias, IniciarComWindows,
                   BackupMonitorUrl
            FROM Config WHERE Id = 1";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new ConfigRecord("", "", "", "", 30, "", 15, false);
        return new ConfigRecord(
            r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
            r.GetInt32(4),  r.GetString(5), r.GetInt32(6),
            r.GetInt32(7) == 1,
            r.IsDBNull(8) ? "https://sqlbackup-monitor.onrender.com" : r.GetString(8));
    }

    public void SalvarConfig(ConfigRecord c)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE Config SET
                MonitorUrl        = @url,
                Login             = @login,
                Senha             = @senha,
                AdminPassword     = @adminPw,
                IntervalMinutos   = @interval,
                DataInicio        = @data,
                RetencaoDias      = @retencao,
                IniciarComWindows = @startup,
                BackupMonitorUrl  = @backupUrl
            WHERE Id = 1";
        cmd.Parameters.AddWithValue("@url",       c.MonitorUrl);
        cmd.Parameters.AddWithValue("@login",     c.Login);
        cmd.Parameters.AddWithValue("@senha",     c.Senha);
        cmd.Parameters.AddWithValue("@adminPw",   c.AdminPassword);
        cmd.Parameters.AddWithValue("@interval",  c.IntervalMinutos);
        cmd.Parameters.AddWithValue("@data",      c.DataInicio);
        cmd.Parameters.AddWithValue("@retencao",  c.RetencaoDias);
        cmd.Parameters.AddWithValue("@startup",   c.IniciarComWindows ? 1 : 0);
        cmd.Parameters.AddWithValue("@backupUrl", c.BackupMonitorUrl);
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
}
