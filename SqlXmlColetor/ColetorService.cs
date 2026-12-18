using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;

namespace SqlXmlColetor;

/// <summary>
/// Serviço de coleta em background: autentica no SqlXmlMonitor, baixa XMLs
/// novos/atualizados e persiste no SQLite local.
/// </summary>
internal sealed class ColetorService : IDisposable
{
    private readonly ColetorDb _db;
    private readonly System.Windows.Forms.Timer _timer;
    private bool _coletando = false;
    private DateTime _ultimaVerifUpdate = DateTime.MinValue;

    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public event Action<string>? StatusChanged;
    public event Action?         ColetaConcluida;

    public DateTime UltimaColeta  { get; private set; } = DateTime.MinValue;
    public DateTime ProximaColeta { get; private set; } = DateTime.MinValue;
    public string   UltimoStatus  { get; private set; } = "Aguardando configuração";
    public int      TotalLocal    { get; private set; }

    public ColetorService(ColetorDb db)
    {
        _db    = db;
        _timer = new System.Windows.Forms.Timer();
        _timer.Tick += (_, _) => _ = ColetarAsync();
    }

    public void Configurar(int intervalMinutos)
    {
        _timer.Interval = intervalMinutos * 60_000;
    }

    public void Iniciar()
    {
        _timer.Start();
        Atualizar("Serviço iniciado.");
        _ = ColetarAsync(); // coleta imediata ao iniciar
    }

    public void Parar() => _timer.Stop();

    public Task ColetarAgora() => ColetarAsync(forcar: true);

    public async Task<int> ColetarClienteAsync(string cnpj, DateTime dataInicio, DateTime dataFim)
    {
        var cfg = _db.LerConfig();
        if (string.IsNullOrWhiteSpace(cfg.MonitorUrl) || string.IsNullOrWhiteSpace(cfg.AdminPassword))
            throw new InvalidOperationException("Configure a URL e o Admin Password do monitor.");

        var url      = cfg.MonitorUrl.TrimEnd('/');
        // Normaliza para dígitos — o monitor armazena CNPJ sem formatação
        var cnpjNorm = new string(cnpj.Where(char.IsDigit).ToArray());
        int total    = 0;

        var meses = new List<(int mes, int ano)>();
        var cur   = new DateTime(dataInicio.Year, dataInicio.Month, 1);
        var fim   = new DateTime(dataFim.Year, dataFim.Month, 1);
        while (cur <= fim) { meses.Add((cur.Month, cur.Year)); cur = cur.AddMonths(1); }

        foreach (var (mes, ano) in meses)
        {
            int pagina = 1;
            while (true)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get,
                    $"{url}/api/xmls?mes={mes}&ano={ano}&pagina={pagina}&cnpj={Uri.EscapeDataString(cnpjNorm)}");
                req.Headers.Add("X-Admin-Password", cfg.AdminPassword);
                var resp = await _http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) break;

                var body = await resp.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                var root    = doc.RootElement;
                var items   = root.TryGetProperty("items",   out var ip) ? ip.EnumerateArray().ToList() : new List<System.Text.Json.JsonElement>();
                var paginas = root.TryGetProperty("paginas", out var pp) ? pp.GetInt32() : 1;

                foreach (var item in items)
                {
                    var itemCnpj = item.TryGetString("ClienteCNPJ") ?? item.TryGetString("clienteCNPJ") ?? "";
                    // Compara ambos normalizados (dígitos) — o monitor armazena sem formatação
                    var itemCnpjNorm = new string(itemCnpj.Where(char.IsDigit).ToArray());
                    if (!string.Equals(itemCnpjNorm, cnpjNorm, StringComparison.Ordinal)) continue;

                    var chave = item.TryGetString("Chave") ?? item.TryGetString("chave");
                    if (string.IsNullOrEmpty(chave)) continue;

                    var statusRemoto = item.TryGetString("Status") ?? item.TryGetString("status") ?? "Autorizado";
                    var local = _db.BuscarXml(chave);
                    if (local != null && local.Status == statusRemoto &&
                        !string.IsNullOrEmpty(local.XmlAutorizado ?? local.XmlCancelamento)) continue;

                    var rec = new XmlRecord(
                        chave, itemCnpj,
                        item.TryGetString("ClienteNome")    ?? item.TryGetString("clienteNome")    ?? "",
                        item.TryGetString("Tipo")           ?? item.TryGetString("tipo")           ?? "NFC-e",
                        statusRemoto,
                        item.TryGetInt("Numero")            ?? item.TryGetInt("numero"),
                        item.TryGetString("DataEmissao")    ?? item.TryGetString("dataEmissao"),
                        item.TryGetString("XmlAutorizado")  ?? item.TryGetString("xmlAutorizado"),
                        item.TryGetString("XmlCancelamento")  ?? item.TryGetString("xmlCancelamento"),
                        DateTime.Now.ToString("s"),
                        DateTime.Now.ToString("s"),
                        EmissorNome: item.TryGetString("EmissorNome") ?? item.TryGetString("emissorNome") ?? "");
                    _db.UpsertXml(rec);
                    SalvarXmlEmDisco(cfg.PastaDestino, rec);
                    total++;
                }

                if (pagina >= paginas) break;
                pagina++;
            }
        }

        TotalLocal = _db.ContarXmls();
        return total;
    }

    private void Atualizar(string status)
    {
        UltimoStatus = status;
        StatusChanged?.Invoke(status);
    }

    private async Task ColetarAsync(bool forcar = false)
    {
        if (_coletando && !forcar) return;
        _coletando = true;

        var cfg = _db.LerConfig();
        if (string.IsNullOrWhiteSpace(cfg.MonitorUrl) ||
            string.IsNullOrWhiteSpace(cfg.AdminPassword))
        {
            Atualizar("Configure a URL e o Admin Password do monitor.");
            _coletando = false;
            return;
        }

        // Reajusta o timer se o intervalo mudou
        var interval = cfg.IntervalMinutos > 0 ? cfg.IntervalMinutos : 30;
        if (_timer.Interval != interval * 60_000)
            _timer.Interval = interval * 60_000;

        try
        {
            Atualizar("Coletando XMLs...");
            var total = await ColetarXmlsAsync(cfg);

            _db.AtualizarContadores();
            TotalLocal    = _db.ContarXmls();
            UltimaColeta  = DateTime.Now;
            ProximaColeta = DateTime.Now.AddMinutes(interval);

            // Atualiza RetencaoDias no Render via /api/xml/config
            if (cfg.RetencaoDias > 0)
                await AtualizarRetencaoRenderAsync(cfg);

            Atualizar($"OK — {total} XMLs coletados | Total local: {TotalLocal}");
            ColetaConcluida?.Invoke();

            // Verifica atualização 1× por dia
            if (DateTime.Now - _ultimaVerifUpdate > TimeSpan.FromHours(24))
            {
                _ultimaVerifUpdate = DateTime.Now;
                _ = VerificarAtualizacaoAsync(cfg);
            }
        }
        catch (Exception ex)
        {
            Atualizar($"Erro: {ex.Message}");
        }
        finally
        {
            _coletando = false;
        }
    }

    private async Task<int> ColetarXmlsAsync(ConfigRecord cfg)
    {
        var url   = cfg.MonitorUrl.TrimEnd('/');
        var hoje  = DateTime.Now;
        int total = 0;

        // Período configurável: DataInicio → DataFim (vazio = hoje)
        DateTime dataInicio = string.IsNullOrWhiteSpace(cfg.DataInicio) || !DateTime.TryParse(cfg.DataInicio, out var di)
            ? hoje.AddMonths(-3) : di;
        DateTime dataFim    = string.IsNullOrWhiteSpace(cfg.DataFim)    || !DateTime.TryParse(cfg.DataFim,    out var df)
            ? hoje : df;

        // Percorre mês a mês
        var meses = new List<(int mes, int ano)>();
        var cur   = new DateTime(dataInicio.Year, dataInicio.Month, 1);
        var fim   = new DateTime(dataFim.Year, dataFim.Month, 1);
        while (cur <= fim) { meses.Add((cur.Month, cur.Year)); cur = cur.AddMonths(1); }

        foreach (var (mes, ano) in meses)
        {
            int pagina = 1;
            while (true)
            {
                var query = $"{url}/api/xmls?mes={mes}&ano={ano}&pagina={pagina}";
                using var req = new HttpRequestMessage(HttpMethod.Get, query);
                req.Headers.Add("X-Admin-Password", cfg.AdminPassword);
                var resp = await _http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) break;

                var body = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                var root    = doc.RootElement;
                var items   = root.TryGetProperty("items",   out var ip) ? ip.EnumerateArray().ToList() : new List<JsonElement>();
                var paginas = root.TryGetProperty("paginas", out var pp) ? pp.GetInt32() : 1;

                foreach (var item in items)
                {
                    var chave = item.TryGetString("Chave") ?? item.TryGetString("chave");
                    if (string.IsNullOrEmpty(chave)) continue;

                    var statusRemoto = item.TryGetString("Status") ?? item.TryGetString("status") ?? "Autorizado";
                    var local = _db.BuscarXml(chave);
                    if (local != null && local.Status == statusRemoto &&
                        !string.IsNullOrEmpty(local.XmlAutorizado ?? local.XmlCancelamento)) continue;

                    var xmlAut  = item.TryGetString("XmlAutorizado")   ?? item.TryGetString("xmlAutorizado");
                    var xmlCanc = item.TryGetString("XmlCancelamento") ?? item.TryGetString("xmlCancelamento");

                    var rec = new XmlRecord(
                        chave,
                        item.TryGetString("ClienteCNPJ") ?? item.TryGetString("clienteCNPJ") ?? "",
                        item.TryGetString("ClienteNome") ?? item.TryGetString("clienteNome") ?? "",
                        item.TryGetString("Tipo")        ?? item.TryGetString("tipo")        ?? "NFC-e",
                        statusRemoto,
                        item.TryGetInt("Numero") ?? item.TryGetInt("numero"),
                        item.TryGetString("DataEmissao") ?? item.TryGetString("dataEmissao"),
                        xmlAut,
                        xmlCanc,
                        DateTime.Now.ToString("s"),
                        DateTime.Now.ToString("s"),
                        EmissorNome: item.TryGetString("EmissorNome") ?? item.TryGetString("emissorNome") ?? "");
                    _db.UpsertXml(rec);
                    SalvarXmlEmDisco(cfg.PastaDestino, rec);
                    total++;
                }

                if (pagina >= paginas) break;
                pagina++;
            }
        }
        return total;
    }

    // {PastaDestino}\{ClienteCNPJ}\vendas\{EmissorCNPJ}\Vendas\{MM_AAAA}\{chave}.xml
    // Nota cancelada: {chave}.xml (autorizado) + {chave}-cancelamento.xml (evento).
    // Arquivos são regravados quando o conteúdo muda (Pendente→Autorizado, Autorizado→Cancelado).
    private static void SalvarXmlEmDisco(string pasta, XmlRecord rec)
    {
        if (string.IsNullOrWhiteSpace(pasta)) return;
        var xml = rec.XmlAutorizado ?? rec.XmlCancelamento;
        if (string.IsNullOrWhiteSpace(xml)) return;

        try
        {
            var mesAno = DateTime.TryParse(rec.DataEmissao, out var dt)
                ? $"{dt:MM}_{dt:yyyy}"
                : $"{DateTime.Today:MM}_{DateTime.Today:yyyy}";

            var clienteCnpj   = string.IsNullOrWhiteSpace(rec.ClienteCNPJ) ? "SEM_CNPJ" : NormCnpj(rec.ClienteCNPJ);
            // Extrai CNPJ do emissor da chave (posições 7-20, base 1 = índice 6, length 14)
            var emissorCnpj   = rec.Chave.Length >= 20 ? rec.Chave.Substring(6, 14) : clienteCnpj;

            var dir  = Path.Combine(pasta, clienteCnpj, "vendas", emissorCnpj, "Vendas", mesAno);
            Directory.CreateDirectory(dir);

            GravarSeMudou(Path.Combine(dir, rec.Chave + ".xml"), xml);
            if (!string.IsNullOrWhiteSpace(rec.XmlCancelamento) && rec.XmlAutorizado != null)
                GravarSeMudou(Path.Combine(dir, rec.Chave + "-cancelamento.xml"), rec.XmlCancelamento);
        }
        catch { /* ignora — não crítico */ }
    }

    private static void GravarSeMudou(string path, string conteudo)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(conteudo);
        if (File.Exists(path) && new FileInfo(path).Length == bytes.Length) return;
        File.WriteAllBytes(path, bytes);
    }

    private static string NormCnpj(string s) => new string(s.Where(char.IsDigit).ToArray());

    private async Task AtualizarRetencaoRenderAsync(ConfigRecord cfg)
    {
        try
        {
            var url = cfg.MonitorUrl.TrimEnd('/');
            using var req = new HttpRequestMessage(HttpMethod.Put, $"{url}/api/xml/config");
            req.Headers.Add("X-Admin-Password", cfg.AdminPassword);
            req.Content = JsonContent.Create(new { xmlSyncIntervalMinutos = 15, retencaoDias = cfg.RetencaoDias });
            await _http.SendAsync(req);
        }
        catch { }
    }

    // ── Auto-update ───────────────────────────────────────────────────────────

    private static string LerVersaoLocal()
    {
        var versionFile = Path.Combine(AppContext.BaseDirectory, "version.txt");
        return File.Exists(versionFile) ? File.ReadAllText(versionFile).Trim() : "0.0.0.0";
    }

    private async Task VerificarAtualizacaoAsync(ConfigRecord cfg)
    {
        try
        {
            var versaoLocal = LerVersaoLocal();
            // Usa o SqlBackupMonitor (já existente) — não o SqlXmlMonitor
            var url  = cfg.MonitorUrl.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(url)) return;
            var resp = await _http.GetAsync($"{url}/api/versao-coletor");
            if (!resp.IsSuccessStatusCode) return;

            var body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var versaoRemota = doc.RootElement.TryGetString("versao");
            var updateUrl    = doc.RootElement.TryGetString("url");

            if (string.IsNullOrEmpty(versaoRemota) || string.IsNullOrEmpty(updateUrl)) return;
            if (versaoRemota == versaoLocal) return;

            Atualizar($"Atualização {versaoRemota} disponível. Baixando...");
            await BaixarEAplicarUpdateAsync(updateUrl);
        }
        catch { /* ignora — não crítico */ }
    }

    private async Task BaixarEAplicarUpdateAsync(string url)
    {
        var exeDir    = AppContext.BaseDirectory;
        var updateDir = Path.Combine(exeDir, "update");
        Directory.CreateDirectory(updateDir);
        var zipPath = Path.Combine(updateDir, "sqlxmlcoletor_update.zip");

        // Baixa o ZIP
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode) return;
        using (var fs = File.Create(zipPath))
            await resp.Content.CopyToAsync(fs);

        // Extrai (sobrescreve)
        ZipFile.ExtractToDirectory(zipPath, updateDir, overwriteFiles: true);
        File.Delete(zipPath);

        // Proteção: o pacote do Coletor TEM que conter o próprio exe. Se as URLs do monitor estiverem trocadas
        // (UPDATE_COLETOR_URL apontando para o ZIP do SqlBackup), aborta sem mexer na instalação.
        if (!File.Exists(Path.Combine(updateDir, "SqlXmlColetor.exe")))
        {
            try { Directory.Delete(updateDir, true); } catch { }
            return;
        }

        // Executa updater.ps1 — ele para o processo e reinicia
        var updaterPath = Path.Combine(exeDir, "updater.ps1");
        if (!File.Exists(updaterPath)) return;

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName        = "powershell.exe",
            Arguments       = $"-ExecutionPolicy Bypass -File \"{updaterPath}\"",
            UseShellExecute = false,
            CreateNoWindow  = true,
        };
        System.Diagnostics.Process.Start(psi);
        // O updater encerra e reinicia este processo
    }

    public async Task<bool> TestarConexaoAsync(string url, string adminPw)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{url.TrimEnd('/')}/api/xmls?pagina=1&mes=1&ano=2020");
            if (!string.IsNullOrEmpty(adminPw))
                req.Headers.Add("X-Admin-Password", adminPw);
            var resp = await _http.SendAsync(req);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public async Task<List<(string Cnpj, string Nome)>> BuscarClientesMonitorAsync(string url, string adminPw)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{url.TrimEnd('/')}/api/xml/clientes");
            if (!string.IsNullOrEmpty(adminPw))
                req.Headers.Add("X-Admin-Password", adminPw);
            var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return [];
            var json = await resp.Content.ReadAsStringAsync();
            using var doc  = System.Text.Json.JsonDocument.Parse(json);
            var list = new List<(string, string)>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var cnpj = item.TryGetString("cnpj") ?? "";
                var nome = item.TryGetString("nome") ?? "";
                if (!string.IsNullOrEmpty(cnpj))
                    list.Add((cnpj, nome));
            }
            return list;
        }
        catch { return []; }
    }

    public void Dispose() => _timer.Dispose();
}

// Extension helpers para JsonElement
internal static class JsonEx
{
    public static string? TryGetString(this JsonElement e, string key) =>
        e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    public static int? TryGetInt(this JsonElement e, string key) =>
        e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : null;
}
