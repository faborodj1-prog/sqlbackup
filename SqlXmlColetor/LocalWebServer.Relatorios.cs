using System.Globalization;
using System.Net;
using System.Text;
using SqlXmlColetor.Relatorios;

namespace SqlXmlColetor;

// Pesquisa inteligente (cliente/emissor) + página e endpoints de Relatórios do painel local.
internal sealed partial class LocalWebServer
{
    // ── Endpoints ─────────────────────────────────────────────────────────────
    private object GetBusca(string? q) =>
        _db.ListarClientesComEmissores(q).Select(c => new
        {
            cnpj = c.CNPJ, nome = c.Nome, qtd = c.Qtd,
            emissores = c.Emissores.Select(e => new { cnpj = e.CNPJ, nome = e.Nome, qtd = e.Qtd, qtdNfce = e.QtdNfce, qtdNfe = e.QtdNfe }),
        }).ToList();

    private async Task ServeRelatorio(HttpListenerRequest req, HttpListenerResponse resp)
    {
        var q = req.QueryString;
        DateTime Data(string? s, DateTime padrao) =>
            DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : padrao;
        int? N(string k) => int.TryParse(q[k], out var v) && v > 0 ? v : null;

        var hoje = DateTime.Today;
        var ini  = Data(q["ini"], new DateTime(hoje.Year, hoje.Month, 1));
        var fim  = Data(q["fim"], hoje);
        if (fim < ini) (ini, fim) = (fim, ini);

        var modelo = q["modelo"] is "NFC-e" or "NF-e" ? q["modelo"]! : "";
        var f = new RelFiltro(ini, fim,
            string.IsNullOrWhiteSpace(q["cliente"]) ? null : ColetorDb.Digitos(q["cliente"]),
            q["q"], modelo,
            N("nfceDe"), N("nfceAte"), q["emitNfce"],
            N("nfeDe"),  N("nfeAte"),  q["emitNfe"],
            q["dest"], q["tipo"] ?? "analitico");

        var rel = RelatorioBuilder.Gerar(_db, f);
        var formato = (q["formato"] ?? "html").ToLowerInvariant();
        var nome = $"Relatorio_{f.Tipo}_{ini:yyyyMMdd}_{fim:yyyyMMdd}";

        if (formato is "pdf" or "xlsx")
        {
            // Gera ANTES de montar os cabeçalhos: se falhar, devolve o erro em texto (e não um 500 vazio "application/pdf")
            byte[] bytes;
            try { bytes = formato == "pdf" ? RenderPdf.Gerar(rel) : RenderXlsx.Gerar(rel); }
            catch (Exception ex)
            {
                resp.StatusCode = 500;
                resp.ContentType = "text/plain; charset=utf-8";
                await Write(resp, "Erro ao gerar " + formato.ToUpperInvariant() + ": " + ex);
                return;
            }
            resp.ContentType = formato == "pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            resp.Headers["Content-Disposition"] = $"attachment; filename=\"{nome}.{formato}\"";
            await WriteBytes(resp, bytes);
        }
        else
        {
            resp.ContentType = "text/html; charset=utf-8";
            // query dos filtros (sem formato/print/barra) para os botões PDF/Excel da barra
            var filtros = string.Join("&", q.AllKeys.Where(k => k != null && k is not ("formato" or "print" or "barra"))
                                                   .Select(k => $"{Uri.EscapeDataString(k!)}={Uri.EscapeDataString(q[k] ?? "")}"));
            await Write(resp, RenderHtml.Gerar(rel, barra: q["barra"] != "0", autoImprimir: q["print"] == "1", queryFormatos: WebUtility.HtmlEncode(filtros)));
        }
    }

    private static async Task WriteBytes(HttpListenerResponse resp, byte[] bytes)
    {
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
    }

    // ── JS compartilhado: pesquisa de cliente/emissor ─────────────────────────
    // Cliente com UM só emissor: o emissor já vem selecionado (e o filtro some / vira etiqueta).
    // Pesquisa por emissor: reduz a lista ao(s) emissor(es) encontrado(s) dentro do cliente.
    private const string JsBusca = """
function criarBusca(o) {
  const $ = id => document.getElementById(id);
  let todos = [], atual = [], timer = null, manualCli = '', manualEmi = {};
  const fm = s => (s && s.length === 14) ? s.replace(/(\d{2})(\d{3})(\d{3})(\d{4})(\d{2})/, '$1.$2.$3/$4-$5') : (s || '');
  const nomeEmi = (e, c) => e.nome || (c && e.cnpj === c.cnpj ? c.nome : '');
  const rotEmi  = (e, c) => { const n = nomeEmi(e, c); return n ? n + ' (' + fm(e.cnpj) + ')' : fm(e.cnpj); };
  const opt = (v, t) => { const op = document.createElement('option'); op.value = v; op.textContent = t; return op; };

  function emissores() {
    const cli = atual.find(c => c.cnpj === $(o.cli).value);
    const base = cli ? [cli] : atual;
    const totalCli = cli ? ((todos.find(c => c.cnpj === cli.cnpj) || cli).emissores.length) : 0;
    let chip = '';
    (o.emis || []).forEach((cfg, idx) => {
      const sel = $(cfg.id);
      const mapa = new Map();
      base.forEach(c => c.emissores.forEach(e => {
        const qtd = cfg.modelo === 'NFC-e' ? e.qtdNfce : cfg.modelo === 'NF-e' ? e.qtdNfe : e.qtd;
        if (qtd > 0 && !mapa.has(e.cnpj)) mapa.set(e.cnpj, { e, c });
      }));
      const itens = [...mapa.values()].sort((a, b) => rotEmi(a.e, a.c).localeCompare(rotEmi(b.e, b.c), 'pt-BR'));
      const antes = manualEmi[cfg.id] || '';
      sel.innerHTML = '';
      sel.appendChild(opt('', cfg.rotuloTodos || 'Todos os emissores'));
      itens.forEach(({ e, c }) => sel.appendChild(opt(e.cnpj, rotEmi(e, c))));
      const unico = !!cli && itens.length === 1;
      sel.value = itens.some(i => i.e.cnpj === antes) ? antes : (unico ? itens[0].e.cnpj : '');
      if (o.esconderUnico) sel.style.display = unico ? 'none' : '';
      if (unico && idx === 0)
        chip = (totalCli > 1 ? 'Emissor encontrado: ' : 'Emissor único: ') + rotEmi(itens[0].e, itens[0].c);
    });
    if (o.chip) $(o.chip).textContent = chip;
  }

  function montar(lista, q, manter) {
    atual = lista;
    const sc = $(o.cli);
    const antes = manter !== undefined ? manter : manualCli;
    sc.innerHTML = '';
    sc.appendChild(opt('', q ? 'Todos os clientes encontrados (' + lista.length + ')' : 'Todos os clientes'));
    lista.forEach(c => sc.appendChild(opt(c.cnpj, c.nome + ' (' + fm(c.cnpj) + ')')));
    sc.value = lista.some(c => c.cnpj === antes) ? antes : (lista.length === 1 ? lista[0].cnpj : '');
    emissores();
  }

  async function carregar() { todos = await (await fetch('/api/busca')).json(); montar(todos, ''); }
  async function aplicar() {
    const q = $(o.input).value.trim();
    const lista = q ? await (await fetch('/api/busca?q=' + encodeURIComponent(q))).json() : todos;
    montar(lista, q);
    if (o.onChange) o.onChange();
  }
  function limpar() { $(o.input).value = ''; manualCli = ''; manualEmi = {}; montar(todos, '', ''); }
  function selecao() {
    return { cliente: $(o.cli).value, q: $(o.input).value.trim(), emissores: (o.emis || []).map(c => $(c.id).value) };
  }

  $(o.input).addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(aplicar, 300); });
  $(o.input).addEventListener('keydown', e => { if (e.key === 'Enter') { clearTimeout(timer); aplicar(); } });
  // escolher o cliente na lista encerra a pesquisa por texto (a lista volta completa)
  $(o.cli).addEventListener('change', () => { const v = $(o.cli).value; manualCli = v; manualEmi = {}; $(o.input).value = ''; montar(todos, '', v); if (o.onChange) o.onChange(); });
  (o.emis || []).forEach(c => $(c.id).addEventListener('change', () => { manualEmi[c.id] = $(c.id).value; if (o.onChange) o.onChange(); }));
  return { carregar, aplicar, limpar, selecao };
}
""";

    // ── Página de relatórios ──────────────────────────────────────────────────
    private static readonly string RelatoriosHtml = """
<!DOCTYPE html>
<html lang='pt-BR'>
<head>
<meta charset='UTF-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'>
<title>Relatórios — XML Coletor</title>
<style>
*{box-sizing:border-box;margin:0;padding:0}
body{font-family:system-ui,sans-serif;background:#0f1117;color:#e2e8f0;min-height:100vh}
header{background:#1e2130;padding:12px 20px;display:flex;align-items:center;justify-content:space-between;border-bottom:1px solid #2d3748}
header h1{font-size:1.1rem;font-weight:600}header .sub{font-size:.8rem;color:#718096;margin-top:2px}
.hbtn{background:#2d3748;border:none;color:#90cdf4;padding:6px 14px;border-radius:6px;cursor:pointer;font-size:.8rem;text-decoration:none}
.hbtn:hover{background:#3a4a5e}
.painel{width:100%;margin:0;background:#1a1f2e;border-bottom:1px solid #2d3748;overflow:hidden}
.painel h2{background:#3730a3;padding:12px 18px;font-size:1.05rem;text-align:center;letter-spacing:.3px}
.lin{display:grid;grid-template-columns:240px 1fr;align-items:center;border-bottom:1px solid #2d3748}
.lin:nth-child(even){background:#161b28}
.lin>label{padding:10px 14px;text-align:right;color:#a0aec0;font-size:.9rem}
.lin>div{padding:7px 12px;display:flex;gap:10px;align-items:center;flex-wrap:wrap}
input[type=text],input[type=date],input[type=number],input[type=search],select{background:#252d3d;border:1px solid #2d3748;color:#e2e8f0;padding:7px 10px;border-radius:6px;font-size:.88rem}
input[type=number]{width:120px}select{min-width:340px;max-width:100%}
input[type=search]{min-width:380px}
.rd{display:inline-flex;align-items:center;gap:5px;font-size:.88rem;color:#cbd5e0;cursor:pointer}
.rd input{accent-color:#63b3ed}
.chip{font-size:.78rem;color:#9ae6b4}
.acoes{display:flex;gap:10px;padding:14px 18px;justify-content:center;flex-wrap:wrap;background:#12161f}
.acoes button{border:none;border-radius:7px;padding:9px 22px;font-size:.92rem;cursor:pointer;color:#fff}
.b1{background:#3182ce}.b2{background:#2d3748;color:#90cdf4!important}.b3{background:#c53030}.b4{background:#276749}
.acoes button:hover{filter:brightness(1.15)}
.dica{padding:8px 18px;font-size:.78rem;color:#718096;background:#12161f;border-top:1px solid #2d3748}
#vista{position:fixed;inset:0;z-index:50;background:#0f1117;display:none;flex-direction:column}
.vbar{display:flex;align-items:center;gap:10px;padding:8px 16px;background:#1e2130;border-bottom:1px solid #2d3748}
.vbar .tit{flex:1;font-weight:600;font-size:.95rem}
.vbar button{border:none;border-radius:6px;padding:7px 16px;font-size:.85rem;cursor:pointer;color:#fff}
.vbar .fx{background:#4a5568}
#vista iframe{flex:1;width:100%;border:0;background:#fff}
</style>
</head>
<body>
<header>
  <div><h1>&#128196; XML Coletor</h1><div class='sub'>Relatórios contábeis &mdash; a partir dos XMLs coletados</div></div>
  <a class='hbtn' href='/'>&#8592; Documentos</a>
</header>

<div class='painel'>
  <h2>Relatório Contábil</h2>

  <div class='lin'><label>Data:</label><div>
    <input type='date' id='rIni'> <span>a</span> <input type='date' id='rFim'>
    <label class='rd'><input type='radio' name='rPer' value='0' checked> Este mês</label>
    <label class='rd'><input type='radio' name='rPer' value='-1'> Mês anterior</label>
    <label class='rd'><input type='radio' name='rPer' value='1'> Próximo mês</label>
  </div></div>

  <div class='lin'><label>Pesquisar:</label><div>
    <input type='search' id='rBusca' placeholder='Nome ou CNPJ do cliente ou do emissor'>
    <span class='chip' id='rChip'></span>
  </div></div>

  <div class='lin'><label>Cliente:</label><div>
    <select id='rCli'><option value=''>Todos os clientes</option></select>
  </div></div>

  <div class='lin'><label>Destinatário:</label><div>
    <input type='text' id='rDest' style='min-width:380px' placeholder='Nome ou CPF/CNPJ do destinatário da nota (opcional)'>
  </div></div>

  <div class='lin'><label>Documento:</label><div>
    <label class='rd'><input type='radio' name='rDoc' value='NFC-e'> NFC-e</label>
    <label class='rd'><input type='radio' name='rDoc' value='NF-e'> NF-e</label>
    <label class='rd'><input type='radio' name='rDoc' value='' checked> Todos</label>
  </div></div>

  <div class='lin'><label>Intervalo NFC-e:</label><div>
    <input type='number' id='rNfceDe' min='1'> <span>a</span> <input type='number' id='rNfceAte' min='1'>
  </div></div>
  <div class='lin'><label>Emitente NFC-e:</label><div>
    <select id='rEmiNfce'><option value=''>Todos</option></select>
  </div></div>

  <div class='lin'><label>Intervalo NF-e:</label><div>
    <input type='number' id='rNfeDe' min='1'> <span>a</span> <input type='number' id='rNfeAte' min='1'>
  </div></div>
  <div class='lin'><label>Emitente NF-e:</label><div>
    <select id='rEmiNfe'><option value=''>Todos</option></select>
  </div></div>

  <div class='lin'><label>Tipo:</label><div>
    <label class='rd'><input type='radio' name='rTipo' value='analitico' checked> Analítico</label>
    <label class='rd'><input type='radio' name='rTipo' value='sintetico'> Sintético</label>
    <label class='rd'><input type='radio' name='rTipo' value='diaadia'> Dia a Dia</label>
    <label class='rd'><input type='radio' name='rTipo' value='diaadiasintetico'> Dia a Dia Sintético</label>
    <label class='rd'><input type='radio' name='rTipo' value='agrupado'> Agrupado por Item</label>
  </div></div>

  <div class='acoes'>
    <button class='b1' onclick='visualizar()'>&#128065; Visualizar</button>
    <button class='b2' onclick='imprimir()'>&#128424; Imprimir</button>
  </div>
  <div class='dica'>O relatório usa os XMLs já coletados neste computador. Notas canceladas entram nos totais como “Cancelado”; inutilizadas ficam de fora. Cada emitente sai em seção própria.</div>
</div>

<div id='vista'>
  <div class='vbar'>
    <span class='tit' id='vtit'>Relatório</span>
    <button class='b2' style='background:#2d3748;color:#90cdf4' onclick='$("frame").contentWindow.print()'>&#128424; Imprimir</button>
    <button class='b3' style='background:#c53030' onclick='baixar("pdf", this)'>&#11015; Exportar PDF</button>
    <button class='b4' style='background:#276749' onclick='baixar("xlsx", this)'>&#11015; Exportar Excel</button>
    <button class='fx' onclick='fecharVista()'>&#10005; Fechar (Esc)</button>
  </div>
  <iframe id='frame'></iframe>
</div>

<script>
/*%%JSBUSCA%%*/
const $ = id => document.getElementById(id);
const radio = n => (document.querySelector('input[name=' + n + ']:checked') || {}).value || '';
const iso = d => d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0');

function periodo(delta) {
  const h = new Date(), ini = new Date(h.getFullYear(), h.getMonth() + delta, 1), fim = new Date(h.getFullYear(), h.getMonth() + delta + 1, 0);
  $('rIni').value = iso(ini); $('rFim').value = iso(fim);
}
document.querySelectorAll('input[name=rPer]').forEach(r => r.addEventListener('change', () => periodo(parseInt(r.value))));
periodo(0);

const busca = criarBusca({
  input: 'rBusca', cli: 'rCli', chip: 'rChip',
  emis: [{ id: 'rEmiNfce', modelo: 'NFC-e', rotuloTodos: 'Todos' }, { id: 'rEmiNfe', modelo: 'NF-e', rotuloTodos: 'Todos' }]
});
busca.carregar().catch(() => {});

function consulta() {
  const s = busca.selecao(), p = new URLSearchParams();
  p.set('ini', $('rIni').value); p.set('fim', $('rFim').value);
  if (s.cliente) p.set('cliente', s.cliente);
  if (s.q) p.set('q', s.q);
  const m = radio('rDoc'); if (m) p.set('modelo', m);
  p.set('tipo', radio('rTipo'));
  [['rNfceDe', 'nfceDe'], ['rNfceAte', 'nfceAte'], ['rNfeDe', 'nfeDe'], ['rNfeAte', 'nfeAte']].forEach(([i, k]) => { if ($(i).value) p.set(k, $(i).value); });
  if (s.emissores[0]) p.set('emitNfce', s.emissores[0]);
  if (s.emissores[1]) p.set('emitNfe', s.emissores[1]);
  if ($('rDest').value.trim()) p.set('dest', $('rDest').value.trim());
  return p.toString();
}
function visualizar() {
  const t = radio('rTipo');
  $('vtit').textContent = 'Relatório — ' + ({ analitico: 'Analítico', sintetico: 'Sintético', diaadia: 'Dia a Dia', diaadiasintetico: 'Dia a Dia Sintético', agrupado: 'Agrupado por Item' }[t] || '');
  $('vista').style.display = 'flex';
  $('frame').src = '/api/relatorio?' + consulta() + '&formato=html&barra=0';
}
function fecharVista() { $('vista').style.display = 'none'; $('frame').src = 'about:blank'; }
document.addEventListener('keydown', e => { if (e.key === 'Escape' && $('vista').style.display === 'flex') fecharVista(); });
function imprimir()   { window.open('/api/relatorio?' + consulta() + '&formato=html&print=1', '_blank'); }
// Exporta sem sair da página: se der erro, mostra a mensagem (antes a janela era trocada por uma página de erro do navegador)
async function baixar(fmt, btn) {
  const txt = btn ? btn.innerHTML : '';
  if (btn) { btn.disabled = true; btn.textContent = 'Gerando...'; }
  try {
    const r = await fetch('/api/relatorio?' + consulta() + '&formato=' + fmt);
    if (!r.ok) throw new Error((await r.text()).slice(0, 400) || ('HTTP ' + r.status));
    const nome = ((r.headers.get('Content-Disposition') || '').match(/filename="?([^";]+)"?/) || [])[1] || ('Relatorio.' + fmt);
    const url = URL.createObjectURL(await r.blob());
    const a = document.createElement('a'); a.href = url; a.download = nome; document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 10000);
  } catch (e) { alert('Não foi possível exportar: ' + e.message); }
  finally { if (btn) { btn.disabled = false; btn.innerHTML = txt; } }
}
</script>
</body>
</html>
""".Replace("/*%%JSBUSCA%%*/", JsBusca);
}
