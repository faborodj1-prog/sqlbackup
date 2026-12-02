using Microsoft.Data.Sqlite;

namespace SqlBackupWorker;

/// <summary>
/// Controla a tabela ChavesXmlEnviadas no sqlbackup_controle.db.
/// Evita reenvio de XMLs já sincronizados — só reenvia se o status mudou
/// (ex: NFC-e era Autorizado, agora tem cancelamento).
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
            CREATE TABLE IF NOT EXISTS ChavesXmlEnviadas (
                Chave      TEXT PRIMARY KEY,
                Status     TEXT NOT NULL,
                EnviadoEm  TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_cxe_status ON ChavesXmlEnviadas(Status);
        ";
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Retorna true se a chave já foi enviada com este mesmo status.
    /// Retorna false se nunca foi enviada ou se o status mudou (reprocessa).
    /// </summary>
    public bool JaEnviado(string chave, string status)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT Status FROM ChavesXmlEnviadas WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@c", chave);
        var stored = cmd.ExecuteScalar() as string;
        return stored == status;
    }

    public void Marcar(string chave, string status)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO ChavesXmlEnviadas (Chave, Status, EnviadoEm)
            VALUES (@c, @s, @e)
            ON CONFLICT(Chave) DO UPDATE SET Status = @s, EnviadoEm = @e";
        cmd.Parameters.AddWithValue("@c", chave);
        cmd.Parameters.AddWithValue("@s", status);
        cmd.Parameters.AddWithValue("@e", DateTime.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
    }
}
