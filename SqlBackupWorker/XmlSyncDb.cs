using Microsoft.Data.Sqlite;

namespace SqlBackupWorker;

internal record XmlFiscalRecord(
    string   Chave,
    string   Tipo,
    string   ClienteCNPJ,
    string   ClienteNome,
    string   EmissorCNPJ,
    string   EmissorNome,
    string   Status,
    int?     Numero,
    string?  DataEmissao,
    string?  XmlAutorizado,
    string?  XmlCancelamento,
    decimal? Valor = null,
    long?    IdOrigem = null,
    DateTime? ObservarAte = null);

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
                EmissorCNPJ     TEXT NOT NULL DEFAULT '',
                EmissorNome     TEXT NOT NULL DEFAULT '',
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

        // Migration: adiciona colunas novas em tabelas já existentes
        var existentes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        cmd.CommandText = "PRAGMA table_info(XmlFiscal)";
        using var r = cmd.ExecuteReader();
        while (r.Read()) existentes.Add(r.GetString(1));
        r.Close();
        if (!existentes.Contains("EmissorCNPJ"))
        {
            cmd.CommandText = "ALTER TABLE XmlFiscal ADD COLUMN EmissorCNPJ TEXT NOT NULL DEFAULT ''";
            cmd.ExecuteNonQuery();
        }
        if (!existentes.Contains("EmissorNome"))
        {
            cmd.CommandText = "ALTER TABLE XmlFiscal ADD COLUMN EmissorNome TEXT NOT NULL DEFAULT ''";
            cmd.ExecuteNonQuery();
        }
        if (!existentes.Contains("Valor"))
        {
            cmd.CommandText = "ALTER TABLE XmlFiscal ADD COLUMN Valor REAL";
            cmd.ExecuteNonQuery();
        }
        if (!existentes.Contains("IdOrigem"))
        {
            cmd.CommandText = "ALTER TABLE XmlFiscal ADD COLUMN IdOrigem INTEGER";
            cmd.ExecuteNonQuery();
        }
        if (!existentes.Contains("ObservarAte"))
        {
            cmd.CommandText = "ALTER TABLE XmlFiscal ADD COLUMN ObservarAte TEXT";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS XmlSyncEstado (
                Chave TEXT PRIMARY KEY,
                Valor TEXT
            );
            CREATE TABLE IF NOT EXISTS XmlSyncObserva (
                Tipo     TEXT NOT NULL,
                IdOrigem INTEGER NOT NULL,
                Ate      TEXT NOT NULL,
                PRIMARY KEY (Tipo, IdOrigem)
            );
            CREATE INDEX IF NOT EXISTS idx_xf_idorigem ON XmlFiscal (Tipo, IdOrigem);";
        cmd.ExecuteNonQuery();
    }

    // ── Estado (marcas d'água etc.) ──────────────────────────────────────────
    public string? LerEstado(string chave)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT Valor FROM XmlSyncEstado WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@c", chave);
        return cmd.ExecuteScalar() as string;
    }

    public void SalvarEstado(string chave, string valor)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO XmlSyncEstado (Chave, Valor) VALUES (@c, @v) ON CONFLICT(Chave) DO UPDATE SET Valor = EXCLUDED.Valor";
        cmd.Parameters.AddWithValue("@c", chave);
        cmd.Parameters.AddWithValue("@v", valor);
        cmd.ExecuteNonQuery();
    }

    public void ApagarEstado(string chave)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM XmlSyncEstado WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@c", chave);
        cmd.ExecuteNonQuery();
    }

    // ── Vigilância ───────────────────────────────────────────────────────────
    /// <summary>Linhas lidas que ainda não geram documento (rascunho, número descartado...) mas podem evoluir.</summary>
    public void ObservarSemDoc(string tipo, long id, DateTime ate)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO XmlSyncObserva (Tipo, IdOrigem, Ate) VALUES (@t, @i, @a) ON CONFLICT(Tipo, IdOrigem) DO UPDATE SET Ate = EXCLUDED.Ate";
        cmd.Parameters.AddWithValue("@t", tipo);
        cmd.Parameters.AddWithValue("@i", id);
        cmd.Parameters.AddWithValue("@a", ate.ToString("s"));
        cmd.ExecuteNonQuery();
    }

    public void RemoverObserva(string tipo, long id)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM XmlSyncObserva WHERE Tipo = @t AND IdOrigem = @i";
        cmd.Parameters.AddWithValue("@t", tipo);
        cmd.Parameters.AddWithValue("@i", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Ids a re-verificar: pendentes (sem prazo), autorizadas dentro da janela e linhas observadas.</summary>
    public List<long> IdsParaVigiar(string tipo, int max)
    {
        var ids = new List<long>();
        var now = DateTime.Now.ToString("s");
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT IdOrigem FROM XmlFiscal
             WHERE Tipo = @t AND IdOrigem IS NOT NULL
               AND (Status = 'Pendente' OR (ObservarAte IS NOT NULL AND ObservarAte > @n))
            UNION
            SELECT IdOrigem FROM XmlSyncObserva WHERE Tipo = @t AND Ate > @n
            LIMIT @m";
        cmd.Parameters.AddWithValue("@t", tipo);
        cmd.Parameters.AddWithValue("@n", now);
        cmd.Parameters.AddWithValue("@m", max);
        using var r = cmd.ExecuteReader();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    public void LimparObservaExpirada()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM XmlSyncObserva WHERE Ate <= @n";
        cmd.Parameters.AddWithValue("@n", DateTime.Now.ToString("s"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Status local por id de origem, dentro de uma faixa (para a reconciliação).</summary>
    public Dictionary<long, string> StatusPorId(string tipo, long lo, long hi)
    {
        var d = new Dictionary<long, string>();
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT IdOrigem, Status FROM XmlFiscal WHERE Tipo = @t AND IdOrigem BETWEEN @lo AND @hi";
        cmd.Parameters.AddWithValue("@t",  tipo);
        cmd.Parameters.AddWithValue("@lo", lo);
        cmd.Parameters.AddWithValue("@hi", hi);
        using var r = cmd.ExecuteReader();
        while (r.Read()) d[r.GetInt64(0)] = r.GetString(1);
        return d;
    }

    public (long lo, long hi)? FaixaIds(string tipo, DateTime desde)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT MIN(IdOrigem), MAX(IdOrigem) FROM XmlFiscal WHERE Tipo = @t AND IdOrigem IS NOT NULL AND DataEmissao >= @d";
        cmd.Parameters.AddWithValue("@t", tipo);
        cmd.Parameters.AddWithValue("@d", desde.ToString("yyyy-MM-dd"));
        using var r = cmd.ExecuteReader();
        if (!r.Read() || r.IsDBNull(0)) return null;
        return (r.GetInt64(0), r.GetInt64(1));
    }

    private string? StatusAtual(string chave)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT Status FROM XmlFiscal WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@c", chave);
        return cmd.ExecuteScalar() as string;
    }

    private string? EmissorAtual(string chave)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT EmissorCNPJ FROM XmlFiscal WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@c", chave);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>True se a linha ainda não foi entregue e está sem XML (ex.: falha de leitura). Após o envio o XML local é zerado de propósito.</summary>
    private bool SemXml(string chave)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"SELECT CASE WHEN EnviadoEm IS NULL
                                         AND COALESCE(length(XmlAutorizado),0) + COALESCE(length(XmlCancelamento),0) = 0
                                   THEN 1 ELSE 0 END
                            FROM XmlFiscal WHERE Chave = @c";
        cmd.Parameters.AddWithValue("@c", chave);
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0) == 1;
    }

    /// <summary>
    /// Insere novo registro ou re-enfileira se o Status mudou (ex: Autorizado → Cancelado).
    /// Retorna true se houve inserção ou atualização relevante.
    /// </summary>
    public bool UpsertXml(XmlFiscalRecord r, bool forcar = false)
    {
        var statusAtual = StatusAtual(r.Chave);
        bool novo       = statusAtual == null;
        // Correção de emissor (ex.: registros antigos gravados com CNPJ errado) conta como mudança
        bool mudouStatus = !novo && (statusAtual != r.Status || EmissorAtual(r.Chave) != r.EmissorCNPJ);
        bool completaXml = !novo && !mudouStatus && SemXml(r.Chave) &&
                           !string.IsNullOrEmpty(r.XmlAutorizado ?? r.XmlCancelamento);

        if (!novo && !mudouStatus && !completaXml && !forcar)
        {
            if (r.IdOrigem != null) VincularOrigem(r);
            return false;
        }

        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        var now = DateTime.Now.ToString("s");

        if (novo)
        {
            cmd.CommandText = @"
                INSERT INTO XmlFiscal (
                    Chave, Tipo, ClienteCNPJ, ClienteNome, EmissorCNPJ, EmissorNome, Status,
                    Numero, DataEmissao, XmlAutorizado, XmlCancelamento, Valor,
                    IdOrigem, ObservarAte, CapturadoEm, EnviadoEm, Tentativas)
                VALUES (
                    @chave, @tipo, @cnpj, @nome, @emissoresCnpj, @emissoresNome, @status,
                    @numero, @data, @xmlAut, @xmlCanc, @valor,
                    @idOrigem, @observar, @capturado, NULL, 0)";
        }
        else
        {
            cmd.CommandText = @"
                UPDATE XmlFiscal SET
                    EmissorCNPJ     = @emissoresCnpj,
                    EmissorNome     = @emissoresNome,
                    Status          = @status,
                    XmlAutorizado   = @xmlAut,
                    XmlCancelamento = @xmlCanc,
                    Valor           = COALESCE(@valor, Valor),
                    IdOrigem        = COALESCE(@idOrigem, IdOrigem),
                    ObservarAte     = @observar,
                    CapturadoEm     = @capturado,
                    EnviadoEm       = NULL,
                    Tentativas      = 0,
                    UltimoErro      = NULL
                WHERE Chave = @chave";
        }

        cmd.Parameters.AddWithValue("@chave",        r.Chave);
        cmd.Parameters.AddWithValue("@tipo",         r.Tipo);
        cmd.Parameters.AddWithValue("@cnpj",         r.ClienteCNPJ);
        cmd.Parameters.AddWithValue("@nome",         r.ClienteNome);
        cmd.Parameters.AddWithValue("@emissoresCnpj", r.EmissorCNPJ);
        cmd.Parameters.AddWithValue("@emissoresNome", r.EmissorNome);
        cmd.Parameters.AddWithValue("@status",       r.Status);
        cmd.Parameters.AddWithValue("@numero",       (object?)r.Numero ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@data",         (object?)r.DataEmissao ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@xmlAut",       (object?)r.XmlAutorizado ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@xmlCanc",      (object?)r.XmlCancelamento ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@valor",        (object?)r.Valor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@idOrigem",     (object?)r.IdOrigem ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@observar",     r.ObservarAte == null ? DBNull.Value : r.ObservarAte.Value.ToString("s"));
        cmd.Parameters.AddWithValue("@capturado",    now);
        cmd.ExecuteNonQuery();
        return true;
    }

    private void VincularOrigem(XmlFiscalRecord r)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE XmlFiscal SET IdOrigem = @id,
                   ObservarAte = COALESCE(ObservarAte, @obs)
             WHERE Chave = @c AND IdOrigem IS NULL";
        cmd.Parameters.AddWithValue("@id",  r.IdOrigem);
        cmd.Parameters.AddWithValue("@obs", r.ObservarAte == null ? DBNull.Value : r.ObservarAte.Value.ToString("s"));
        cmd.Parameters.AddWithValue("@c",   r.Chave);
        cmd.ExecuteNonQuery();
    }

    public sealed record LinhaLocal(long RowId, string Chave, string Tipo, long IdOrigem, string Status,
                                    string ClienteCNPJ, string EmissorCNPJ, bool TemValor, string? DataEmissao = null);

    /// <summary>Próximo lote de linhas locais (com id de origem e chave de 44 posições) após o cursor de rowid.</summary>
    public List<LinhaLocal> LinhasParaRevisao(long depoisDeRowId, int limite)
    {
        var l = new List<LinhaLocal>();
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"SELECT rowid, Chave, Tipo, IdOrigem, Status, ClienteCNPJ, EmissorCNPJ, Valor IS NOT NULL, DataEmissao
                            FROM XmlFiscal
                            WHERE rowid > @r AND IdOrigem IS NOT NULL AND length(Chave) = 44
                            ORDER BY rowid LIMIT @l";
        cmd.Parameters.AddWithValue("@r", depoisDeRowId);
        cmd.Parameters.AddWithValue("@l", limite);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            l.Add(new LinhaLocal(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4),
                                 r.IsDBNull(5) ? "" : r.GetString(5), r.IsDBNull(6) ? "" : r.GetString(6), r.GetInt64(7) == 1,
                                 r.IsDBNull(8) ? null : r.GetString(8)));
        return l;
    }

    public List<XmlFiscalRecord> BuscarPendentes(int limite = 500)
    {
        var result = new List<XmlFiscalRecord>();
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Chave, Tipo, ClienteCNPJ, ClienteNome, EmissorCNPJ, EmissorNome, Status,
                   Numero, DataEmissao, XmlAutorizado, XmlCancelamento, Valor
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
                r.IsDBNull(4) ? ""           : r.GetString(4),
                r.IsDBNull(5) ? ""           : r.GetString(5),
                r.IsDBNull(6) ? "Autorizado" : r.GetString(6),
                r.IsDBNull(7) ? null         : (int?)r.GetInt64(7),
                r.IsDBNull(8) ? null         : r.GetString(8),
                r.IsDBNull(9) ? null         : r.GetString(9),
                r.IsDBNull(10)? null         : r.GetString(10),
                r.IsDBNull(11)? null         : (decimal?)Convert.ToDecimal(r.GetValue(11))));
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

    public void RegistrarErroTransitorio(string chave, string erro)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "UPDATE XmlFiscal SET UltimoErro = @e WHERE Chave = @c";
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
    /// <summary>Reabre registros que esgotaram tentativas por falha de rede/servidor (não é erro do documento).</summary>
    public void ReabrirErrosDeRede()
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE XmlFiscal SET Tentativas = 0
            WHERE EnviadoEm IS NULL AND Tentativas > 0
              AND (UltimoErro LIKE 'REDE:%' OR UltimoErro LIKE 'HTTP 5%'
                   OR UltimoErro LIKE '%conhecido%' OR UltimoErro LIKE '%host%' OR UltimoErro LIKE '%timed out%')";
        cmd.ExecuteNonQuery();
    }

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
