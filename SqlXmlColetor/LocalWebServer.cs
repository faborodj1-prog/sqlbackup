using System.Net;
using System.Text;
using System.Text.Json;

namespace SqlXmlColetor;

/// <summary>
/// Painel web local do XML Coletor — http://localhost:5100
/// Serve dados do SQLite local via HttpListener (sem pacotes extras).
/// </summary>
internal sealed partial class LocalWebServer
{
    private readonly ColetorDb      _db;
    private readonly ColetorService _svc;
    private readonly HttpListener   _listener = new();
    public  const    int            Port      = 5100;

    private static readonly JsonSerializerOptions _json =
        new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public LocalWebServer(ColetorDb db, ColetorService svc)
    {
        _db  = db;
        _svc = svc;
        _listener.Prefixes.Add($"http://localhost:{Port}/");
    }

    public void Start()
    {
        try { _listener.Start(); Task.Run(ListenAsync); }
        catch { /* porta em uso */ }
    }

    public void Stop()
    {
        try { _listener.Stop(); } catch { }
    }

    private async Task ListenAsync()
    {
        while (_listener.IsListening)
        {
            try
            {
                var ctx = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleAsync(ctx));
            }
            catch { break; }
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var req  = ctx.Request;
        var resp = ctx.Response;
        resp.Headers["Access-Control-Allow-Origin"] = "*";
        try
        {
            var path = req.Url?.AbsolutePath.TrimEnd('/') ?? "";
            if (path == "" || path == "/")
                await ServeHtml(resp);
            else if (path == "/api/xmls")
                await ServeJson(resp, GetXmls(req.QueryString));
            else if (path.StartsWith("/api/xmls/") && path.EndsWith("/download"))
                await ServeDownload(resp, path[10..^9], req.QueryString["evento"] == "cancelamento");
            else if (path == "/api/clientes")
                await ServeJson(resp, GetClientes());
            else if (path == "/api/busca")
                await ServeJson(resp, GetBusca(req.QueryString["q"]));
            else if (path == "/relatorios")
            {
                resp.ContentType = "text/html; charset=utf-8";
                await Write(resp, RelatoriosHtml);
            }
            else if (path == "/api/relatorio")
                await ServeRelatorio(req, resp);
            else if (path == "/nota")
            {
                var rec = _db.BuscarXml(req.QueryString["chave"] ?? "");
                if (rec == null) { resp.StatusCode = 404; }
                else
                {
                    resp.ContentType = "text/html; charset=utf-8";
                    await Write(resp, NotaViewer.Render(rec));
                }
            }
            else if (path == "/api/emissores")
                await ServeJson(resp, GetEmissores(req.QueryString));
            else if (path == "/api/stats")
                await ServeJson(resp, GetStats());
            else if (path == "/api/pausa" && req.HttpMethod == "GET")
            {
                await _svc.ConsultarPausaAsync();
                await ServeJson(resp, new { pausado = _svc.ColetaPausada });
            }
            else if (path == "/api/pausa" && req.HttpMethod == "POST")
            {
                var erro = await _svc.DefinirPausaAsync(req.QueryString["valor"] == "1");
                await ServeJson(resp, new { ok = erro == null, erro, pausado = _svc.ColetaPausada });
            }
            else if (path == "/api/coletar" && req.HttpMethod == "POST")
            {
                _ = Task.Run(async () => await _svc.ColetarAgora());
                await ServeJson(resp, new { ok = true, msg = "Coleta iniciada." });
            }
            else if (path == "/api/config-local" && req.HttpMethod == "GET")
            {
                await ServeJson(resp, GetConfigLocal());
            }
            else if (path == "/api/config-local" && req.HttpMethod == "PUT")
            {
                using var reader = new System.IO.StreamReader(req.InputStream, req.ContentEncoding);
                var body = await reader.ReadToEndAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                var interval = doc.RootElement.GetProperty("intervalMinutos").GetInt32();
                var cfg = _db.LerConfig();
                _db.SalvarConfig(cfg with { IntervalMinutos = interval });
                _svc.Configurar(interval);
                await ServeJson(resp, new { ok = true });
            }
            else
                resp.StatusCode = 404;
        }
        catch (Exception ex)
        {
            resp.StatusCode = 500;
            await Write(resp, ex.Message);
        }
        finally { resp.Close(); }
    }

    // ── Endpoints ─────────────────────────────────────────────────────────────

    private object GetXmls(System.Collections.Specialized.NameValueCollection q)
    {
        int.TryParse(q["mes"],    out var mes);
        int.TryParse(q["ano"],    out var ano);
        int.TryParse(q["pagina"], out var pagina);   if (pagina < 1) pagina = 1;
        int.TryParse(q["limit"],  out var pageSize); if (pageSize < 1) pageSize = 100;
        var cnpj    = q["cnpj"]    ?? "";
        var tipo    = q["tipo"]    ?? "";
        var status  = q["status"]  ?? "";
        var emissor = q["emissor"] ?? "";
        var busca   = q["q"]       ?? "";
        static string? Dia(string? s) => DateTime.TryParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd") : null;

        var all = _db.BuscarXmls(
            string.IsNullOrEmpty(cnpj)    ? null : cnpj,
            string.IsNullOrEmpty(tipo)    ? null : tipo,
            string.IsNullOrEmpty(status)  ? null : status,
            mes > 0 ? mes : null,
            ano > 0 ? ano : null,
            100_000,
            string.IsNullOrEmpty(emissor) ? null : emissor,
            string.IsNullOrWhiteSpace(busca) ? null : busca,
            coletaIni: Dia(q["coletaDe"]), coletaFim: Dia(q["coletaAte"]),
            arquivo: q["arquivo"], incluirXml: false);

        all = Ordenar(all, q["sort"], q["dir"] == "desc");

        var total   = all.Count;
        var paginas = (int)Math.Ceiling((double)total / pageSize);
        var page    = all.Skip((pagina - 1) * pageSize).Take(pageSize)
                        .Select(MapXml).ToList();

        return new { total, paginas, pagina, items = page };
    }

    // Ordenação por coluna (A-Z / Z-A, sem diferenciar acento e caixa). Estável: empates mantêm a ordem por data.
    private static List<XmlRecord> Ordenar(List<XmlRecord> lista, string? coluna, bool desc)
    {
        var ci  = Fmt_Br.CompareInfo;
        var cmp = Comparer<string>.Create((a, b) => ci.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace));
        static string Emi(XmlRecord x) => x.Chave.Length >= 20 ? x.Chave[6..20] : x.ClienteCNPJ;
        static long NumSerie(XmlRecord x) => x.Chave.Length >= 34 && long.TryParse(x.Chave[22..34], out var v) ? v : 0;

        IOrderedEnumerable<XmlRecord>? o = coluna switch
        {
            "data"    => Ord(lista, x => x.DataEmissao ?? "", cmp, desc),
            "tipo"    => Ord(lista, x => x.Tipo, cmp, desc),
            "numero"  => desc ? lista.OrderByDescending(NumSerie) : lista.OrderBy(NumSerie),
            "chave"   => Ord(lista, x => x.Chave, cmp, desc),
            "emicnpj" => Ord(lista, Emi, cmp, desc),
            "emissor" => Ord(lista, x => !string.IsNullOrEmpty(x.EmissorNome) ? x.EmissorNome : x.ClienteNome, cmp, desc),
            "status"  => Ord(lista, x => x.Status, cmp, desc),
            "coletado"=> Ord(lista, x => x.XmlBaixadoEm ?? "", StringComparer.Ordinal, desc),
            "valor"   => desc ? lista.OrderByDescending(x => x.Valor ?? decimal.MinValue) : lista.OrderBy(x => x.Valor ?? decimal.MaxValue),
            _         => null,
        };
        return o?.ToList() ?? lista;
    }

    private static IOrderedEnumerable<XmlRecord> Ord(List<XmlRecord> l, Func<XmlRecord, string> k, IComparer<string> c, bool desc) =>
        desc ? l.OrderByDescending(k, c) : l.OrderBy(k, c);

    private static readonly System.Globalization.CultureInfo Fmt_Br = new("pt-BR");

    private static object MapXml(XmlRecord x) => new
    {
        chave       = x.Chave,
        clienteCNPJ = x.ClienteCNPJ,
        clienteNome = x.ClienteNome,
        emissorCNPJ = x.Chave.Length >= 20 ? x.Chave[6..20] : x.ClienteCNPJ,
        emissorNome = x.EmissorNome,
        tipo        = x.Tipo,
        status      = x.Status,
        numero      = x.Numero,
        dataEmissao = x.DataEmissao,
        valor       = x.Valor,
        coletadoEm  = x.XmlBaixadoEm,   // quando o ARQUIVO xml foi baixado para esta máquina (null = ainda sem o arquivo)
        temXml      = x.XmlAutorizado != null || x.XmlCancelamento != null,
        temCancelamento = !string.IsNullOrEmpty(x.XmlCancelamento),
    };

    private object GetEmissores(System.Collections.Specialized.NameValueCollection q)
    {
        var cnpj = q["cnpj"] ?? "";
        return _db.BuscarEmissores(string.IsNullOrEmpty(cnpj) ? null : cnpj)
                  .Select(e => new { cnpj = e.CNPJ, nome = e.Nome, qtd = e.Qtd })
                  .ToList();
    }

    private object GetClientes()
    {
        return _db.ListarClientes()
            .Select(c => new { cnpj = c.CNPJ, nome = c.Nome, qtd = c.QtdXmls });
    }

    private object GetConfigLocal()
    {
        var cfg = _db.LerConfig();
        return new
        {
            intervalMinutos = cfg.IntervalMinutos,
            ultimaColeta    = _svc.UltimaColeta  == DateTime.MinValue ? (string?)null : _svc.UltimaColeta.ToString("s"),
            proximaColeta   = _svc.ProximaColeta == DateTime.MinValue ? (string?)null : _svc.ProximaColeta.ToString("s"),
            ultimoStatus    = _svc.UltimoStatus,
            pausado         = _svc.ColetaPausada,
        };
    }

    private object GetStats()
    {
        var all = _db.BuscarXmls(null, null, null, null, null, 1_000_000);
        return new
        {
            total       = all.Count,
            nfe         = all.Count(x => x.Tipo == "NF-e"),
            nfce        = all.Count(x => x.Tipo == "NFC-e"),
            autorizados = all.Count(x => x.Status == "Autorizado"),
            cancelados  = all.Count(x => x.Status == "Cancelado"),
        };
    }

    private async Task ServeDownload(HttpListenerResponse resp, string chave, bool cancelamento = false)
    {
        chave = Uri.UnescapeDataString(chave);
        var rec = _db.BuscarXml(chave);
        if (rec == null) { resp.StatusCode = 404; return; }

        // Padrão: XML da nota (autorizado). Com ?evento=cancelamento: XML do evento de cancelamento.
        var xml = cancelamento
            ? rec.XmlCancelamento
            : (rec.XmlAutorizado ?? rec.XmlCancelamento);

        // Fallback: busca no disco
        if (string.IsNullOrEmpty(xml))
        {
            var cfg = _db.LerConfig();
            if (!string.IsNullOrEmpty(cfg.PastaDestino))
            {
                var files = Directory.GetFiles(cfg.PastaDestino, chave + (cancelamento ? "-cancelamento" : "") + ".xml",
                                               SearchOption.AllDirectories);
                if (files.Length > 0)
                    xml = File.ReadAllText(files[0], Encoding.UTF8);
            }
        }

        if (string.IsNullOrEmpty(xml)) { resp.StatusCode = 404; return; }

        resp.ContentType = "application/xml; charset=utf-8";
        resp.Headers["Content-Disposition"] = $"attachment; filename=\"{chave}{(cancelamento ? "-cancelamento" : "")}.xml\"";
        var bytes = Encoding.UTF8.GetBytes(xml);
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static async Task ServeJson(HttpListenerResponse resp, object data)
    {
        resp.ContentType = "application/json; charset=utf-8";
        var json  = JsonSerializer.Serialize(data, _json);
        await Write(resp, json);
    }

    private static async Task ServeHtml(HttpListenerResponse resp)
    {
        resp.ContentType = "text/html; charset=utf-8";
        await Write(resp, Html);
    }

    private static async Task Write(HttpListenerResponse resp, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
    }

    // ── HTML embutido ─────────────────────────────────────────────────────────
    private static readonly string HtmlBase = @"<!DOCTYPE html>
<html lang='pt-BR'>
<head>
<meta charset='UTF-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'>
<title>XML Coletor</title>
<style>
*{box-sizing:border-box;margin:0;padding:0}
body{font-family:system-ui,sans-serif;background:#0f1117;color:#e2e8f0;min-height:100vh}
header{background:#1e2130;padding:12px 20px;display:flex;align-items:center;justify-content:space-between;border-bottom:1px solid #2d3748}
header h1{font-size:1.1rem;font-weight:600}
header .sub{font-size:.8rem;color:#718096;margin-top:2px}
.hbtn{background:#2d3748;border:none;color:#90cdf4;padding:6px 14px;border-radius:6px;cursor:pointer;font-size:.8rem}
.hbtn:hover{background:#3a4a5e}
.stats{display:flex;gap:10px;padding:12px 20px;flex-wrap:wrap}
.stat{background:#1e2130;border:1px solid #2d3748;border-radius:8px;padding:10px 18px;min-width:110px}
.stat .n{font-size:1.5rem;font-weight:700}
.stat .l{font-size:.72rem;color:#718096;margin-top:1px}
.n.bl{color:#90cdf4}.n.gn{color:#68d391}.n.rd{color:#fc8181}
.filters{display:flex;gap:8px;padding:10px 20px;flex-wrap:wrap;align-items:center;background:#1a1f2e;border-bottom:1px solid #2d3748}
.filters select,.filters input{background:#252d3d;border:1px solid #2d3748;color:#e2e8f0;padding:6px 10px;border-radius:6px;font-size:.85rem}
.filters button{background:#3182ce;color:#fff;border:none;padding:6px 14px;border-radius:6px;cursor:pointer;font-size:.85rem}
.filters button:hover{background:#2b6cb0}
.btn-sec{background:#2d3748!important}
.btn-sec:hover{background:#3a4a5e!important}
.btn-warn{background:#c05621!important}
.btn-col{background:#276749!important;color:#9ae6b4!important;border:none;padding:6px 14px;border-radius:6px;cursor:pointer;font-size:.85rem}
.btn-col:hover{background:#2f855a!important}
.sbar{display:flex;gap:16px;align-items:center;flex-wrap:wrap;padding:8px 20px;background:#12161f;border-bottom:1px solid #2d3748;font-size:.8rem;color:#718096}
.sbar .sv{color:#a0aec0}.sbar label{color:#718096}.sbar input[type=number]{background:#252d3d;border:1px solid #2d3748;color:#e2e8f0;padding:4px 8px;border-radius:4px;width:65px;font-size:.8rem}
.sbar button{background:#2d3748;border:none;color:#90cdf4;padding:4px 10px;border-radius:4px;cursor:pointer;font-size:.78rem}
.sbar button:hover{background:#3a4a5e}.sbar .sep{opacity:.3}
.tbl-wrap{overflow-x:auto}
table{width:100%;min-width:1640px;border-collapse:collapse;table-layout:fixed}
thead{background:#1e2130;position:sticky;top:0;z-index:1}
th.ord{cursor:pointer;user-select:none}th.ord:hover{color:#90cdf4}th.ord i{font-style:normal;margin-left:4px;color:#63b3ed}
th{overflow:hidden;text-overflow:ellipsis;padding:10px 12px;text-align:left;font-size:.78rem;color:#718096;font-weight:500;border-bottom:1px solid #2d3748;white-space:nowrap}
td{padding:9px 12px;font-size:.85rem;border-bottom:1px solid #1a1f2e;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
tr:hover td{background:#1e2130}
.badge{display:inline-block;padding:2px 8px;border-radius:999px;font-size:.72rem;font-weight:500}
.ba{background:#22543d;color:#68d391}.bc{background:#742a2a;color:#fc8181}.bp{background:#744210;color:#fbd38d}.bi{background:#44337a;color:#d6bcfa}
.bnfe{background:#2a4365;color:#63b3ed}.bnfce{background:#276749;color:#9ae6b4}
.btn-dl{background:none;border:1px solid #2d3748;color:#718096;padding:3px 8px;border-radius:4px;cursor:pointer;font-size:.75rem}
.btn-dl:hover{border-color:#63b3ed;color:#63b3ed}
.btn-dl:disabled{opacity:.3;cursor:not-allowed}
.pag{display:flex;gap:6px;padding:12px 20px;align-items:center;justify-content:flex-end}
.pag button{background:#252d3d;border:1px solid #2d3748;color:#e2e8f0;padding:5px 10px;border-radius:4px;cursor:pointer;font-size:.8rem}
.pag button:disabled{opacity:.4;cursor:not-allowed}
.pag .info{font-size:.8rem;color:#718096}
.empty{text-align:center;padding:40px;color:#718096}
</style>
</head>
<body>
<header>
  <div>
    <h1>&#128196; XML Coletor</h1>
    <div class='sub'>Painel de Documentos Fiscais &mdash; localhost</div>
  </div>
  <div style='display:flex;gap:8px'>
    <a class='hbtn' href='/relatorios' style='text-decoration:none'>&#128202; Relat&#243;rios</a>
    <button class='hbtn' onclick='atualizar()'>&#8635; Atualizar</button>
  </div>
</header>

<div class='sbar'>
  <span>&#128337; <b>&#218;ltima coleta:</b> <span id='sl-ultima' class='sv'>&#8212;</span></span>
  <span class='sep'>|</span>
  <span><b>Pr&#243;xima:</b> <span id='sl-proxima' class='sv'>&#8212;</span></span>
  <span class='sep'>|</span>
  <span id='sl-status' class='sv'>&#8212;</span>
  <span style='flex:1'></span>
  <label>Intervalo do Coletor (min):</label>
  <input type='number' id='cfgInterval' min='1' max='1440' value='30'>
  <button onclick='salvarConfigLocal()'>&#128190; Salvar</button>
  <span id='cfgMsg' style='color:#68d391;display:none'>Salvo!</span>
</div>
<div id='bannerPausa' style='display:none;background:#7b341e;color:#feebc8;padding:8px 18px;font-size:.88rem'>
  &#9208; <b>Coleta de XML PAUSADA</b> &mdash; os Workers de todos os clientes est&#227;o parados (os documentos continuam no ERP e ser&#227;o capturados quando voc&#234; liberar).
</div>
<div class='stats'>
  <div class='stat'><div class='n' id='st-tot'>&#8212;</div><div class='l'>Total</div></div>
  <div class='stat'><div class='n bl' id='st-nfe'>&#8212;</div><div class='l'>NF-e</div></div>
  <div class='stat'><div class='n gn' id='st-nfce'>&#8212;</div><div class='l'>NFC-e</div></div>
  <div class='stat'><div class='n gn' id='st-aut'>&#8212;</div><div class='l'>Autorizados</div></div>
  <div class='stat'><div class='n rd' id='st-canc'>&#8212;</div><div class='l'>Cancelados</div></div>
</div>

<div class='filters'>
  <input type='search' id='fBusca' placeholder='&#128269; Pesquisar cliente ou emissor (nome ou CNPJ)' style='min-width:320px'>
  <select id='fCli'><option value=''>Todos os clientes</option></select>
  <select id='fEmissor' style='min-width:160px'><option value=''>Todos os emissores</option></select>
  <span id='chipEmi' style='font-size:.78rem;color:#9ae6b4'></span>
  <select id='fTipo'><option value=''>Tipo</option><option>NF-e</option><option>NFC-e</option></select>
  <select id='fSts'><option value=''>Status</option><option>Autorizado</option><option>Cancelado</option><option>Pendente</option><option>Inutilizada</option></select>
  <select id='fMes'><option value=''>M&#234;s</option>
    <option value='1'>Jan</option><option value='2'>Fev</option><option value='3'>Mar</option>
    <option value='4'>Abr</option><option value='5'>Mai</option><option value='6'>Jun</option>
    <option value='7'>Jul</option><option value='8'>Ago</option><option value='9'>Set</option>
    <option value='10'>Out</option><option value='11'>Nov</option><option value='12'>Dez</option>
  </select>
  <input type='number' id='fAno' placeholder='Ano' style='width:80px'>
  <select id='fArq' title='Documentos com ou sem o arquivo xml baixado'><option value=''>Arquivo XML</option><option value='com'>Baixado</option><option value='sem'>Sem arquivo</option></select>
  <span style='font-size:.78rem;color:#a0aec0'>XML baixado de</span>
  <input type='date' id='fColDe' title='Data em que o arquivo XML foi baixado (inicial)'>
  <span style='font-size:.78rem;color:#a0aec0'>at&#233;</span>
  <input type='date' id='fColAte' title='Data em que o arquivo XML foi baixado (final)'>
  <button onclick='buscar(1)'>Filtrar</button>
  <button class='btn-sec' onclick='limparFiltros()'>Limpar</button>
  <button class='btn-col' id='btnColetar' onclick='coletar()'>&#8659; Coletar Agora</button>
  <button class='btn-sec' id='btnPausa' onclick='alternarPausa()' title='Pausa/libera a coleta de XML nos Workers de todos os clientes'>&#9208; Pausar coleta</button>
  <span id='msgColetar' style='font-size:.8rem;color:#68d391;display:none'>Coletando...</span>
</div>

<div class='tbl-wrap'>
<table>
  <colgroup>
    <col style='width:92px'><col style='width:72px'><col style='width:104px'><col style='width:330px'>
    <col style='width:150px'><col><col style='width:104px'><col style='width:120px'><col style='width:140px'><col style='width:230px'>
  </colgroup>
  <thead><tr>
    <th class='ord' data-c='data'    style='white-space:nowrap'>Data<i></i></th>
    <th class='ord' data-c='tipo'>Tipo<i></i></th>
    <th class='ord' data-c='numero'  style='text-align:right'>N&#186; / S&#233;rie<i></i></th>
    <th class='ord' data-c='chave'>Chave<i></i></th>
    <th class='ord' data-c='emicnpj' style='white-space:nowrap'>Emissor CNPJ<i></i></th>
    <th class='ord' data-c='emissor'>Emissor<i></i></th>
    <th class='ord' data-c='status'>Status<i></i></th>
    <th class='ord' data-c='valor'   style='text-align:right;white-space:nowrap'>Valor<i></i></th>
    <th class='ord' data-c='coletado' style='white-space:nowrap'>XML baixado em<i></i></th>
    <th></th>
  </tr></thead>
  <tbody id='tb'></tbody>
</table>
</div>
<div id='empty' class='empty' style='display:none'>Nenhum documento encontrado.</div>
<div class='pag' id='pag'></div>

<script>
const B = 'http://localhost:5100';
let _p = 1, _pp = 1, _sort = '', _dir = 'asc';

const fmtCnpj = s => s && s.length === 14
  ? s.replace(/(\d{2})(\d{3})(\d{3})(\d{4})(\d{2})/, '$1.$2.$3/$4-$5') : (s || '&#8212;');
const fmtDataHora = s => {
  if (!s) return '&#8212;';
  const d = new Date(s);
  return isNaN(d.getTime()) ? s : d.toLocaleDateString('pt-BR') + ' ' + d.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
};
const fmtData = s => {
  if (!s) return '&#8212;';
  const d = new Date(s.includes('T') ? s : s + 'T00:00:00');
  return isNaN(d.getTime()) ? s : d.toLocaleDateString('pt-BR');
};
const fmtValor = v => v != null
  ? 'R$ ' + Number(v).toLocaleString('pt-BR', {minimumFractionDigits:2, maximumFractionDigits:2})
  : '&#8212;';
const fmtChave = c => c ? `<span style='font-family:monospace;font-size:.68rem;letter-spacing:-.2px'>${c}</span>` : '&#8212;';
const numSerie = c => {
  if (!c || c.length < 34) return '&#8212;';
  const serie = parseInt(c.substring(22,25),10);
  const num   = parseInt(c.substring(25,34),10);
  return `${num}<small style='color:#888;margin-left:3px'>s.${String(serie).padStart(3,'0')}</small>`;
};

/*%%JSBUSCA%%*/

const busca = criarBusca({
  input: 'fBusca', cli: 'fCli', chip: 'chipEmi', esconderUnico: true,
  emis: [{ id: 'fEmissor' }],
  onChange: () => buscar(1)
});
async function carregarClientes() { try { await busca.carregar(); } catch {} }

async function carregarStats() {
  try {
    const d = await (await fetch(`${B}/api/stats`)).json();
    document.getElementById('st-tot').textContent  = d.total.toLocaleString('pt-BR');
    document.getElementById('st-nfe').textContent  = d.nfe.toLocaleString('pt-BR');
    document.getElementById('st-nfce').textContent = d.nfce.toLocaleString('pt-BR');
    document.getElementById('st-aut').textContent  = d.autorizados.toLocaleString('pt-BR');
    document.getElementById('st-canc').textContent = d.cancelados.toLocaleString('pt-BR');
  } catch {}
}

async function buscar(pag) {
  _p = pag || 1;
  const p = new URLSearchParams({ pagina: _p, limit: 100 });
  const sel     = busca.selecao();
  const cnpj    = sel.cliente;
  const emissor = sel.emissores[0] || '';
  if (sel.q) p.set('q', sel.q);
  const tipo    = document.getElementById('fTipo').value;
  const sts     = document.getElementById('fSts').value;
  const mes     = document.getElementById('fMes').value;
  const ano     = document.getElementById('fAno').value;
  if (cnpj)    p.set('cnpj', cnpj);
  if (emissor) p.set('emissor', emissor);
  if (tipo)    p.set('tipo', tipo);
  if (sts)     p.set('status', sts);
  if (mes)     p.set('mes', mes);
  if (ano)     p.set('ano', ano);
  const cDe = document.getElementById('fColDe').value, cAte = document.getElementById('fColAte').value;
  if (cDe)     p.set('coletaDe', cDe);
  if (cAte)    p.set('coletaAte', cAte);
  const arq = document.getElementById('fArq').value;
  if (arq)     p.set('arquivo', arq);
  if (_sort)   { p.set('sort', _sort); p.set('dir', _dir); }
  try {
    const d = await (await fetch(`${B}/api/xmls?` + p)).json();
    _pp = d.paginas || 1;
    renderTabela(d.items || []);
    renderPag(d.total);
  } catch (e) {
    document.getElementById('tb').innerHTML = '';
    document.getElementById('empty').style.display = '';
    document.getElementById('empty').textContent = 'Erro ao carregar: ' + e.message;
  }
}

function renderTabela(items) {
  const tb = document.getElementById('tb');
  const em = document.getElementById('empty');
  tb.innerHTML = '';
  if (!items.length) { em.style.display = ''; return; }
  em.style.display = 'none';
  items.forEach(x => {
    const emissor = x.emissorCNPJ || x.clienteCNPJ;
    const tr = document.createElement('tr');
    tr.innerHTML = `
      <td style='white-space:nowrap'>${fmtData(x.dataEmissao)}</td>
      <td><span class='badge ${x.tipo === 'NF-e' ? 'bnfe' : 'bnfce'}'>${x.tipo}</span></td>
      <td style='text-align:right;white-space:nowrap'>${numSerie(x.chave)}</td>
      <td>${fmtChave(x.chave)}</td>
      <td style='font-family:monospace;font-size:.8rem;white-space:nowrap'>${fmtCnpj(emissor)}</td>
      <td style='overflow:hidden;text-overflow:ellipsis;white-space:nowrap'
          title='${x.emissorNome || x.clienteNome}'>${x.emissorNome || x.clienteNome || '&#8212;'}</td>
      <td><span class='badge ${x.status === 'Autorizado' ? 'ba' : x.status === 'Pendente' ? 'bp' : x.status === 'Inutilizada' ? 'bi' : 'bc'}'>${x.status}</span></td>
      <td style='text-align:right;white-space:nowrap'>${fmtValor(x.valor)}</td>
      <td style='white-space:nowrap;font-size:.8rem'>${x.coletadoEm ? fmtDataHora(x.coletadoEm) : '<span style=color:#fc8181>sem arquivo</span>'}</td>
      <td style='white-space:nowrap'>
        <button class='btn-dl' ${x.temXml ? '' : 'disabled'} onclick='ver(${JSON.stringify(x.chave)})'>&#128065; Ver</button>
        <button class='btn-dl' ${x.temXml ? '' : 'disabled'} onclick='baixar(${JSON.stringify(x.chave)})'>&#8595; XML</button>
        ${x.temCancelamento ? `<button class='btn-dl' onclick='baixar(${JSON.stringify(x.chave)}, true)'>&#8595; Canc.</button>` : ''}</td>
    `;
    tb.appendChild(tr);
  });
}

function renderPag(total) {
  const pg = document.getElementById('pag');
  if (_pp <= 1) { pg.innerHTML = `<span class='info'>${total.toLocaleString('pt-BR')} documentos</span>`; return; }
  pg.innerHTML = `
    <span class='info'>${total.toLocaleString('pt-BR')} docs &mdash; p&#225;gina ${_p} de ${_pp}</span>
    <button onclick='buscar(1)' ${_p===1?'disabled':''}>&#171;</button>
    <button onclick='buscar(${_p-1})' ${_p===1?'disabled':''}>&#8249;</button>
    <button onclick='buscar(${_p+1})' ${_p>=_pp?'disabled':''}>&#8250;</button>
    <button onclick='buscar(${_pp})' ${_p>=_pp?'disabled':''}>&#187;</button>
  `;
}

function ordenar(col) {
  if (_sort === col) _dir = _dir === 'asc' ? 'desc' : 'asc'; else { _sort = col; _dir = 'asc'; }
  document.querySelectorAll('th.ord').forEach(th => { th.querySelector('i').textContent = th.dataset.c === _sort ? (_dir === 'asc' ? '\u25B2' : '\u25BC') : ''; });
  buscar(1);
}
document.querySelectorAll('th.ord').forEach(th => th.addEventListener('click', () => ordenar(th.dataset.c)));
function ver(chave) { window.open(`${B}/nota?chave=${encodeURIComponent(chave)}`, '_blank'); }
function baixar(chave, canc) { window.open(`${B}/api/xmls/${encodeURIComponent(chave)}/download${canc ? '?evento=cancelamento' : ''}`, '_blank'); }
function limparFiltros() {
  ['fTipo','fSts','fMes','fArq'].forEach(id => document.getElementById(id).value = '');
  document.getElementById('fAno').value = '';
  document.getElementById('fColDe').value = ''; document.getElementById('fColAte').value = '';
  busca.limpar();
  buscar(1);
}
async function coletar() {
  const btn = document.getElementById('btnColetar');
  const msg = document.getElementById('msgColetar');
  btn.disabled = true;
  msg.style.display = '';
  try {
    await fetch(`${B}/api/coletar`, { method: 'POST' });
    // Poll a cada 2s até o total parar de crescer (máx 90s)
    let prevTotal = -1, unchanged = 0, tries = 0;
    const poll = setInterval(async () => {
      tries++;
      try {
        const d = await (await fetch(`${B}/api/stats`)).json();
        document.getElementById('st-tot').textContent  = d.total.toLocaleString('pt-BR');
        document.getElementById('st-nfe').textContent  = d.nfe.toLocaleString('pt-BR');
        document.getElementById('st-nfce').textContent = d.nfce.toLocaleString('pt-BR');
        document.getElementById('st-aut').textContent  = d.autorizados.toLocaleString('pt-BR');
        document.getElementById('st-canc').textContent = d.cancelados.toLocaleString('pt-BR');
        if (d.total === prevTotal) unchanged++;
        else { unchanged = 0; prevTotal = d.total; }
      } catch {}
      if (unchanged >= 3 || tries >= 45) {
        clearInterval(poll);
        btn.disabled = false;
        msg.style.display = 'none';
        await buscar(1);
      }
    }, 2000);
  } catch { btn.disabled = false; msg.style.display = 'none'; }
}
async function atualizar() { await Promise.all([carregarStats(), buscar(_p)]); }

const fmtDt = s => {
  if (!s) return '&#8212;';
  const d = new Date(s.includes('T') ? s : s + 'T00:00:00');
  return isNaN(d.getTime()) ? s : d.toLocaleString('pt-BR');
};

async function carregarConfigLocal() {
  try {
    const d = await (await fetch(`${B}/api/config-local`)).json();
    document.getElementById('sl-ultima').textContent   = fmtDt(d.ultimaColeta);
    document.getElementById('sl-proxima').textContent  = fmtDt(d.proximaColeta);
    document.getElementById('sl-status').textContent   = d.ultimoStatus || '&#8212;';
    document.getElementById('cfgInterval').value       = d.intervalMinutos || 30;
    mostrarPausa(d.pausado);
  } catch {}
}

let _pausado = null;
function mostrarPausa(p) {
  _pausado = p;
  const b = document.getElementById('btnPausa');
  document.getElementById('bannerPausa').style.display = p ? '' : 'none';
  if (p === null || p === undefined) { b.innerHTML = '&#9208; Pausar coleta'; return; }
  b.innerHTML = p ? '&#9654; Liberar coleta' : '&#9208; Pausar coleta';
  b.classList.toggle('btn-warn', !!p);
}
async function alternarPausa() {
  const pausar = !_pausado;
  const msg = pausar
    ? 'Pausar a coleta de XML?\n\nOs Workers de TODOS os clientes param no próximo ciclo (até 15 min) e o monitor não apaga nada enquanto estiver pausado. Os documentos continuam no ERP e são capturados quando você liberar.'
    : 'Liberar a coleta de XML? Os Workers retomam no próximo ciclo (até 15 min).';
  if (!confirm(msg)) return;
  const b = document.getElementById('btnPausa'); b.disabled = true;
  try {
    const d = await (await fetch(`${B}/api/pausa?valor=${pausar ? 1 : 0}`, { method: 'POST' })).json();
    if (!d.ok) alert(d.erro || 'Não foi possível alterar a pausa.');
    mostrarPausa(d.pausado);
  } catch { alert('Não foi possível falar com o XML Coletor.'); }
  finally { b.disabled = false; }
}

async function salvarConfigLocal() {
  const interval = parseInt(document.getElementById('cfgInterval').value) || 30;
  try {
    await fetch(`${B}/api/config-local`, {
      method: 'PUT',
      headers: {'Content-Type': 'application/json'},
      body: JSON.stringify({ intervalMinutos: interval })
    });
    const msg = document.getElementById('cfgMsg');
    msg.style.display = '';
    setTimeout(() => msg.style.display = 'none', 2000);
    carregarConfigLocal();
  } catch {}
}

carregarClientes();
carregarConfigLocal();
carregarStats();
buscar(1);
setInterval(() => { carregarStats(); carregarConfigLocal(); }, 30000);
</script>
</body>
</html>";

    private static readonly string Html = HtmlBase.Replace("/*%%JSBUSCA%%*/", JsBusca);
}
