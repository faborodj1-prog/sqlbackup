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
/// FLUXO POR EXECUÇÃO:
///   1. Verifica se XmlMonitorUrl está configurado (senão sai silencioso)
///   2. GET /api/admin/config → atualiza IntervalOverride (usado pelo Worker)
///   3. Consulta TOTAL_NFCE_EMISSAO + TOTAL_NFE para XMLs dos últimos 3 meses
///   4. Para cada XML: verifica XmlSyncDb — pula se já enviado com mesmo status
///   5. POST /api/xml com o XML e metadados
///   6. Marca como enviado no SQLite
///
/// DEDUPLICAÇÃO:
///   XmlSyncDb (sqlbackup_controle.db) guarda Chave + Status.
///   Se uma NFC-e era "Autorizado" e agora tem cancelamento ("Cancelado"),
///   o status muda e o registro é reenviado com o XML de cancelamento.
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
        var url    = (_cfg["Backup:XmlMonitorUrl"]    ?? "").Trim().TrimEnd('/');
        var apiKey = (_cfg["Backup:XmlMonitorApiKey"] ?? "").Trim();

        if (string.IsNullOrEmpty(url)) return;

        try
        {
            AtualizarIntervalRemoto(url, apiKey);

            var connStr   = BuildConnectionString();
            var pastaBase = _cfg["Backup:PastaBase"] ?? AppContext.BaseDirectory;
            var db        = new XmlSyncDb(pastaBase);

            int nfce = SincronizarNfce(connStr, url, apiKey, db);
            int nfe  = SincronizarNfe (connStr, url, apiKey, db);

            if (nfce + nfe > 0)
                _logger.LogInformation("[XmlSync] {NFC} NFC-e + {NF} NF-e sincronizadas.", nfce, nfe);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[XmlSync] Erro geral: {Msg}", ex.Message);
        }
    }

    // ── Atualiza intervalo remoto ─────────────────────────────────────────────
    private void AtualizarIntervalRemoto(string url, string apiKey)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{url}/api/admin/config");
            req.Headers.Add("X-Xml-Api-Key", apiKey);
            var resp = _http.Send(req);
            if (!resp.IsSuccessStatusCode) return;

            var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("xmlSyncIntervalMinutos", out var prop))
                IntervalOverride = prop.GetInt32();
        }
        catch { /* ignora — usa local */ }
    }

    // ── NFC-e ─────────────────────────────────────────────────────────────────
    private int SincronizarNfce(string connStr, string url, string apiKey, XmlSyncDb db)
    {
        int enviados = 0;
        try
        {
            using var conn = new SqlConnection(connStr);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 60;
            cmd.CommandText = @"
                SELECT c.EMIT_CNPJ, c.EMIT_Nome,
                       e.chaveNFCe, e.numeroNFCe, e.dataEmissao,
                       e.xmlNFCe, e.xmlCancelamento
                FROM TOTAL_NFCE_EMISSAO e
                INNER JOIN TOTAL_CONFIG_NFCE c ON c.idConfigNfce = e.idConfigNFCe
                WHERE e.xmlNFCe IS NOT NULL
                  AND e.chaveNFCe IS NOT NULL
                  AND e.dataEmissao >= DATEADD(month, -3, GETDATE())";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var cnpj    = NormCnpj(reader.IsDBNull(0) ? "" : reader.GetString(0));
                var nome    = reader.IsDBNull(1) ? "" : reader.GetString(1);
                var chave   = reader.GetString(2);
                var numero  = reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3);
                var data    = reader.IsDBNull(4) ? (DateTime?)null : reader.GetDateTime(4);
                var xmlAut  = reader.IsDBNull(5) ? null : reader.GetString(5);
                var xmlCanc = reader.IsDBNull(6) ? null : reader.GetString(6);

                var status = xmlCanc != null ? "Cancelado" : "Autorizado";
                if (db.JaEnviado(chave, status)) continue;

                if (Enviar(url, apiKey, new
                {
                    chave,
                    clienteCnpj   = cnpj,
                    clienteNome   = nome,
                    tipo          = "NFC-e",
                    status,
                    numero,
                    dataEmissao   = data?.ToString("yyyy-MM-dd"),
                    xmlAutorizado = xmlAut,
                    xmlCancelamento = xmlCanc
                }))
                {
                    db.Marcar(chave, status);
                    enviados++;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[XmlSync] NFC-e: {Msg}", ex.Message);
        }
        return enviados;
    }

    // ── NF-e ──────────────────────────────────────────────────────────────────
    private int SincronizarNfe(string connStr, string url, string apiKey, XmlSyncDb db)
    {
        int enviados = 0;
        try
        {
            using var conn = new SqlConnection(connStr);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 60;
            cmd.CommandText = @"
                SELECT n.EMIT_CNPJ, c.EMIT_Nome,
                       n.idNfeXML, n.dataEmissao,
                       n.xmlEmitido, n.xmlCancelamento
                FROM TOTAL_NFE n
                INNER JOIN TOTAL_CONFIG_NFE c ON c.EMIT_CNPJ = n.EMIT_CNPJ
                WHERE n.xmlEmitido IS NOT NULL
                  AND n.idNfeXML IS NOT NULL
                  AND n.dataEmissao >= DATEADD(month, -3, GETDATE())";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var cnpj    = NormCnpj(reader.IsDBNull(0) ? "" : reader.GetString(0));
                var nome    = reader.IsDBNull(1) ? "" : reader.GetString(1);
                var chave   = reader.GetString(2);
                var data    = reader.IsDBNull(3) ? (DateTime?)null : reader.GetDateTime(3);
                var xmlAut  = reader.IsDBNull(4) ? null : reader.GetString(4);
                var xmlCanc = reader.IsDBNull(5) ? null : reader.GetString(5);

                var status = xmlCanc != null ? "Cancelado" : "Autorizado";
                if (db.JaEnviado(chave, status)) continue;

                if (Enviar(url, apiKey, new
                {
                    chave,
                    clienteCnpj   = cnpj,
                    clienteNome   = nome,
                    tipo          = "NF-e",
                    status,
                    numero        = (int?)null,
                    dataEmissao   = data?.ToString("yyyy-MM-dd"),
                    xmlAutorizado = xmlAut,
                    xmlCancelamento = xmlCanc
                }))
                {
                    db.Marcar(chave, status);
                    enviados++;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[XmlSync] NF-e: {Msg}", ex.Message);
        }
        return enviados;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────
    private bool Enviar(string url, string apiKey, object payload)
    {
        try
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/api/xml");
            req.Headers.Add("X-Xml-Api-Key", apiKey);
            req.Content = JsonContent.Create(payload);
            var resp = _http.Send(req);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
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
