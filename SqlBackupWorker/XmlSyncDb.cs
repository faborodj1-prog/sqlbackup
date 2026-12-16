using Microsoft.Data.Sqlite;

namespace SqlBackupWorker;

internal record XmlFiscalRecord(
    string  Chave,
    string  Tipo,
    string  ClienteCNPJ,
    string  ClienteNome,
    string  Status,
    int?    Numero,
    string? DataEmissao,
    string? XmlAutorizado,
    string? XmlCancelamento);

/// <summary>
/// Gerencia a tabela XmlFiscal no sqlbackup_controle.db.
/// Buffer local entre captura (SQL Server) e envio (SqlXmlMonitor).
/// O XML é armazenado enquanto pendente e apagado após envio bem-sucedido.
/// </summary>
internal sealed class XmlSyncDb
{
    private readonly string _dbPath;

    public XmlSyncDb(string pastaBase)
    {
        _dbPath = Path.Combine(pastaBase, "sqlbackup_controle.db");
        EnsureTable();
    }

    private SqliteConnection Abrir()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath}");
        conn.Open();
        using var wal = conn.CreateCommand();
        wal.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
        wal.ExecuteNonQuery();
        return conn;
    }

    private void EnsureTable()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS XmlFiscal (
                Chave           TEXT PRIMARY KEY,
                Tipo            TEXT NOT NULL DEFAULT 'NFC-e',
                ClienteCNPJ     TEXT NOT NULL DEFAULT '',
                ClienteNome     TEXT NOT NULL DEFAULT '',
                Status          TEXT NOT NULL DEFAULT 'Autorizado',
                Numero          INTEGER,
                DataEmissao     TEXT,
                XmlAutorizado   TEXT,
                XmlCancelamento TEXT,
                CapturadoEm     TEXT NOT NULL,
                EnviadoEm       TEXT,
                Tentativas      INTEGER NOT NULL DEFAULT 0,
                UltimoErro      TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_xf_pendente ON XmlFiscal (EnviadoEm) WHERE EnviadoEm IS NULL;
            CREATE INDEX IF NOT EXISTS idx_xf_cnpj ON XmlFiscal (ClienteCNPJ);
        ";
        cmd.ExecuteNonQuery();
    }

    private string? StatusAtual(string chave)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT Status FROM XmlFiscal WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@c", chave);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>
    /// Insere novo registro ou re-enfileira se o Status mudou (ex: Autorizado → Cancelado).
    /// Retorna true se houve inserção ou atualização relevante.
    /// </summary>
    public bool UpsertXml(XmlFiscalRecord r)
    {
        var statusAtual = StatusAtual(r.Chave);
        bool novo       = statusAtual == null;
        bool mudouStatus = !novo && statusAtual != r.Status;

        if (!novo && !mudouStatus) return false;

        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        var now = DateTime.Now.ToString("s");

        if (novo)
        {
            cmd.CommandText = @"
                INSERT INTO XmlFiscal (
                    Chave, Tipo, ClienteCNPJ, ClienteNome, Status,
                    Numero, DataEmissao, XmlAutorizado, XmlCancelamento,
                    CapturadoEm, EnviadoEm, Tentativas)
                VALUES (
                    @chave, @tipo, @cnpj, @nome, @status,
                    @numero, @data, @xmlAut, @xmlCanc,
                    @capturado, NULL, 0)";
        }
        else
        {
            cmd.CommandText = @"
                UPDATE XmlFiscal SET
                    Status          = @status,
                    XmlAutorizado   = @xmlAut,
                    XmlCancelamento = @xmlCanc,
                    CapturadoEm     = @capturado,
                    EnviadoEm       = NULL,
                    Tentativas      = 0,
                    UltimoErro      = NULL
                WHERE Chave = @chave";
        }

        cmd.Parameters.AddWithValue("@chave",    r.Chave);
        cmd.Parameters.AddWithValue("@tipo",     r.Tipo);
        cmd.Parameters.AddWithValue("@cnpj",     r.ClienteCNPJ);
        cmd.Parameters.AddWithValue("@nome",     r.ClienteNome);
        cmd.Parameters.AddWithValue("@status",   r.Status);
        cmd.Parameters.AddWithValue("@numero",   (object?)r.Numero ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@data",     (object?)r.DataEmissao ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@xmlAut",   (object?)r.XmlAutorizado ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@xmlCanc",  (object?)r.XmlCancelamento ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@capturado", now);
        cmd.ExecuteNonQuery();
        return true;
    }

    public List<XmlFiscalRecord> BuscarPendentes(int limite = 500)
    {
        var result = new List<XmlFiscalRecord>();
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Chave, Tipo, ClienteCNPJ, ClienteNome, Status,
                   Numero, DataEmissao, XmlAutorizado, XmlCancelamento
            FROM XmlFiscal
            WHERE EnviadoEm IS NULL AND Tentativas < 5
            ORDER BY CapturadoEm
            LIMIT @lim";
        cmd.Parameters.AddWithValue("@lim", limite);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            result.Add(new XmlFiscalRecord(
                r.GetString(0),
                r.IsDBNull(1) ? "NFC-e"      : r.GetString(1),
                r.IsDBNull(2) ? ""           : r.GetString(2),
                r.IsDBNull(3) ? ""           : r.GetString(3),
                r.IsDBNull(4) ? "Autorizado" : r.GetString(4),
                r.IsDBNull(5) ? null         : r.GetInt32(5),
                r.IsDBNull(6) ? null         : r.GetString(6),
                r.IsDBNull(7) ? null         : r.GetString(7),
                r.IsDBNull(8) ? null         : r.GetString(8)));
        return result;
    }

    /// <summary>
    /// Marca como enviado e apaga o XML do buffer local (economiza espaço).
    /// </summary>
    public void MarcarEnviado(string chave)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE XmlFiscal SET
                EnviadoEm       = @dt,
                XmlAutorizado   = NULL,
                XmlCancelamento = NULL
            WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@dt", DateTime.Now.ToString("s"));
        cmd.Parameters.AddWithValue("@c",  chave);
        cmd.ExecuteNonQuery();
    }

    public void MarcarErro(string chave, string erro)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE XmlFiscal SET
                Tentativas = Tentativas + 1,
                UltimoErro = @e
            WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@e", erro.Length > 500 ? erro[..500] : erro);
        cmd.Parameters.AddWithValue("@c", chave);
        cmd.ExecuteNonQuery();
    }

    public (int pendentes, int enviados) Contagem()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT
                COALESCE(SUM(CASE WHEN EnviadoEm IS NULL  THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN EnviadoEm IS NOT NULL THEN 1 ELSE 0 END), 0)
            FROM XmlFiscal";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return (0, 0);
        return (r.GetInt32(0), r.GetInt32(1));
    }

    /// <summary>
    /// Remove registros enviados há mais de N dias para manter o banco enxuto.
    /// </summary>
    public void LimparEnviados(int diasRetencao = 30)
    {
        if (diasRetencao <= 0) return;
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = $@"
            DELETE FROM XmlFiscal
            WHERE EnviadoEm IS NOT NULL
              AND EnviadoEm < datetime('now', '-{diasRetencao} days')";
        cmd.ExecuteNonQuery();
    }
}
