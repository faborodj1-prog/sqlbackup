using System.Net;
using System.Text;

namespace SqlXmlColetor.Relatorios;

internal static class RenderHtml
{
    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <param name="barra">Mostra a barra Imprimir/PDF/Excel (some na impressão).</param>
    /// <param name="queryFormatos">Query string dos filtros, para os links de PDF/Excel.</param>
    public static string Gerar(Relatorio rel, bool barra, bool autoImprimir, string queryFormatos = "")
    {
        var sb = new StringBuilder(64 * 1024);
        sb.Append("<!DOCTYPE html><html lang='pt-BR'><head><meta charset='UTF-8'>")
          .Append("<title>").Append(E(rel.Titulo)).Append("</title><style>")
          .Append(Css).Append("</style></head><body>");

        if (barra)
        {
            sb.Append("<div class='barra'><b>").Append(E(rel.Titulo)).Append("</b> &nbsp;·&nbsp; ")
              .Append(rel.Documentos.ToString("N0", Fmt.Br)).Append(" documento(s)")
              .Append("<span class='sp'></span>")
              .Append("<button onclick='window.print()'>&#128424; Imprimir</button>")
              .Append("<a href='/api/relatorio?").Append(queryFormatos).Append("&formato=pdf'>&#11015; Exportar PDF</a>")
              .Append("<a href='/api/relatorio?").Append(queryFormatos).Append("&formato=xlsx'>&#11015; Exportar Excel</a>")
              .Append("</div>");
        }

        var primeiro = true;
        foreach (var b in rel.Blocos)
        {
            switch (b)
            {
                case RCabecalho c:
                    if (!primeiro) sb.Append("<div class='quebra'></div>");
                    primeiro = false;
                    sb.Append("<div class='cab'><h1>").Append(E(c.Titulo)).Append("</h1>");
                    if (c.Emitente != "") sb.Append("<div class='emit'>").Append(E(c.Emitente)).Append("</div>");
                    sb.Append("<div class='per'>Emitido em ").Append(DateTime.Now.ToString("dd/MM/yyyy HH:mm", Fmt.Br))
                      .Append(" &nbsp;·&nbsp; ").Append(E(c.Periodo)).Append("</div></div>");
                    break;
                case RSecao s:
                    sb.Append("<div class='sec n").Append(s.Nivel).Append("'>").Append(E(s.Texto)).Append("</div>");
                    break;
                case RPares p:
                    sb.Append("<div class='pares'>");
                    foreach (var (r, v) in p.Itens)
                        sb.Append("<span><b>").Append(E(r)).Append(":</b> ").Append(E(v)).Append("</span>");
                    sb.Append("</div>");
                    break;
                case RTabela t: Tabela(sb, t); break;
                case RNota n:   sb.Append("<div class='nota'>").Append(E(n.Texto)).Append("</div>"); break;
                case RQuebra:   sb.Append("<div class='quebra'></div>"); break;
            }
        }
        if (autoImprimir) sb.Append("<script>window.onload=function(){setTimeout(function(){window.print()},300)}</script>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static void Tabela(StringBuilder sb, RTabela t)
    {
        sb.Append("<table><colgroup>");
        var soma = t.Larguras.Sum();
        foreach (var l in t.Larguras) sb.Append("<col style='width:").Append((l * 100 / soma).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append("%'>");
        sb.Append("</colgroup>");
        if (t.Cabecalho && t.Colunas.Any(c => c != ""))
        {
            sb.Append("<thead><tr>");
            for (int i = 0; i < t.Colunas.Length; i++)
                sb.Append("<th class='").Append(Cls(t.Alinhamento[i])).Append("'>").Append(E(t.Colunas[i])).Append("</th>");
            sb.Append("</tr></thead>");
        }
        sb.Append("<tbody>");
        foreach (var l in t.Linhas)
        {
            sb.Append("<tr class='").Append(l.Estilo.ToString().ToLowerInvariant()).Append("'>");
            for (int i = 0; i < t.Colunas.Length; i++)
                sb.Append("<td class='").Append(Cls(t.Alinhamento[i])).Append("'>")
                  .Append(E(Fmt.Texto(i < l.Celulas.Length ? l.Celulas[i] : null))).Append("</td>");
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table>");
    }

    private static string Cls(Alinha a) => a == Alinha.Dir ? "d" : a == Alinha.Centro ? "c" : "e";

    private const string Css = @"
@page{size:A4;margin:12mm 10mm}
*{box-sizing:border-box}
body{font-family:Arial,Helvetica,sans-serif;font-size:9pt;color:#000;margin:0;background:#fff}
.barra{position:sticky;top:0;background:#1e2130;color:#e2e8f0;padding:8px 14px;display:flex;gap:8px;align-items:center;font-size:12px;z-index:5}
.barra .sp{flex:1}.barra button,.barra a{background:#3182ce;color:#fff;border:0;border-radius:5px;padding:6px 12px;cursor:pointer;text-decoration:none;font-size:12px}
.cab{border-bottom:2px solid #000;margin:10px 0 6px;padding-bottom:4px;text-align:center}
.cab h1{font-size:14pt;margin:4px 0}.cab .emit{font-weight:bold;font-size:10pt}.cab .per{font-size:8pt;text-align:left;color:#333;margin-top:3px}
.sec.n1{display:inline-block;border:1px solid #000;box-shadow:2px 2px 0 #000;padding:2px 8px;font-weight:bold;margin:10px 0 4px}
.sec.n2{color:#1a237e;font-weight:bold;margin:8px 0 2px}
.sec.n3{font-weight:bold;margin:10px 0 3px}
.pares{display:flex;flex-wrap:wrap;gap:2px 22px;margin:5px 0 1px}
table{width:100%;border-collapse:collapse;table-layout:fixed;margin:1px 0 4px}
th{font-size:7.5pt;font-weight:normal;text-decoration:underline;padding:1px 3px;border-bottom:0}
td{font-size:8pt;padding:1px 3px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis}
.d{text-align:right}.e{text-align:left}.c{text-align:center}
tr.negrito td{font-weight:bold}
tr.total td{font-weight:bold;border-top:1px solid #000}
tr.destaque td{font-weight:bold;border:1px solid #000;background:#f3f3f3}
.nota{font-size:8pt;font-style:italic;margin:8px 0}
.quebra{page-break-after:always;height:0}
@media print{.barra{display:none}}
@media screen{body{padding:0 12px 30px;max-width:1700px;min-width:820px;margin:0 auto}}
";
}
