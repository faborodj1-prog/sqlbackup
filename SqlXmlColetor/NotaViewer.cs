using System.Globalization;
using System.Net;
using System.Text;
using System.Xml.Linq;

namespace SqlXmlColetor;

/// <summary>Renderiza o XML de NF-e / NFC-e como uma página HTML legível (estilo DANFE simplificado).</summary>
internal static class NotaViewer
{
    private static readonly CultureInfo Pt = new("pt-BR");

    public static string Render(XmlRecord rec)
    {
        var xml = rec.XmlAutorizado ?? rec.XmlCancelamento;
        if (string.IsNullOrWhiteSpace(xml))
            return Pagina("Nota indisponível", "<p class='warn'>Este documento não possui XML armazenado.</p>");

        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (Exception ex) { return Pagina("XML inválido", $"<p class='warn'>Não foi possível ler o XML: {H(ex.Message)}</p><pre>{H(xml)}</pre>"); }

        if (rec.Status == "Inutilizada")
            return RenderInutilizacao(doc, rec);

        var ide   = Primeiro(doc, "ide");
        var emit  = Primeiro(doc, "emit");
        var dest  = Primeiro(doc, "dest");
        var tot   = Primeiro(doc, "ICMSTot") ?? Primeiro(doc, "total");
        var prot  = Primeiro(doc, "infProt");
        var modelo = V(ide, "mod");
        var tipo  = modelo == "65" ? "NFC-e" : "NF-e";
        var chave = rec.Chave.Length > 44 ? rec.Chave[^44..] : rec.Chave;

        var sb = new StringBuilder();

        if (rec.Status == "Cancelado")
            sb.Append("<div class='cancel'>DOCUMENTO CANCELADO</div>");
        else if (rec.Status == "Pendente")
            sb.Append("<div class='cancel' style='background:#744210;color:#fbd38d'>EMITIDA EM CONTING&Ecirc;NCIA &mdash; AGUARDANDO AUTORIZA&Ccedil;&Atilde;O DA SEFAZ</div>");

        sb.Append($"<div class='box'><div class='ttl'>{tipo} Nº {H(V(ide, "nNF"))} &nbsp; Série {H(V(ide, "serie"))}</div>");
        sb.Append($"<div class='row'><b>Emissão:</b> {H(Data(V(ide, "dhEmi") is { Length: > 0 } d ? d : V(ide, "dEmi")))}</div>");
        sb.Append($"<div class='row'><b>Chave:</b> <span class='mono'>{H(chave)}</span></div>");
        if (prot != null)
            sb.Append($"<div class='row'><b>Protocolo:</b> {H(V(prot, "nProt"))} &mdash; {H(V(prot, "xMotivo"))}</div>");
        sb.Append("</div>");

        sb.Append("<div class='box'><div class='ttl'>Emitente</div>");
        sb.Append($"<div class='row'><b>{H(V(emit, "xNome"))}</b></div>");
        sb.Append($"<div class='row'>CNPJ: {H(FmtDoc(V(emit, "CNPJ")))} &nbsp; IE: {H(V(emit, "IE"))}</div>");
        var end = Primeiro(emit, "enderEmit");
        if (end != null)
            sb.Append($"<div class='row'>{H(V(end, "xLgr"))}, {H(V(end, "nro"))} &ndash; {H(V(end, "xBairro"))} &ndash; {H(V(end, "xMun"))}/{H(V(end, "UF"))}</div>");
        sb.Append("</div>");

        sb.Append("<div class='box'><div class='ttl'>Destinatário</div>");
        if (dest == null)
            sb.Append("<div class='row'>Consumidor não identificado</div>");
        else
        {
            var docDest = V(dest, "CNPJ") is { Length: > 0 } c ? c : V(dest, "CPF");
            sb.Append($"<div class='row'><b>{H(V(dest, "xNome"))}</b></div><div class='row'>CPF/CNPJ: {H(FmtDoc(docDest))}</div>");
        }
        sb.Append("</div>");

        sb.Append("<div class='box'><div class='ttl'>Itens</div><table><thead><tr><th>#</th><th>Código</th><th>Descrição</th><th class='r'>Qtd</th><th>Un</th><th class='r'>Vl. Unit.</th><th class='r'>Vl. Total</th></tr></thead><tbody>");
        foreach (var det in doc.Descendants().Where(e => e.Name.LocalName == "det"))
        {
            var prod = Primeiro(det, "prod");
            sb.Append($"<tr><td>{H((string?)det.Attribute("nItem") ?? "")}</td><td>{H(V(prod, "cProd"))}</td><td>{H(V(prod, "xProd"))}</td>" +
                      $"<td class='r'>{N(V(prod, "qCom"), 3)}</td><td>{H(V(prod, "uCom"))}</td>" +
                      $"<td class='r'>{N(V(prod, "vUnCom"), 2)}</td><td class='r'>{N(V(prod, "vProd"), 2)}</td></tr>");
        }
        sb.Append("</tbody></table></div>");

        sb.Append("<div class='box'><div class='ttl'>Totais</div>");
        if (tot != null)
        {
            if (V(tot, "vProd") != "") sb.Append($"<div class='row'>Produtos: R$ {N(V(tot, "vProd"), 2)}</div>");
            if (V(tot, "vDesc") != "" && V(tot, "vDesc") != "0.00") sb.Append($"<div class='row'>Desconto: R$ {N(V(tot, "vDesc"), 2)}</div>");
            if (V(tot, "vFrete") != "" && V(tot, "vFrete") != "0.00") sb.Append($"<div class='row'>Frete: R$ {N(V(tot, "vFrete"), 2)}</div>");
            var vNF = V(Primeiro(doc, "total"), "vNFTot") is { Length: > 0 } vt ? vt : V(tot, "vNF");
            sb.Append($"<div class='row big'>Valor total: R$ {N(vNF, 2)}</div>");
        }
        foreach (var pag in doc.Descendants().Where(e => e.Name.LocalName == "detPag"))
            sb.Append($"<div class='row'>Pagamento ({H(FormaPag(V(pag, "tPag")))}): R$ {N(V(pag, "vPag"), 2)}</div>");
        sb.Append("</div>");

        if (rec.Status == "Cancelado" && !string.IsNullOrWhiteSpace(rec.XmlCancelamento))
        {
            try
            {
                var c = XDocument.Parse(rec.XmlCancelamento);
                var inf = Primeiro(c, "infEvento") ?? Primeiro(c, "infProt");
                sb.Append($"<div class='box'><div class='ttl'>Cancelamento</div><div class='row'>Protocolo: {H(V(Primeiro(c, "infProt"), "nProt"))}</div>" +
                          $"<div class='row'>Justificativa: {H(V(Primeiro(c, "detEvento"), "xJust"))}</div>" +
                          $"<div class='row'>{H(V(Primeiro(c, "infProt"), "xMotivo"))}</div></div>");
                _ = inf;
            }
            catch { }
        }

        return Pagina($"{tipo} {V(ide, "nNF")}", sb.ToString(), chave);
    }

    private static string RenderInutilizacao(XDocument doc, XmlRecord rec)
    {
        var inf = Primeiro(doc, "infInut");
        var sb  = new StringBuilder();
        sb.Append("<div class='box'><div class='ttl'>Inutiliza&ccedil;&atilde;o de numera&ccedil;&atilde;o</div>");
        sb.Append($"<div class='row'><b>CNPJ:</b> {H(FmtDoc(V(inf, "CNPJ")))} &nbsp; <b>Modelo:</b> {H(V(inf, "mod"))} &nbsp; <b>S&eacute;rie:</b> {H(V(inf, "serie"))}</div>");
        sb.Append($"<div class='row'><b>Numera&ccedil;&atilde;o:</b> {H(V(inf, "nNFIni"))} a {H(V(inf, "nNFFin"))}</div>");
        sb.Append($"<div class='row'><b>Justificativa:</b> {H(V(inf, "xJust"))}</div>");
        sb.Append($"<div class='row'><b>Resultado:</b> {H(V(doc, "cStat"))} &mdash; {H(V(doc, "xMotivo"))}</div>");
        sb.Append($"<div class='row'><b>Protocolo:</b> {H(V(doc, "nProt"))} &nbsp; <b>Data:</b> {H(Data(V(doc, "dhRecbto")))}</div></div>");
        return Pagina("Inutiliza\u00e7\u00e3o", sb.ToString(), rec.Chave);
    }

    private static XElement? Primeiro(XContainer? c, string nome) =>
        c?.Descendants().FirstOrDefault(e => e.Name.LocalName == nome);

    private static string V(XContainer? c, string nome)
    {
        var e = c?.Descendants().FirstOrDefault(x => x.Name.LocalName == nome);
        return e?.Value.Trim() ?? "";
    }

    private static string H(string s) => WebUtility.HtmlEncode(s ?? "");

    private static string N(string s, int casas) =>
        decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
            ? v.ToString("N" + casas, Pt) : H(s);

    private static string Data(string s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("dd/MM/yyyy HH:mm", Pt) : s;

    private static string FmtDoc(string s) => s.Length switch
    {
        14 => $"{s[..2]}.{s[2..5]}.{s[5..8]}/{s[8..12]}-{s[12..]}",
        11 => $"{s[..3]}.{s[3..6]}.{s[6..9]}-{s[9..]}",
        _  => s,
    };

    private static string FormaPag(string t) => t switch
    {
        "01" => "Dinheiro", "02" => "Cheque", "03" => "Cartão de crédito", "04" => "Cartão de débito",
        "05" => "Crédito loja", "10" => "Vale alimentação", "11" => "Vale refeição", "12" => "Vale presente",
        "13" => "Vale combustível", "15" => "Boleto", "17" => "PIX", "99" => "Outros", _ => t,
    };

    private static string Pagina(string titulo, string corpo, string? chave = null)
    {
        var dl = chave != null
            ? $"<a class='btn' href='/api/xmls/{Uri.EscapeDataString(chave)}/download'>&#8595; Baixar XML</a>" : "";
        return $@"<!DOCTYPE html><html lang='pt-BR'><head><meta charset='UTF-8'><title>{H(titulo)}</title>
<style>
body{{font-family:system-ui,sans-serif;background:#0f1117;color:#e2e8f0;margin:0;padding:20px}}
.wrap{{max-width:900px;margin:0 auto}}
.box{{background:#1e2130;border:1px solid #2d3748;border-radius:8px;padding:12px 16px;margin-bottom:12px}}
.ttl{{font-weight:600;color:#90cdf4;margin-bottom:6px}}
.row{{font-size:.88rem;margin:3px 0}}
.big{{font-size:1.2rem;font-weight:700;color:#68d391;margin-top:6px}}
.mono{{font-family:monospace;font-size:.8rem;word-break:break-all}}
.cancel{{background:#742a2a;color:#fed7d7;text-align:center;padding:10px;border-radius:8px;font-weight:700;margin-bottom:12px}}
.warn{{color:#fbd38d}}
table{{width:100%;border-collapse:collapse;font-size:.82rem}}
th{{text-align:left;color:#718096;font-weight:500;padding:6px;border-bottom:1px solid #2d3748}}
td{{padding:6px;border-bottom:1px solid #252d3d}}
.r{{text-align:right}}
.btn{{background:#2d3748;color:#90cdf4;padding:6px 14px;border-radius:6px;text-decoration:none;font-size:.8rem}}
.bar{{display:flex;justify-content:flex-end;gap:8px;margin-bottom:12px}}
@media print{{body{{background:#fff;color:#000}}.box{{background:#fff;border-color:#999}}.bar{{display:none}}}}
</style></head><body><div class='wrap'>
<div class='bar'>{dl}<a class='btn' href='#' onclick='window.print();return false'>&#128424; Imprimir</a></div>
{corpo}</div></body></html>";
    }
}
