using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Text.Json;

namespace SqlBackupWorker;

/// <summary>
/// Sincroniza NF-e e NFC-e do banco SQL Server do cliente com o SqlXmlMonitor.
/// Chamado periodicamente pelo BackupWorker (a cada XmlSyncIntervalMinutos).
///
/// FLUXO EM 2 FASES:
///   Fase 1 — Capturar: SQL Server → SQLite (XmlFiscal)
///     Consulta TOTAL_NFCE_EMISSAO e TOTAL_NFE, grava XML completo no buffer local.
///     Re-enfileira automaticamente se Status mudou (Autorizado → Cancelado).
///
///   Fase 2 — Enviar: SQLite → SqlXmlMonitor
///     Lê registros pendentes do SQLite (EnviadoEm IS NULL), POST /api/xml.
///     Após envio bem-sucedido, apaga XML do buffer (preserva metadados).
///     Registros com 5+ falhas são ignorados.
///
/// CONFIGURAÇÃO (appsettings.json > Backup:):
///   XmlMonitorUrl, XmlMonitorApiKey, XmlSyncAtivo,
///   XmlSyncIntervalMinutos, XmlSyncDataInicio, XmlSyncLimitePorRodada, XmlSyncRetencaoDias
/// </summary>
public sealed class XmlSync
{
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Intervalo remoto configurado pelo admin no painel XML.
    /// 0 = usar valor local do appsettings.json.
    /// </summary>
    public static int IntervalOverride { get; private set; } = 0;

    // Pausa remota (comandada pelo XML Coletor via monitor). null = não consegui consultar neste ciclo.
    private bool? _pausadoRemoto;
    private static bool? _ultimoPausado;   // só para logar a mudança de estado uma vez

    private readonly IConfiguration _cfg;
    private readonly ILogger         _logger;

    public XmlSync(IConfiguration cfg, ILogger logger)
    {
        _cfg    = cfg;
        _logger = logger;
    }

    public void Sincronizar()
    {
        // Fallback: se XmlMonitorUrl não configurado, usa o MonitorUrl do backup
        var url = (_cfg["Backup:XmlMonitorUrl"] ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(url))
            url = (_cfg["Backup:MonitorUrl"] ?? "").Trim().TrimEnd('/');
        var apiKey = (_cfg["Backup:XmlMonitorApiKey"] ?? "").Trim();
        if (string.IsNullOrEmpty(apiKey))
            apiKey = (_cfg["Backup:MonitorApiKey"] ?? "").Trim();

        if (string.IsNullOrEmpty(url)) return;

        try
        {
            AtualizarIntervalRemoto(url, apiKey);

            var pastaBase = _cfg["Backup:PastaBase"] ?? AppContext.BaseDirectory;
            var db        = new XmlSyncDb(pastaBase);

            // Pausa: se o monitor não respondeu, vale o último estado conhecido (não "libera" por causa de uma queda de rede)
            if (_pausadoRemoto != null) db.SalvarEstado("coleta:pausada", _pausadoRemoto.Value ? "1" : "0");
            var pausado = _pausadoRemoto ?? db.LerEstado("coleta:pausada") == "1";
            if (_ultimoPausado != pausado)
            {
                _logger.LogInformation(pausado ? "[XmlSync] COLETA PAUSADA pelo XML Coletor — nada será capturado/enviado até ser liberada"
                                               : "[XmlSync] Coleta liberada — retomando a captura");
                _ultimoPausado = pausado;
            }
            if (pausado) return;

            RecapturaUnica(db);

            var limite    = int.TryParse(_cfg["Backup:XmlSyncLimitePorRodada"], out var l) && l > 0 ? l : 500;
            var retencao  = int.TryParse(_cfg["Backup:XmlSyncRetencaoDias"],    out var r) && r > 0 ? r : 15;

            db.ReabrirErrosDeRede();

            // Fase 1: SQL Server → SQLite
            int capturados = Capturar(db, limite, url, apiKey);

            // Fase 2: SQLite → Monitor
            int enviados = EnviarPendentes(url, apiKey, db, limite);

            // Limpeza do buffer local (mantém por retencao × 2 localmente)
            db.LimparEnviados(retencao * 2);

            if (capturados + enviados > 0)
                _logger.LogInformation("[XmlSync] Capturados: {Cap} | Enviados: {Env}", capturados, enviados);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[XmlSync] Erro geral: {Msg}", ex.Message);
        }
    }

    /// <summary>
    /// Recaptura única (v2.0.1.2): o monitor apaga por retenção documentos que o XML Coletor ainda não tinha baixado
    /// (a listagem não trazia o arquivo). Para o histórico voltar ao monitor, uma única vez por instalação:
    ///  • zera as marcas d'água (NFC-e/NF-e) → relê o ERP desde XmlSyncDataInicio; o que o Worker já apagou do buffer local
    ///    (&gt; 2× retenção) volta como pendente;
    ///  • zera a "revisão geral" → compara o que ainda está no buffer local com o índice do monitor e reenvia só o que falta.
    /// O envio continua limitado por rodada (XmlSyncLimitePorRodada) e o índice do monitor evita reenviar o que ele já tem.
    /// Para repetir (ex.: o Coletor ficou desligado e o monitor apagou de novo), basta apagar a chave 'recaptura:v1' de XmlSyncEstado.
    /// </summary>
    private void RecapturaUnica(XmlSyncDb db)
    {
        const string marca = "recaptura:v1";
        if (db.LerEstado(marca) != null) return;
        // Instalação que já tinha marca d'água = histórico já passou pelo monitor uma vez: a recaptura limita a janela
        // (XmlSyncRecapturaDias, padrão 120) para não reenviar anos de documentos fora do que o XML Coletor busca
        // nem encher o banco limitado do monitor. Instalação nova segue o XmlSyncDataInicio normal.
        var tinhaMarca = db.LerEstado("NFC-e:maxId") != null || db.LerEstado("NF-e:maxId") != null;
        foreach (var k in new[] { "NFC-e:maxId", "NF-e:maxId", "revisao:v1", "revisao:cursor" })
            db.ApagarEstado(k);
        db.SalvarEstado("recaptura:cortar", tinhaMarca ? "1" : "0");
        db.SalvarEstado(marca, DateTime.Now.ToString("s"));
        _logger.LogInformation("[XmlSync] Recaptura única iniciada: relendo o ERP desde {Desde:yyyy-MM-dd} e reenviando ao monitor o que ele não tem",
            InicioRecaptura(db, ParseDataInicio()));
    }

    /// <summary>Data inicial efetiva durante a recaptura: a mais recente entre XmlSyncDataInicio e hoje − XmlSyncRecapturaDias.</summary>
    private DateTime InicioRecaptura(XmlSyncDb db, DateTime dataInicio)
    {
        if (db.LerEstado("recaptura:cortar") != "1") return dataInicio;
        var corte = DateTime.Today.AddDays(-CfgInt("XmlSyncRecapturaDias", 120));
        return corte > dataInicio ? corte : dataInicio;
    }

    // ── Fase 1 — Capturar SQL Server → SQLite ────────────────────────────────
    // Estratégia: marca d'água por id (novos) + vigilância por documento (pendentes,
    // autorizadas dentro da janela de cancelamento) + reconciliação diária só de status.
    // Nada varre a tabela inteira nem mede o tamanho do XML.
    private sealed record Doc(string Tipo, string Tabela, string ColId);
    private static readonly Doc DocNfce = new("NFC-e", "TOTAL_NFCE_EMISSAO", "idNFCeEmissao");
    private static readonly Doc DocNfe  = new("NF-e",  "TOTAL_NFE",          "idNfe");

    private int CfgInt(string chave, int padrao) =>
        int.TryParse(_cfg[$"Backup:{chave}"], out var v) && v > 0 ? v : padrao;

    private int Capturar(XmlSyncDb db, int limite, string url, string apiKey)
    {
        var dataInicio = ParseDataInicio();
        int total      = 0;
        try
        {
            using var conn = new SqlConnection(BuildConnectionString());
            conn.Open();

            total += CapturarNovos(conn, db, DocNfce, dataInicio, limite);
            total += Revigiar(conn, db, DocNfce, dataInicio);
            total += CapturarNovos(conn, db, DocNfe, dataInicio, limite);
            total += Revigiar(conn, db, DocNfe, dataInicio);
            total += ReconciliarSeNecessario(conn, db, dataInicio);
            total += RevisaoGeral(url, apiKey, conn, db, dataInicio);
            db.LimparObservaExpirada();
        }
        catch (Exception ex) { _logger.LogWarning("[XmlSync] Captura: {Msg}", ex.Message); }
        return total;
    }

    private TimeSpan Janela(Doc d) => d.Tipo == "NFC-e"
        ? TimeSpan.FromMinutes(CfgInt("XmlSyncJanelaNfceMinutos", 180))
        : TimeSpan.FromHours(CfgInt("XmlSyncJanelaNfeHoras", 168));

    // TTL para linhas que ainda não viraram documento (rascunho, número descartado...)
    private TimeSpan TtlObserva(Doc d) => d.Tipo == "NFC-e" ? TimeSpan.FromDays(7) : TimeSpan.FromDays(30);

    private static string SelectCompleto(Doc d, int? top) => d.Tipo == "NFC-e"
        ? $@"SELECT {(top != null ? $"TOP({top})" : "")} e.idNFCeEmissao AS id, e.idVenda, e.numeroNFCe, e.status, e.dataEmissao,
                    e.chaveNFCe, e.xmlNFCe, e.xmlNFCeOffine, e.xmlCancelamento, e.xmlInutilizacao,
                    ci.cnpj AS cli_cnpj, ci.razaoSocial AS cli_nome, nc.EMIT_Nome AS cfg_nome
             FROM TOTAL_NFCE_EMISSAO e WITH (NOLOCK)
             CROSS JOIN (SELECT TOP 1 cnpj, razaoSocial FROM TOTAL_CLIENTE_INFO) ci
             OUTER APPLY (SELECT TOP 1 EMIT_Nome FROM TOTAL_CONFIG_NFCE
                           WHERE REPLACE(REPLACE(REPLACE(EMIT_CNPJ,'.',''),'/',''),'-','') = SUBSTRING(e.chaveNFCe, 7, 14)
                             AND EMIT_Nome IS NOT NULL AND EMIT_Nome <> '') nc"
        : $@"SELECT {(top != null ? $"TOP({top})" : "")} n.idNfe AS id, n.status, n.idNfeXML, n.numeroNota, n.dataEmissao, n.protocolo,
                    n.xmlEmitido, n.xmlCancelamento, n.EMIT_CNPJ, n.EMIT_nome,
                    ci.cnpj AS cli_cnpj, ci.razaoSocial AS cli_nome, c.EMIT_Nome AS cfg_nome
             FROM TOTAL_NFE n WITH (NOLOCK)
             CROSS JOIN (SELECT TOP 1 cnpj, razaoSocial FROM TOTAL_CLIENTE_INFO) ci
             OUTER APPLY (SELECT TOP 1 EMIT_Nome FROM TOTAL_CONFIG_NFE
                           WHERE REPLACE(REPLACE(REPLACE(EMIT_CNPJ,'.',''),'/',''),'-','') = SUBSTRING(REPLACE(n.idNfeXML,'NFe',''), 7, 14)
                             AND EMIT_Nome IS NOT NULL AND EMIT_Nome <> '') c";

    private static string Alias(Doc d) => d.Tipo == "NFC-e" ? "e" : "n";
    private static string FiltroTipo(Doc d) => d.Tipo == "NF-e" ? " AND n.tipo = 2" : "";

    // ── Novos documentos (id > marca d'água) ─────────────────────────────────
    private int CapturarNovos(SqlConnection conn, XmlSyncDb db, Doc d, DateTime dataInicio, int limite)
    {
        int novos = 0;
        try
        {
            var chaveMarca = $"{d.Tipo}:maxId";
            var marcaStr   = db.LerEstado(chaveMarca);
            long marca;
            if (marcaStr == null)
            {
                // Primeira execução: começa no primeiro id com data >= dataInicio (usa índice de dataEmissao)
                using var c0 = conn.CreateCommand();
                c0.CommandTimeout = 300;
                c0.CommandText = $@"SELECT ISNULL(MIN({d.ColId}) - 1,
                                         (SELECT ISNULL(MAX({d.ColId}), 0) FROM {d.Tabela} WITH (NOLOCK)))
                                    FROM {d.Tabela} WITH (NOLOCK) WHERE dataEmissao >= @data";
                c0.Parameters.AddWithValue("@data", InicioRecaptura(db, dataInicio));
                marca = Convert.ToInt64(c0.ExecuteScalar());
            }
            else marca = long.Parse(marcaStr);

            for (int lote = 0; lote < 40; lote++)
            {
                int lidos = 0;
                long maior = marca;
                using var cmd = conn.CreateCommand();
                cmd.CommandTimeout = 300;
                cmd.CommandText = SelectCompleto(d, limite) +
                    $" WHERE {Alias(d)}.{d.ColId} > @marca{FiltroTipo(d)} ORDER BY {Alias(d)}.{d.ColId}";
                cmd.Parameters.AddWithValue("@marca", marca);

                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        lidos++;
                        var id = reader.GetInt64(reader.GetOrdinal("id"));
                        if (id > maior) maior = id;
                        if (ProcessarLinha(db, d, reader, id, dataInicio)) novos++;
                    }
                }
                if (maior > marca) { marca = maior; db.SalvarEstado(chaveMarca, marca.ToString()); }
                if (lidos < limite) break;
            }
        }
        catch (Exception ex) { _logger.LogWarning("[XmlSync] Captura {Tipo}: {Msg}", d.Tipo, ex.Message); }
        return novos;
    }

    // ── Vigilância: pendentes + autorizadas na janela + linhas observadas ─────
    private int Revigiar(SqlConnection conn, XmlSyncDb db, Doc d, DateTime dataInicio)
        => ReprocessarIds(conn, db, d, db.IdsParaVigiar(d.Tipo, 5000), dataInicio);

    /// <summary>Relê do ERP os ids informados e aplica no buffer local (só reenfileira o que mudou, ou tudo se _forcar).</summary>
    private int ReprocessarIds(SqlConnection conn, XmlSyncDb db, Doc d, List<long> ids, DateTime dataInicio)
    {
        int mudou = 0;
        try
        {
            for (int i = 0; i < ids.Count; i += 200)
            {
                var lote = ids.Skip(i).Take(200).ToList();
                var visto = new HashSet<long>();
                using var cmd = conn.CreateCommand();
                cmd.CommandTimeout = 120;
                cmd.CommandText = SelectCompleto(d, null) +
                    $" WHERE {Alias(d)}.{d.ColId} IN ({string.Join(",", lote)}){FiltroTipo(d)}";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var id = reader.GetInt64(reader.GetOrdinal("id"));
                    visto.Add(id);
                    if (ProcessarLinha(db, d, reader, id, dataInicio)) mudou++;
                }
                reader.Close();
                foreach (var ausente in lote.Where(x => !visto.Contains(x)))
                    _logger.LogWarning("[XmlSync] {Tipo} id {Id} não existe mais no ERP (excluído?)", d.Tipo, ausente);
            }
        }
        catch (Exception ex) { _logger.LogWarning("[XmlSync] Releitura {Tipo}: {Msg}", d.Tipo, ex.Message); }
        return mudou;
    }

    // ── Reconciliação diária: compara só status (sem ler XML) ────────────────
    private int ReconciliarSeNecessario(SqlConnection conn, XmlSyncDb db, DateTime dataInicio)
    {
        var ult = db.LerEstado("reconciliacao:ultima");
        if (DateTime.TryParse(ult, out var dt) && (DateTime.Now - dt).TotalHours < 24) return 0;

        int corrigidos = 0;
        var dias = CfgInt("XmlSyncReconciliacaoDias", 60);
        foreach (var d in new[] { DocNfce, DocNfe })
        {
            try
            {
                var faixa = db.FaixaIds(d.Tipo, DateTime.Now.AddDays(-dias));
                if (faixa == null) continue;
                var (lo, hi) = faixa.Value;
                var locais = db.StatusPorId(d.Tipo, lo, hi);

                using var cmd = conn.CreateCommand();
                cmd.CommandTimeout = 300;
                cmd.CommandText = d.Tipo == "NFC-e"
                    ? @"SELECT idNFCeEmissao, status,
                               CASE WHEN xmlCancelamento IS NULL THEN 0 ELSE 1 END,
                               CASE WHEN xmlNFCe IS NULL THEN 0 ELSE 1 END,
                               CASE WHEN xmlNFCeOffine IS NULL THEN 0 ELSE 1 END, 0
                        FROM TOTAL_NFCE_EMISSAO WITH (NOLOCK) WHERE idNFCeEmissao BETWEEN @lo AND @hi"
                    : @"SELECT idNfe, status,
                               CASE WHEN xmlCancelamento IS NULL THEN 0 ELSE 1 END,
                               CASE WHEN xmlEmitido IS NULL THEN 0 ELSE 1 END, 0,
                               CASE WHEN protocolo IS NULL OR protocolo = '' THEN 0 ELSE 1 END
                        FROM TOTAL_NFE WITH (NOLOCK) WHERE tipo = 2 AND idNfe BETWEEN @lo AND @hi";
                cmd.Parameters.AddWithValue("@lo", lo);
                cmd.Parameters.AddWithValue("@hi", hi);

                var divergentes = new List<long>();
                var existentes  = new HashSet<long>();
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        var id = r.GetInt64(0);
                        existentes.Add(id);
                        if (!locais.TryGetValue(id, out var statusLocal)) continue;
                        var st    = Convert.ToInt32(r.GetValue(1));
                        bool canc = r.GetInt32(2) == 1, xml = r.GetInt32(3) == 1, off = r.GetInt32(4) == 1, prot = r.GetInt32(5) == 1;
                        string? esperado = d.Tipo == "NFC-e"
                            ? (canc || st == 3 ? "Cancelado" : xml ? "Autorizado" : (off && st == 2 ? "Pendente" : null))
                            : (canc || st == 3 ? "Cancelado" : xml ? (prot ? "Autorizado" : "Pendente") : null);
                        if (esperado != null && statusLocal != "Inutilizada" && esperado != statusLocal)
                            divergentes.Add(id);
                    }
                }
                foreach (var id in locais.Keys.Where(k => !existentes.Contains(k)))
                    _logger.LogWarning("[XmlSync] Reconciliação: {Tipo} id {Id} não existe mais no ERP", d.Tipo, id);

                for (int i = 0; i < divergentes.Count; i += 200)
                {
                    var lote = divergentes.Skip(i).Take(200);
                    using var c2 = conn.CreateCommand();
                    c2.CommandTimeout = 120;
                    c2.CommandText = SelectCompleto(d, null) +
                        $" WHERE {Alias(d)}.{d.ColId} IN ({string.Join(",", lote)}){FiltroTipo(d)}";
                    using var rd = c2.ExecuteReader();
                    while (rd.Read())
                        if (ProcessarLinha(db, d, rd, rd.GetInt64(rd.GetOrdinal("id")), dataInicio)) corrigidos++;
                }
                if (divergentes.Count > 0)
                    _logger.LogInformation("[XmlSync] Reconciliação {Tipo}: {N} divergência(s) corrigida(s)", d.Tipo, divergentes.Count);
            }
            catch (Exception ex) { _logger.LogWarning("[XmlSync] Reconciliação {Tipo}: {Msg}", d.Tipo, ex.Message); return corrigidos; }
        }
        db.SalvarEstado("reconciliacao:ultima", DateTime.Now.ToString("s"));
        return corrigidos;
    }

    // ── Interpretação de uma linha do ERP ────────────────────────────────────
    private bool _forcar;   // true durante a revisão geral: reenfileira mesmo sem mudança local

    private bool ProcessarLinha(XmlSyncDb db, Doc d, SqlDataReader r, long id, DateTime dataInicio)
    {
        var rec = d.Tipo == "NFC-e" ? MapearNfce(r, id, d) : MapearNfe(r, id, d);
        if (rec == null)
        {
            db.ObservarSemDoc(d.Tipo, id, DateTime.Now.Add(TtlObserva(d)));
            return false;
        }
        if (DateTime.TryParse(rec.DataEmissao, out var data) && data < dataInicio) return false;
        db.RemoverObserva(d.Tipo, id);
        return db.UpsertXml(rec, _forcar);
    }

    private static string? S(SqlDataReader r, string col)
    {
        var o = r.GetOrdinal(col);
        return r.IsDBNull(o) ? null : r.GetString(o);
    }

    private static bool Tem(string? xml) => xml != null && xml.Length > 100;

    private XmlFiscalRecord? MapearNfce(SqlDataReader r, long id, Doc d)
    {
        var st      = r.IsDBNull(r.GetOrdinal("status")) ? 0 : Convert.ToInt32(r.GetValue(r.GetOrdinal("status")));
        var chave   = S(r, "chaveNFCe");
        var xmlAut  = S(r, "xmlNFCe");
        var xmlOff  = S(r, "xmlNFCeOffine");
        var xmlCan  = S(r, "xmlCancelamento");
        var xmlInu  = S(r, "xmlInutilizacao");
        var cliCnpj = NormCnpj(S(r, "cli_cnpj") ?? "");
        var cliNome = S(r, "cli_nome") ?? "";
        var numero  = r.IsDBNull(r.GetOrdinal("numeroNFCe")) ? (int?)null : Convert.ToInt32(r.GetValue(r.GetOrdinal("numeroNFCe")));

        // Inutilização de numeração (status 5 com procInutNFe)
        if (Tem(xmlInu))
        {
            var cnpj  = NormCnpj(ExtrairTexto(xmlInu, "CNPJ") ?? "");
            var uf    = ExtrairTexto(xmlInu, "cUF") ?? "35";
            var serie = (ExtrairTexto(xmlInu, "serie") ?? "0").PadLeft(3, '0');
            var ini   = (ExtrairTexto(xmlInu, "nNFIni") ?? "0").PadLeft(9, '0');
            var fin   = (ExtrairTexto(xmlInu, "nNFFin") ?? ini).PadLeft(9, '0');
            // Chave sintética com o mesmo layout da chave de acesso (CNPJ nas posições 7-20, série 23-25, nº 26-34)
            var chaveInu = $"INUT{uf}{cnpj}65{serie}{ini}{fin}0";
            var dtInu    = ExtrairTexto(xmlInu, "dhRecbto");
            return new XmlFiscalRecord(chaveInu, "NFC-e", cliCnpj, cliNome, cnpj, cliNome, "Inutilizada",
                int.TryParse(ini, out var n) ? n : numero,
                dtInu != null && dtInu.Length >= 10 ? dtInu[..10] : null,
                xmlInu, null, null, id, null);
        }

        if (string.IsNullOrEmpty(chave)) return null;

        string status;
        string? xmlDoc;
        DateTime? observar = null;
        if (Tem(xmlCan) || st == 3)
        {
            status = "Cancelado";
            xmlDoc = Tem(xmlAut) ? xmlAut : xmlOff;
        }
        else if (Tem(xmlAut))
        {
            status   = "Autorizado";
            xmlDoc   = xmlAut;
            observar = FimJanela(d, xmlAut, r.IsDBNull(r.GetOrdinal("dataEmissao")) ? ExtrairDataHora(xmlAut, "dhEmi") : r.GetDateTime(r.GetOrdinal("dataEmissao")));
        }
        else if (Tem(xmlOff) && st == 2)
        {
            status = "Pendente";
            xmlDoc = xmlOff;
        }
        else return null;

        var dataEmi = r.IsDBNull(r.GetOrdinal("dataEmissao"))
            ? ExtrairDataEmissao(xmlDoc)
            : r.GetDateTime(r.GetOrdinal("dataEmissao")).ToString("yyyy-MM-dd");

        return new XmlFiscalRecord(chave, "NFC-e", cliCnpj, cliNome,
            chave.Length >= 20 ? chave.Substring(6, 14) : "",
            NomeEmitente(S(r, "cfg_nome"), xmlDoc, cliNome),
            status, numero, dataEmi, xmlDoc, xmlCan, ExtrairValor(xmlDoc), id, observar);
    }

    private XmlFiscalRecord? MapearNfe(SqlDataReader r, long id, Doc d)
    {
        var st      = r.IsDBNull(r.GetOrdinal("status")) ? 0 : Convert.ToInt32(r.GetValue(r.GetOrdinal("status")));
        var chave   = (S(r, "idNfeXML") ?? "").Replace("NFe", "").Trim();
        var xml     = S(r, "xmlEmitido");
        var xmlCan  = S(r, "xmlCancelamento");
        var prot    = S(r, "protocolo");
        var cliCnpj = NormCnpj(S(r, "cli_cnpj") ?? "");
        var cliNome = S(r, "cli_nome") ?? "";
        if (chave.Length < 44) return null;                       // rascunho / em digitação: não é documento fiscal

        string status;
        DateTime? observar = null;
        if (Tem(xmlCan) || st == 3)
        {
            if (!Tem(xml) && !Tem(xmlCan)) return null;
            status = "Cancelado";
        }
        else if (!Tem(xml)) return null;
        else if (string.IsNullOrWhiteSpace(prot)) status = "Pendente";
        else
        {
            status   = "Autorizado";
            observar = FimJanela(d, xml, r.IsDBNull(r.GetOrdinal("dataEmissao")) ? ExtrairDataHora(xml, "dhEmi") : r.GetDateTime(r.GetOrdinal("dataEmissao")));
        }

        // O CNPJ embutido na chave de acesso é a fonte confiável (EMIT_CNPJ do ERP tem registros corrompidos)
        var emitCnpj = chave.Substring(6, 14);
        // Nome do emitente: TOTAL_NFE.EMIT_nome → TOTAL_CONFIG_NFE → <emit><xNome> do XML → cliente
        var emitNome = NomeEmitente(
            string.IsNullOrWhiteSpace(S(r, "EMIT_nome")) ? S(r, "cfg_nome") : S(r, "EMIT_nome"), xml, cliNome);

        var dataEmi = r.IsDBNull(r.GetOrdinal("dataEmissao"))
            ? ExtrairDataEmissao(xml)
            : r.GetDateTime(r.GetOrdinal("dataEmissao")).ToString("yyyy-MM-dd");
        var numero = r.IsDBNull(r.GetOrdinal("numeroNota")) ? (int?)null : Convert.ToInt32(r.GetValue(r.GetOrdinal("numeroNota")));

        return new XmlFiscalRecord(chave, "NF-e", cliCnpj, cliNome, emitCnpj, emitNome ?? "",
            status, numero, dataEmi, xml, xmlCan, ExtrairValor(xml), id, observar);
    }

    // ── Fase 2 — Enviar SQLite → Monitor ─────────────────────────────────────
    private int EnviarPendentes(string url, string apiKey, XmlSyncDb db, int limite)
    {
        var pendentes = db.BuscarPendentes(limite);
        int enviados  = 0, jaNoMonitor = 0;

        // Pergunta ao monitor o que ele já tem: só sobe o que falta ou diverge.
        // Monitor antigo (sem o endpoint) → null → envia tudo como antes.
        var indice = pendentes.Count > 0 ? ConsultarIndice(url, apiKey, pendentes.Select(p => p.Chave)) : null;

        foreach (var p in pendentes)
        {
            if (indice != null && indice.TryGetValue(p.Chave, out var m) && IgualAoMonitor(p, m))
            {
                db.MarcarEnviado(p.Chave);
                jaNoMonitor++;
                continue;
            }

            var erro = Enviar(url, apiKey, p);
            if (erro == null)
            {
                db.MarcarEnviado(p.Chave);
                enviados++;
            }
            else if (erro.StartsWith("REDE:") || erro.StartsWith("HTTP 5"))
            {
                // Monitor/rede indisponível: não consome tentativas e encerra a rodada
                db.RegistrarErroTransitorio(p.Chave, erro);
                break;
            }
            else
            {
                db.MarcarErro(p.Chave, erro);
            }
        }
        if (jaNoMonitor > 0)
            _logger.LogInformation("[XmlSync] {N} documento(s) já estavam corretos no monitor (não reenviados)", jaNoMonitor);
        return enviados;
    }

    // ── Índice do monitor (o que ele já tem) ─────────────────────────────────
    private sealed record IndiceItem(string Status, bool TemXml, bool TemCanc, string ClienteCnpj, string EmissorCnpj, bool TemValor);

    /// <summary>Consulta o estado dos documentos no monitor. Null se o monitor não suporta o endpoint ou está indisponível.</summary>
    private Dictionary<string, IndiceItem>? ConsultarIndice(string url, string apiKey, IEnumerable<string> chaves)
    {
        var lista = chaves.Distinct().ToList();
        var res   = new Dictionary<string, IndiceItem>();
        try
        {
            for (int i = 0; i < lista.Count; i += 500)
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/api/xml/indice");
                req.Headers.Add("X-Api-Key", apiKey);
                req.Content = JsonContent.Create(new { chaves = lista.Skip(i).Take(500).ToArray() });
                using var resp = _http.Send(req);
                if (!resp.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    var f = e.EnumerateObject().ToDictionary(x => x.Name, x => x.Value, StringComparer.OrdinalIgnoreCase);
                    string Txt(string n)  => f.TryGetValue(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    bool   Bool(string n) => f.TryGetValue(n, out var v) && v.ValueKind == JsonValueKind.True;
                    res[Txt("chave")] = new IndiceItem(Txt("status"), Bool("temXml"), Bool("temCanc"),
                                                       NormCnpj(Txt("clienteCnpj")), NormCnpj(Txt("emissorCnpj")), Bool("temValor"));
                }
            }
            return res;
        }
        catch { return null; }
    }

    /// <summary>O documento local (com XML) produziria exatamente o que o monitor já guarda?</summary>
    private static bool IgualAoMonitor(XmlFiscalRecord p, IndiceItem m)
    {
        bool temAut  = !string.IsNullOrEmpty(p.XmlAutorizado);
        bool temCanc = !string.IsNullOrEmpty(p.XmlCancelamento);
        return m.Status == p.Status
            && (!(temAut || temCanc) || m.TemXml)
            && (!temCanc || m.TemCanc)
            && m.ClienteCnpj == NormCnpj(p.ClienteCNPJ)
            && m.EmissorCnpj == NormCnpj(p.EmissorCNPJ);
    }

    // ── Revisão geral (uma vez): compara o buffer local com o que o monitor tem ─
    // Corrige dados subidos por versões antigas (cliente/emissor errado, sem XML, status velho)
    // relendo do ERP só o que diverge. Só roda se o monitor suportar o índice.
    private int RevisaoGeral(string url, string apiKey, SqlConnection conn, XmlSyncDb db, DateTime dataInicio)
    {
        if (db.LerEstado("revisao:v1") != null) return 0;

        long cursor = long.TryParse(db.LerEstado("revisao:cursor"), out var c) ? c : 0;
        int corrigidos = 0, examinados = 0;
        _forcar = true;
        try
        {
            for (int pagina = 0; pagina < 10; pagina++)
            {
                var linhas = db.LinhasParaRevisao(cursor, 500);
                if (linhas.Count == 0)
                {
                    db.SalvarEstado("revisao:v1", DateTime.Now.ToString("s"));
                    _logger.LogInformation("[XmlSync] Revisão geral concluída");
                    break;
                }
                var indice = ConsultarIndice(url, apiKey, linhas.Select(l => l.Chave));
                if (indice == null) break;                       // monitor sem suporte/indisponível: tenta no próximo ciclo

                var corte = InicioRecaptura(db, dataInicio);
                var diverg = linhas.Where(l =>
                    !(DateTime.TryParse(l.DataEmissao, out var de) && de < corte) &&   // fora da janela da recaptura: ignora
                    (!indice.TryGetValue(l.Chave, out var m)
                    || m.Status != l.Status || !m.TemXml
                    || m.ClienteCnpj != NormCnpj(l.ClienteCNPJ) || m.EmissorCnpj != NormCnpj(l.EmissorCNPJ))).ToList();

                foreach (var g in diverg.GroupBy(l => l.Tipo))
                    corrigidos += ReprocessarIds(conn, db, g.Key == "NFC-e" ? DocNfce : DocNfe,
                                                 g.Select(l => l.IdOrigem).ToList(), dataInicio);

                examinados += linhas.Count;
                cursor = linhas[^1].RowId;
                db.SalvarEstado("revisao:cursor", cursor.ToString());
            }
        }
        finally { _forcar = false; }

        if (examinados > 0)
            _logger.LogInformation("[XmlSync] Revisão geral: {Ex} examinado(s), {Co} a corrigir no monitor", examinados, corrigidos);
        return corrigidos;
    }

    private string? Enviar(string url, string apiKey, XmlFiscalRecord p)
    {
        try
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/api/xml");
            req.Headers.Add("X-Api-Key", apiKey);
            req.Content = JsonContent.Create(new
            {
                chave           = p.Chave,
                clienteCnpj     = p.ClienteCNPJ,
                clienteNome     = p.ClienteNome,
                emissoresCnpj   = p.EmissorCNPJ,
                emissoresNome   = p.EmissorNome,
                tipo            = p.Tipo,
                status          = p.Status,
                numero          = p.Numero,
                dataEmissao     = p.DataEmissao,
                xmlAutorizado   = p.XmlAutorizado,
                xmlCancelamento = p.XmlCancelamento,
                valor           = p.Valor
            });
            var resp = _http.Send(req);
            return resp.IsSuccessStatusCode
                ? null
                : $"HTTP {(int)resp.StatusCode}";
        }
        catch (Exception ex)
        {
            return "REDE: " + ex.Message;
        }
    }

    // ── Intervalo remoto ──────────────────────────────────────────────────────
    private void AtualizarIntervalRemoto(string url, string apiKey)
    {
        _pausadoRemoto = null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{url}/api/xml/config");
            req.Headers.Add("X-Api-Key", apiKey);
            var resp = _http.Send(req);
            if (!resp.IsSuccessStatusCode) return;

            var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("xmlSyncIntervalMinutos", out var prop))
                IntervalOverride = prop.GetInt32();
            // monitor antigo não envia "pausado" → trata como não pausado
            _pausadoRemoto = doc.RootElement.TryGetProperty("pausado", out var pz) && pz.ValueKind == JsonValueKind.True;
        }
        catch { /* ignora — usa local */ }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────
    private DateTime ParseDataInicio()
    {
        var s = _cfg["Backup:XmlSyncDataInicio"] ?? "";
        return DateTime.TryParse(s, out var dt) ? dt : DateTime.Today.AddMonths(-3);
    }

    private string BuildConnectionString()
    {
        var instance = _cfg["Backup:Instance"] ?? @"localhost\sqlexpress";
        var dbName   = _cfg["Backup:DbName"]   ?? "food";
        var portaStr = _cfg["Backup:Porta"]     ?? "1433";
        var usuario  = _cfg["Backup:Usuario"]   ?? "";
        var senha    = _cfg["Backup:Senha"]     ?? "";

        var servidor = portaStr == "1433" ? instance : $"{instance},{portaStr}";
        return $"Server={servidor};Database={dbName};" +
               $"User Id={usuario};Password={senha};" +
               $"TrustServerCertificate=True;Connection Timeout=30;";
    }

    private static string NormCnpj(string s) =>
        new string(s.Where(char.IsDigit).ToArray());

    // vNFTot = total final com IBS/CBS (Reforma Tributária, NF-e 4.0+)
    // vNF    = total clássico (Simples Nacional / notas sem IBS/CBS)
    private static decimal? ExtrairValor(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return null;
        return ExtrairTag(xml, "vNFTot") ?? ExtrairTag(xml, "vNF");
    }

    /// <summary>Nome do emitente: valor do ERP, senão &lt;emit&gt;&lt;xNome&gt; do próprio XML, senão o nome do cliente.</summary>
    private static string NomeEmitente(string? doErp, string? xml, string cliente)
    {
        if (!string.IsNullOrWhiteSpace(doErp)) return doErp.Trim();
        if (!string.IsNullOrEmpty(xml))
        {
            var i = xml.IndexOf("<emit>", StringComparison.OrdinalIgnoreCase);
            var j = i < 0 ? -1 : xml.IndexOf("</emit>", i, StringComparison.OrdinalIgnoreCase);
            if (j > i)
            {
                var n = ExtrairTexto(xml.Substring(i, j - i), "xNome");
                if (!string.IsNullOrWhiteSpace(n)) return System.Net.WebUtility.HtmlDecode(n).Trim();
            }
        }
        return cliente;
    }

    /// <summary>Data/hora (local) de uma tag do XML (ex.: dhRecbto, dhEmi). Null se ausente ou inválida.</summary>
    private static DateTime? ExtrairDataHora(string? xml, string tag)
    {
        var t = ExtrairTexto(xml, tag);
        return DateTimeOffset.TryParse(t, out var dto) ? dto.LocalDateTime : null;
    }

    /// <summary>
    /// Fim da janela de vigilância: contado a partir da AUTORIZAÇÃO (dhRecbto do protocolo),
    /// com fallback para a emissão. Documentos já fora da janela não são vigiados (a reconciliação diária cobre).
    /// </summary>
    private DateTime? FimJanela(Doc d, string? xmlAutorizado, DateTime? emissao)
    {
        var baseDt = ExtrairDataHora(xmlAutorizado, "dhRecbto") ?? emissao;
        if (baseDt == null) return DateTime.Now.Add(Janela(d));
        var fim = baseDt.Value.Add(Janela(d));
        return fim > DateTime.Now ? fim : null;
    }

    private static string? ExtrairTexto(string? xml, string tag)
    {
        if (string.IsNullOrEmpty(xml)) return null;
        var open = $"<{tag}>";
        var i = xml.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        i += open.Length;
        var j = xml.IndexOf($"</{tag}>", i, StringComparison.OrdinalIgnoreCase);
        return j > i ? xml.Substring(i, j - i).Trim() : null;
    }

    private static string? ExtrairDataEmissao(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return null;
        var i = xml.IndexOf("<dhEmi>", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        i += 7;
        return xml.Length >= i + 10 ? xml.Substring(i, 10) : null;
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
}
