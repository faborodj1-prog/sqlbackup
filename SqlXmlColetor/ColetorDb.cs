using Microsoft.Data.Sqlite;

namespace SqlXmlColetor;

internal record XmlRecord(
    string   Chave,
    string   ClienteCNPJ,
    string   ClienteNome,
    string   Tipo,
    string   Status,
    int?     Numero,
    string?  DataEmissao,
    string?  XmlAutorizado,
    string?  XmlCancelamento,
    string   ColetadoEm,
    string   AtualizadoEm,
    decimal? Valor = null,
    string   EmissorNome = "",
    string?  XmlBaixadoEm = null);   // quando o ARQUIVO xml foi baixado para esta máquina (null = ainda sem o arquivo)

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
        // norm(texto): MAIÚSCULAS sem acento — pesquisa insensível a caixa/acentos
        conn.CreateFunction("norm", (string? t) => Normalizar(t), isDeterministic: true);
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
                EmissorNome     TEXT NOT NULL DEFAULT '',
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
            "ALTER TABLE Xmls ADD COLUMN Valor REAL",
            "ALTER TABLE Xmls ADD COLUMN EmissorNome TEXT NOT NULL DEFAULT ''",
            "ALTER TABLE Xmls ADD COLUMN XmlBaixadoEm TEXT",
        })
        {
            try { using var m = conn.CreateCommand(); m.CommandText = migration; m.ExecuteNonQuery(); }
            catch { /* coluna já existe */ }
        }

        // Backfill: linhas que já tinham o arquivo antes da coluna existir — a melhor data conhecida é a da coleta
        using (var bx = conn.CreateCommand())
        {
            bx.CommandText = "UPDATE Xmls SET XmlBaixadoEm = ColetadoEm WHERE XmlBaixadoEm IS NULL AND COALESCE(LENGTH(COALESCE(XmlAutorizado, XmlCancelamento)), 0) > 100";
            bx.ExecuteNonQuery();
        }

        // Backfill: extrai Valor dos XMLs já armazenados (vNFTot tem prioridade sobre vNF)
        using var bf = conn.CreateCommand();
        bf.CommandText = @"
            UPDATE Xmls SET Valor = CAST(
                CASE
                    WHEN instr(XmlAutorizado, '<vNFTot>') > 0 THEN
                        substr(XmlAutorizado,
                               instr(XmlAutorizado, '<vNFTot>') + 8,
                               instr(XmlAutorizado, '</vNFTot>') - instr(XmlAutorizado, '<vNFTot>') - 8)
                    WHEN instr(XmlAutorizado, '<vNF>') > 0 THEN
                        substr(XmlAutorizado,
                               instr(XmlAutorizado, '<vNF>') + 5,
                               instr(XmlAutorizado, '</vNF>') - instr(XmlAutorizado, '<vNF>') - 5)
                    ELSE NULL
                END
            AS REAL)
            WHERE Valor IS NULL AND XmlAutorizado IS NOT NULL AND XmlAutorizado != '';
        ";
        bf.ExecuteNonQuery();

        NormalizarCnpjs(conn);
        PreencherNomesEmissor(conn);
    }

    /// <summary>
    /// Mantém o CNPJ do cliente sempre só com dígitos. Versões anteriores gravavam em Clientes o CNPJ formatado
    /// (lista do monitor) e, em paralelo, só dígitos (vindo dos XMLs) → o mesmo cliente aparecia duas vezes.
    /// </summary>
    private static void NormalizarCnpjs(SqliteConnection conn)
    {
        const string naoDigito = "GLOB '*[^0-9]*'";
        void Exec(string sql) { using var c = conn.CreateCommand(); c.CommandText = sql; c.ExecuteNonQuery(); }
        const string dig = "replace(replace(replace(replace(replace({0},'.',''),'/',''),'-',''),' ',''),'_','')";

        foreach (var (tabela, coluna) in new[] { ("Clientes", "CNPJ"), ("ClienteConfig", "CNPJ") })
        {
            var expr = string.Format(dig, coluna);
            // 1) existe a linha só-dígitos: a formatada é duplicata → copia o nome se faltar e remove
            if (tabela == "Clientes")
                Exec($@"UPDATE Clientes SET Nome = (SELECT f.Nome FROM Clientes f WHERE f.CNPJ {naoDigito}
                                                   AND {string.Format(dig, "f.CNPJ")} = Clientes.CNPJ AND f.Nome <> '' LIMIT 1)
                        WHERE Nome = '' AND CNPJ NOT {naoDigito}");
            Exec($@"DELETE FROM {tabela} WHERE {coluna} {naoDigito}
                    AND {expr} IN (SELECT {coluna} FROM {tabela} WHERE {coluna} NOT {naoDigito})");
            // 2) só existe a formatada: converte (e se houver duas formatadas iguais, mantém uma)
            Exec($@"DELETE FROM {tabela} WHERE {coluna} {naoDigito} AND rowid NOT IN
                    (SELECT MIN(rowid) FROM {tabela} WHERE {coluna} {naoDigito} GROUP BY {expr})");
            Exec($"UPDATE {tabela} SET {coluna} = {expr} WHERE {coluna} {naoDigito}");
        }
        Exec($"UPDATE Xmls SET ClienteCNPJ = {string.Format(dig, "ClienteCNPJ")} WHERE ClienteCNPJ {naoDigito}");
    }

    // ── Nome do emissor ───────────────────────────────────────────────────────
    // O monitor antigo não devolve EmissorNome (e o Worker antigo gravava o nome do cliente).
    // O nome correto está no próprio XML: <emit><xNome>.
    internal static string? ExtrairNomeEmitente(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return null;
        var i = xml.IndexOf("<emit>", StringComparison.OrdinalIgnoreCase);
        var j = i < 0 ? -1 : xml.IndexOf("</emit>", i, StringComparison.OrdinalIgnoreCase);
        if (j <= i) return null;
        var bloco = xml.Substring(i, j - i);
        var a = bloco.IndexOf("<xNome>", StringComparison.OrdinalIgnoreCase);
        var b = a < 0 ? -1 : bloco.IndexOf("</xNome>", a, StringComparison.OrdinalIgnoreCase);
        return b > a ? System.Net.WebUtility.HtmlDecode(bloco.Substring(a + 7, b - a - 7)).Trim() : null;
    }

    /// <summary>MAIÚSCULAS e sem acentos, para pesquisas tolerantes.</summary>
    internal static string Normalizar(string? t)
    {
        if (string.IsNullOrEmpty(t)) return "";
        var d = t.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(d.Length);
        foreach (var c in d)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC).ToUpperInvariant().Trim();
    }

    internal static string Digitos(string? s) => new string((s ?? "").Where(char.IsDigit).ToArray());

    /// <summary>Nome vazio, ou igual ao do cliente quando o emissor é outro CNPJ → usa o nome do XML.</summary>
    private static bool NomeEmissorSuspeito(string chave, string clienteCnpj, string clienteNome, string emissorNome)
    {
        if (string.IsNullOrWhiteSpace(emissorNome)) return true;
        var emissorCnpj = chave.Length >= 20 ? chave.Substring(6, 14) : "";
        return emissorCnpj != "" && emissorCnpj != Digitos(clienteCnpj)
            && string.Equals(emissorNome.Trim(), clienteNome.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Nome final do emissor: o já gravado se confiável; o do cliente quando ele próprio é o emissor; senão o do XML.</summary>
    private static string ResolverNomeEmissor(string chave, string clienteCnpj, string clienteNome, string emissorNome, string? xml)
    {
        if (!NomeEmissorSuspeito(chave, clienteCnpj, clienteNome, emissorNome)) return emissorNome;
        var emissorCnpj = chave.Length >= 20 ? chave.Substring(6, 14) : "";
        if (emissorCnpj != "" && emissorCnpj == Digitos(clienteCnpj) && !string.IsNullOrWhiteSpace(clienteNome)) return clienteNome;
        return ExtrairNomeEmitente(xml) ?? emissorNome;
    }

    private void PreencherNomesEmissor(SqliteConnection conn)
    {
        try
        {
            var ajustes = new List<(string chave, string nome)>();
            using (var q = conn.CreateCommand())
            {
                // só linhas suspeitas (sem nome, ou nome igual ao do cliente) — não lê todos os XMLs
                q.CommandText = @"SELECT Chave, ClienteCNPJ, ClienteNome, EmissorNome, COALESCE(XmlAutorizado, XmlCancelamento, '')
                                  FROM Xmls WHERE EmissorNome = '' OR EmissorNome = ClienteNome";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    var chave = r.GetString(0);
                    if (!NomeEmissorSuspeito(chave, r.GetString(1), r.GetString(2), r.GetString(3))) continue;
                    var nome = ResolverNomeEmissor(chave, r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4));
                    if (!string.IsNullOrWhiteSpace(nome) && nome != r.GetString(3)) ajustes.Add((chave, nome));
                }
            }
            if (ajustes.Count == 0) return;
            using var tx = conn.BeginTransaction();
            foreach (var (chave, nome) in ajustes)
            {
                using var u = conn.CreateCommand();
                u.Transaction = tx;
                u.CommandText = "UPDATE Xmls SET EmissorNome = @n WHERE Chave = @c";
                u.Parameters.AddWithValue("@n", nome);
                u.Parameters.AddWithValue("@c", chave);
                u.ExecuteNonQuery();
            }
            tx.Commit();
        }
        catch { /* não crítico */ }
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
        x = x with { ClienteCNPJ = Digitos(x.ClienteCNPJ) };
        var valor = x.Valor ?? ExtrairValor(x.XmlAutorizado);
        var emissorNome = ResolverNomeEmissor(x.Chave, x.ClienteCNPJ, x.ClienteNome, x.EmissorNome, x.XmlAutorizado ?? x.XmlCancelamento);
        cmd.CommandText = @"
            INSERT INTO Xmls (
                Chave, ClienteCNPJ, ClienteNome, EmissorNome, Tipo, Status,
                Numero, DataEmissao, XmlAutorizado, XmlCancelamento, Valor,
                ColetadoEm, AtualizadoEm, XmlBaixadoEm)
            VALUES (
                @chave, @cnpj, @nome, @emissorNome, @tipo, @status,
                @numero, @data, @xmlAut, @xmlCanc, @valor,
                @coletado, @atualizado, @baixado)
            ON CONFLICT(Chave) DO UPDATE SET
                Status          = EXCLUDED.Status,
                -- nunca apaga um XML que já está aqui só porque a listagem veio sem o arquivo
                XmlAutorizado   = COALESCE(EXCLUDED.XmlAutorizado,   Xmls.XmlAutorizado),
                XmlCancelamento = COALESCE(EXCLUDED.XmlCancelamento, Xmls.XmlCancelamento),
                -- data do 1º download do arquivo (não muda depois)
                XmlBaixadoEm    = COALESCE(Xmls.XmlBaixadoEm, EXCLUDED.XmlBaixadoEm),
                Valor           = COALESCE(EXCLUDED.Valor, Xmls.Valor),
                ClienteNome     = CASE WHEN EXCLUDED.ClienteNome <> '' THEN EXCLUDED.ClienteNome ELSE Xmls.ClienteNome END,
                EmissorNome     = CASE WHEN EXCLUDED.EmissorNome <> '' THEN EXCLUDED.EmissorNome ELSE Xmls.EmissorNome END,
                AtualizadoEm    = EXCLUDED.AtualizadoEm";
        cmd.Parameters.AddWithValue("@chave",       x.Chave);
        cmd.Parameters.AddWithValue("@cnpj",        x.ClienteCNPJ);
        cmd.Parameters.AddWithValue("@nome",        x.ClienteNome);
        cmd.Parameters.AddWithValue("@emissorNome", emissorNome);
        cmd.Parameters.AddWithValue("@tipo",        x.Tipo);
        cmd.Parameters.AddWithValue("@status",      x.Status);
        cmd.Parameters.AddWithValue("@numero",      (object?)x.Numero ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@data",        (object?)x.DataEmissao ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@xmlAut",      (object?)x.XmlAutorizado ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@xmlCanc",     (object?)x.XmlCancelamento ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@valor",       (object?)valor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@coletado",    x.ColetadoEm);
        cmd.Parameters.AddWithValue("@atualizado",  x.AtualizadoEm);
        var temArquivo = !string.IsNullOrWhiteSpace(x.XmlAutorizado) || !string.IsNullOrWhiteSpace(x.XmlCancelamento);
        cmd.Parameters.AddWithValue("@baixado",     temArquivo ? (object)(x.XmlBaixadoEm ?? DateTime.Now.ToString("s")) : DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public List<XmlRecord> BuscarXmls(string? cnpj, string? tipo, string? status, int? mes, int? ano, int limite = 500, string? emissorCnpj = null, string? busca = null,
                                  string? dataIni = null, string? dataFim = null,
                                  string? coletaIni = null, string? coletaFim = null,
                                  string? arquivo = null, bool incluirXml = true)
    {
        using var conn   = Abrir();
        using var cmd    = conn.CreateCommand();
        var where = new List<string>();

        if (!string.IsNullOrWhiteSpace(cnpj))        { where.Add("ClienteCNPJ = @cnpj");                                              cmd.Parameters.AddWithValue("@cnpj",    cnpj); }
        if (!string.IsNullOrWhiteSpace(tipo))        { where.Add("Tipo = @tipo");                                                     cmd.Parameters.AddWithValue("@tipo",    tipo); }
        if (!string.IsNullOrWhiteSpace(status))      { where.Add("Status = @status");                                                 cmd.Parameters.AddWithValue("@status",  status); }
        if (!string.IsNullOrWhiteSpace(emissorCnpj)) { where.Add("SUBSTR(Chave, 7, 14) = @emissor");                                  cmd.Parameters.AddWithValue("@emissor", emissorCnpj); }
        AdicionarBusca(where, cmd, busca);
        if (!string.IsNullOrWhiteSpace(dataIni)) { where.Add("SUBSTR(DataEmissao, 1, 10) >= @di"); cmd.Parameters.AddWithValue("@di", dataIni); }
        if (!string.IsNullOrWhiteSpace(dataFim)) { where.Add("SUBSTR(DataEmissao, 1, 10) <= @df"); cmd.Parameters.AddWithValue("@df", dataFim); }
        // Data em que o ARQUIVO xml foi baixado para esta máquina (documento sem arquivo não entra nesse filtro)
        if (!string.IsNullOrWhiteSpace(coletaIni)) { where.Add("SUBSTR(XmlBaixadoEm, 1, 10) >= @ci"); cmd.Parameters.AddWithValue("@ci", coletaIni); }
        if (!string.IsNullOrWhiteSpace(coletaFim)) { where.Add("SUBSTR(XmlBaixadoEm, 1, 10) <= @cf"); cmd.Parameters.AddWithValue("@cf", coletaFim); }
        const string tem = "COALESCE(LENGTH(COALESCE(XmlAutorizado, XmlCancelamento)), 0) > 100";
        if (arquivo == "com") where.Add(tem);
        else if (arquivo == "sem") where.Add("NOT (" + tem + ")");
        if (mes is not null)  { where.Add("CAST(strftime('%m', DataEmissao) AS INTEGER) = @mes"); cmd.Parameters.AddWithValue("@mes", mes); }
        if (ano is not null)  { where.Add("CAST(strftime('%Y', DataEmissao) AS INTEGER) = @ano"); cmd.Parameters.AddWithValue("@ano", ano); }

        // incluirXml=false: devolve só um marcador ('1') no lugar do conteúdo — listagens não precisam carregar centenas de MB de XML
        var colXml = incluirXml
            ? "XmlAutorizado, XmlCancelamento"
            : "CASE WHEN LENGTH(COALESCE(XmlAutorizado,'')) > 100 THEN '1' END AS XmlAutorizado, CASE WHEN LENGTH(COALESCE(XmlCancelamento,'')) > 100 THEN '1' END AS XmlCancelamento";
        var sql = "SELECT Chave, ClienteCNPJ, ClienteNome, Tipo, Status, Numero, DataEmissao, " + colXml + ", ColetadoEm, AtualizadoEm, Valor, EmissorNome, XmlBaixadoEm FROM Xmls";
        if (where.Count > 0) sql += " WHERE " + string.Join(" AND ", where);
        sql += " ORDER BY DataEmissao DESC, AtualizadoEm DESC LIMIT @lim";
        cmd.Parameters.AddWithValue("@lim", limite);
        cmd.CommandText = sql;

        var result = new List<XmlRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            result.Add(new XmlRecord(
                r.GetString(0),
                r.IsDBNull(1)  ? "" : r.GetString(1),
                r.IsDBNull(2)  ? "" : r.GetString(2),
                r.IsDBNull(3)  ? "NFC-e" : r.GetString(3),
                r.IsDBNull(4)  ? "Autorizado" : r.GetString(4),
                r.IsDBNull(5)  ? null : r.GetInt32(5),
                r.IsDBNull(6)  ? null : r.GetString(6),
                r.IsDBNull(7)  ? null : r.GetString(7),
                r.IsDBNull(8)  ? null : r.GetString(8),
                r.IsDBNull(9)  ? "" : r.GetString(9),
                r.IsDBNull(10) ? "" : r.GetString(10),
                r.IsDBNull(11) ? null : (decimal?)Convert.ToDecimal(r.GetValue(11)),
                r.IsDBNull(12) ? "" : r.GetString(12),
                r.IsDBNull(13) ? null : r.GetString(13)));
        return result;
    }

    /// <summary>
    /// Pesquisa livre: nome do cliente, nome do emissor (sem acento / caixa) ou CNPJ (cliente ou emissor, com ou sem máscara).
    /// </summary>
    private static void AdicionarBusca(List<string> where, SqliteCommand cmd, string? busca)
    {
        if (string.IsNullOrWhiteSpace(busca)) return;
        var termo = Normalizar(busca);
        var cond  = new List<string> { "norm(ClienteNome) LIKE @bq", "norm(EmissorNome) LIKE @bq" };
        cmd.Parameters.AddWithValue("@bq", "%" + termo + "%");
        // só números/pontuação → também procura por CNPJ
        var dig = Digitos(busca);
        if (dig.Length >= 2 && !busca.Any(char.IsLetter))
        {
            cond.Add("ClienteCNPJ LIKE @bd");
            cond.Add("SUBSTR(Chave, 7, 14) LIKE @bd");
            cmd.Parameters.AddWithValue("@bd", "%" + dig + "%");
        }
        where.Add("(" + string.Join(" OR ", cond) + ")");
    }

    public record EmissorInfo(string CNPJ, string Nome, int Qtd, int QtdNfce = 0, int QtdNfe = 0);
    public record ClienteEmissores(string CNPJ, string Nome, int Qtd, List<EmissorInfo> Emissores);

    /// <summary>
    /// Clientes (sem duplicar) com os seus emissores. Com <paramref name="busca"/>, mantém só o que combina:
    /// se o próprio cliente combina → todos os emissores dele; se só um emissor combina → apenas esse(s).
    /// Um cliente que tem um único emissor é achado pela busca de qualquer um dos dois.
    /// </summary>
    public List<ClienteEmissores> ListarClientesComEmissores(string? busca = null)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT ClienteCNPJ, SUBSTR(Chave, 7, 14) AS emi,
                   COALESCE(MAX(CASE WHEN EmissorNome <> '' THEN EmissorNome END), '') AS emi_nome,
                   COALESCE(MAX(CASE WHEN ClienteNome <> '' THEN ClienteNome END), '') AS cli_nome,
                   SUM(CASE WHEN Tipo = 'NFC-e' THEN 1 ELSE 0 END) AS q_nfce,
                   SUM(CASE WHEN Tipo = 'NF-e'  THEN 1 ELSE 0 END) AS q_nfe,
                   COUNT(*) AS qtd
            FROM Xmls WHERE LENGTH(Chave) = 44
            GROUP BY ClienteCNPJ, SUBSTR(Chave, 7, 14)";
        var porCliente = new Dictionary<string, ClienteEmissores>();
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                var cli = r.GetString(0);
                if (!porCliente.TryGetValue(cli, out var ce))
                    porCliente[cli] = ce = new ClienteEmissores(cli, r.GetString(3), 0, new());
                ce.Emissores.Add(new EmissorInfo(r.GetString(1), r.GetString(2), r.GetInt32(6), r.GetInt32(4), r.GetInt32(5)));
            }
        // clientes cadastrados que ainda não têm XML
        foreach (var c in ListarClientes())
            if (!porCliente.ContainsKey(c.CNPJ)) porCliente[c.CNPJ] = new ClienteEmissores(c.CNPJ, c.Nome, 0, new());

        var nomesCad = ListarClientes().GroupBy(c => c.CNPJ).ToDictionary(g => g.Key, g => g.First().Nome);
        var lista = new List<ClienteEmissores>();
        foreach (var ce in porCliente.Values)
        {
            var nomeCli = ce.Nome;
            if (string.IsNullOrWhiteSpace(nomeCli)) nomeCli = nomesCad.GetValueOrDefault(ce.CNPJ, "");
            // emissor sem nome gravado e igual ao cliente → usa o nome do cliente
            var emis = ce.Emissores.Select(e => e with { Nome = e.Nome != "" ? e.Nome : (e.CNPJ == ce.CNPJ ? nomeCli : "") })
                                   .OrderByDescending(e => e.Qtd).ToList();
            lista.Add(new ClienteEmissores(ce.CNPJ, nomeCli, emis.Sum(e => e.Qtd), emis));
        }

        if (!string.IsNullOrWhiteSpace(busca))
        {
            var termo = Normalizar(busca);
            var dig   = Digitos(busca);
            var porCnpj = dig.Length >= 2 && !busca.Any(char.IsLetter);
            bool Casa(string nome, string cnpj) =>
                Normalizar(nome).Contains(termo) || (porCnpj && cnpj.Contains(dig));
            var filtrada = new List<ClienteEmissores>();
            foreach (var c in lista)
            {
                if (Casa(c.Nome, c.CNPJ)) { filtrada.Add(c); continue; }
                var achados = c.Emissores.Where(e => Casa(e.Nome, e.CNPJ)).ToList();
                if (achados.Count > 0) filtrada.Add(c with { Emissores = achados });
            }
            lista = filtrada;
        }
        return lista.OrderBy(c => Normalizar(c.Nome)).ToList();
    }

    public List<(string CNPJ, string Nome, int Qtd)> BuscarEmissores(string? clienteCNPJ)
    {
        using var conn = Abrir();
        using var cmd  = conn.CreateCommand();
        var where = "LENGTH(Chave) = 44";
        if (!string.IsNullOrWhiteSpace(clienteCNPJ))
        {
            where += " AND ClienteCNPJ = @cnpj";
            cmd.Parameters.AddWithValue("@cnpj", clienteCNPJ);
        }
        cmd.CommandText = $@"
            SELECT SUBSTR(Chave, 7, 14) AS emissor_cnpj,
                   COALESCE(MAX(CASE WHEN EmissorNome <> '' THEN EmissorNome END), '') AS emissor_nome,
                   COUNT(*) AS qtd
            FROM Xmls
            WHERE {where}
            GROUP BY SUBSTR(Chave, 7, 14)
            ORDER BY qtd DESC";
        var result = new List<(string, string, int)>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            result.Add((r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetInt32(2)));
        return result;
    }

    // vNFTot = total final com IBS/CBS (Reforma Tributária, NF-e 4.0+)
    // vNF    = total clássico (Simples Nacional / notas sem IBS/CBS)
    private static decimal? ExtrairValor(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return null;
        return ExtrairTag(xml, "vNFTot") ?? ExtrairTag(xml, "vNF");
    }

    private static decimal? ExtrairTag(string xml, string tag)
    {
        var open = $"<{tag}>";
        var i = xml.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        i += open.Length;
        var j = xml.IndexOf($"</{tag}>", i, StringComparison.OrdinalIgnoreCase);
        if (j < 0 || j <= i) return null;
        return decimal.TryParse(xml.Substring(i, j - i).Trim(),
            System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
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

        // Atualiza contadores dos clientes já cadastrados (preserva clientes sem XMLs ainda)
        using var upd = conn.CreateCommand();
        upd.CommandText = @"
            UPDATE Clientes SET
                QtdXmls      = (SELECT COUNT(*)       FROM Xmls WHERE Xmls.ClienteCNPJ = Clientes.CNPJ),
                UltimaColeta = (SELECT MAX(ColetadoEm) FROM Xmls WHERE Xmls.ClienteCNPJ = Clientes.CNPJ)";
        upd.ExecuteNonQuery();

        // Insere clientes que apareceram nos XMLs mas ainda não estão cadastrados
        using var ins = conn.CreateCommand();
        ins.CommandText = @"
            INSERT INTO Clientes (CNPJ, Nome, QtdXmls, UltimaColeta)
            SELECT ClienteCNPJ, MAX(ClienteNome), COUNT(*), MAX(ColetadoEm)
            FROM Xmls
            WHERE ClienteCNPJ NOT IN (SELECT CNPJ FROM Clientes)
            GROUP BY ClienteCNPJ";
        ins.ExecuteNonQuery();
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

    // O banco local do XML Coletor NUNCA apaga documentos: a retenção ("dias para apagar") vale só para o monitor online.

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
        foreach (var (cnpjBruto, nome) in externos)
        {
            var cnpj = Digitos(cnpjBruto);
            if (cnpj.Length == 0) continue;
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
