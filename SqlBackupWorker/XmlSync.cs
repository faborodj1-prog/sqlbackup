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
            var limite    = int.TryParse(_cfg["Backup:XmlSyncLimitePorRodada"], out var l) && l > 0 ? l : 500;
            var retencao  = int.TryParse(_cfg["Backup:XmlSyncRetencaoDias"],    out var r) && r > 0 ? r : 15;

            // Fase 1: SQL Server → SQLite
            int capturados = Capturar(db, limite);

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

    // ── Fase 1 — Capturar SQL Server → SQLite ────────────────────────────────
    private int Capturar(XmlSyncDb db, int limite)
    {
        var dataInicio = ParseDataInicio();
        var connStr    = BuildConnectionString();
        int total      = 0;

        int capNfce = CapturarNfce(connStr, db, dataInicio, limite);
        total += capNfce;

        int capNfe  = CapturarNfe(connStr, db, dataInicio, Math.Max(1, limite - capNfce));
        total += capNfe;

        return total;
    }

    private int CapturarNfce(string connStr, XmlSyncDb db, DateTime dataInicio, int limite)
    {
        int novos = 0;
        try
        {
            using var conn = new SqlConnection(connStr);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 60;
            cmd.CommandText = @"
                SELECT TOP(@lim)
                       c.EMIT_CNPJ, c.EMIT_Nome,
                       e.chaveNFCe, e.numeroNFCe, e.dataEmissao,
                       e.xmlNFCe, e.xmlCancelamento
                FROM TOTAL_NFCE_EMISSAO e
                INNER JOIN TOTAL_CONFIG_NFCE c ON c.idConfigNfce = e.idConfigNFCe
                WHERE e.xmlNFCe IS NOT NULL
                  AND e.chaveNFCe IS NOT NULL
                  AND e.dataEmissao >= @data
                ORDER BY e.dataEmissao DESC";
            cmd.Parameters.AddWithValue("@lim",  limite);
            cmd.Parameters.AddWithValue("@data", dataInicio);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var rec = new XmlFiscalRecord(
                    reader.GetString(2),
                    "NFC-e",
                    NormCnpj(reader.IsDBNull(0) ? "" : reader.GetString(0)),
                    reader.IsDBNull(1) ? "" : reader.GetString(1),
                    reader.IsDBNull(6) ? "Autorizado" : "Cancelado",
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetDateTime(4).ToString("yyyy-MM-dd"),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6));

                if (db.UpsertXml(rec)) novos++;
            }
        }
        catch (Exception ex) { _logger.LogWarning("[XmlSync] Captura NFC-e: {Msg}", ex.Message); }
        return novos;
    }

    private int CapturarNfe(string connStr, XmlSyncDb db, DateTime dataInicio, int limite)
    {
        int novos = 0;
        try
        {
            using var conn = new SqlConnection(connStr);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 60;
            cmd.CommandText = @"
                SELECT TOP(@lim)
                       n.EMIT_CNPJ, c.EMIT_Nome,
                       n.idNfeXML, n.dataEmissao,
                       n.xmlEmitido, n.xmlCancelamento
                FROM TOTAL_NFE n
                INNER JOIN TOTAL_CONFIG_NFE c ON c.EMIT_CNPJ = n.EMIT_CNPJ
                WHERE n.xmlEmitido IS NOT NULL
                  AND n.idNfeXML IS NOT NULL
                  AND n.dataEmissao >= @data
                ORDER BY n.dataEmissao DESC";
            cmd.Parameters.AddWithValue("@lim",  limite);
            cmd.Parameters.AddWithValue("@data", dataInicio);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var rec = new XmlFiscalRecord(
                    reader.GetString(2),
                    "NF-e",
                    NormCnpj(reader.IsDBNull(0) ? "" : reader.GetString(0)),
                    reader.IsDBNull(1) ? "" : reader.GetString(1),
                    reader.IsDBNull(5) ? "Autorizado" : "Cancelado",
                    null,
                    reader.IsDBNull(3) ? null : reader.GetDateTime(3).ToString("yyyy-MM-dd"),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5));

                if (db.UpsertXml(rec)) novos++;
            }
        }
        catch (Exception ex) { _logger.LogWarning("[XmlSync] Captura NF-e: {Msg}", ex.Message); }
        return novos;
    }

    // ── Fase 2 — Enviar SQLite → Monitor ─────────────────────────────────────
    private int EnviarPendentes(string url, string apiKey, XmlSyncDb db, int limite)
    {
        var pendentes = db.BuscarPendentes(limite);
        int enviados  = 0;

        foreach (var p in pendentes)
        {
            var erro = Enviar(url, apiKey, p);
            if (erro == null)
            {
                db.MarcarEnviado(p.Chave);
                enviados++;
            }
            else
            {
                db.MarcarErro(p.Chave, erro);
            }
        }
        return enviados;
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
                tipo            = p.Tipo,
                status          = p.Status,
                numero          = p.Numero,
                dataEmissao     = p.DataEmissao,
                xmlAutorizado   = p.XmlAutorizado,
                xmlCancelamento = p.XmlCancelamento
            });
            var resp = _http.Send(req);
            return resp.IsSuccessStatusCode
                ? null
                : $"HTTP {(int)resp.StatusCode}";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    // ── Intervalo remoto ──────────────────────────────────────────────────────
    private void AtualizarIntervalRemoto(string url, string apiKey)
    {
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
}
