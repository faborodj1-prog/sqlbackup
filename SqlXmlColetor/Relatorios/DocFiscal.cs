using System.Globalization;
using System.Xml.Linq;

namespace SqlXmlColetor.Relatorios;

internal sealed class ItemFiscal
{
    public string  Codigo = "", Descricao = "", Cfop = "", Cst = "";
    public decimal Qtd, VUnit, VProd, VDesc, VOutro, VSeg, VFrete, PIcms;

    /// <summary>Valor líquido do item (bruto − desconto + outros + seguro + frete).</summary>
    public decimal Total => VProd - VDesc + VOutro + VSeg + VFrete;
}

internal sealed class DocFiscal
{
    public string   Chave = "", Modelo = "", EmitCnpj = "", EmitNome = "", Status = "";
    public string   ClienteCnpj = "", ClienteNome = "", DestNome = "", DestDoc = "";
    public int      Serie, Numero;
    public DateTime Emissao;
    public bool     Entrada;          // tpNF = 0
    public bool     Cancelada;
    public decimal  VNF;
    public List<ItemFiscal> Itens = new();
    public List<(string Forma, decimal Valor)> Pagamentos = new();

    /// <summary>Total da nota: vNF do XML; se ausente, soma dos itens.</summary>
    public decimal Total => VNF != 0 ? VNF : Itens.Sum(i => i.Total);
    public string TipoOperacao => Entrada ? "Entrada" : "Saida";
}

/// <summary>Lê o XML fiscal (NF-e mod. 55 / NFC-e mod. 65) para as estruturas dos relatórios.</summary>
internal static class NfeParser
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly Dictionary<string, string> FormasPagamento = new()
    {
        ["01"] = "Dinheiro",            ["02"] = "Cheque",              ["03"] = "Cartão de Crédito",
        ["04"] = "Cartão de Débito",    ["05"] = "Crédito Loja",        ["10"] = "Vale Alimentação",
        ["11"] = "Vale Refeição",       ["12"] = "Vale Presente",       ["13"] = "Vale Combustível",
        ["14"] = "Duplicata Mercantil", ["15"] = "Boleto Bancário",     ["16"] = "Depósito Bancário",
        ["17"] = "PIX",                 ["18"] = "Transferência / Carteira Digital",
        ["19"] = "Programa de Fidelidade / Cashback", ["20"] = "PIX Estático",
        ["90"] = "Sem Pagamento",       ["99"] = "Outros",
    };

    public static string NomeForma(string codigo) =>
        FormasPagamento.TryGetValue(codigo, out var n) ? n : "Outros";

    private static XElement? Filho(XElement? p, string nome) =>
        p?.Elements().FirstOrDefault(e => e.Name.LocalName == nome);

    private static XElement? Desc(XElement? p, string nome) =>
        p?.Descendants().FirstOrDefault(e => e.Name.LocalName == nome);

    private static string Txt(XElement? p, string nome) => (Filho(p, nome)?.Value ?? "").Trim();

    private static decimal Dec(XElement? p, string nome) =>
        decimal.TryParse(Txt(p, nome), NumberStyles.Number, Inv, out var v) ? v : 0m;

    /// <summary>Retorna null se o registro não tiver XML utilizável.</summary>
    public static DocFiscal? Ler(XmlRecord rec)
    {
        var xml = !string.IsNullOrWhiteSpace(rec.XmlAutorizado) ? rec.XmlAutorizado : rec.XmlCancelamento;
        if (string.IsNullOrWhiteSpace(xml)) return null;

        XDocument doc;
        try { doc = XDocument.Parse(xml); } catch { return null; }

        var inf = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "infNFe");
        if (inf == null) return null;                    // evento de cancelamento puro, etc.

        var ide  = Filho(inf, "ide");
        var emit = Filho(inf, "emit");
        var dest = Filho(inf, "dest");
        var tot  = Filho(Filho(inf, "total"), "ICMSTot");

        var d = new DocFiscal
        {
            Chave       = rec.Chave,
            ClienteCnpj = rec.ClienteCNPJ,
            ClienteNome = rec.ClienteNome,
            Status      = rec.Status,
            Cancelada   = string.Equals(rec.Status, "Cancelado", StringComparison.OrdinalIgnoreCase),
            Modelo      = Txt(ide, "mod") == "65" ? "NFC-e" : Txt(ide, "mod") == "55" ? "NF-e" : rec.Tipo,
            EmitCnpj    = (Txt(emit, "CNPJ") is { Length: > 0 } c ? c : (rec.Chave.Length >= 20 ? rec.Chave.Substring(6, 14) : "")),
            EmitNome    = Txt(emit, "xNome"),
            Entrada     = Txt(ide, "tpNF") == "0",
            VNF         = Dec(tot, "vNF"),
        };
        if (d.EmitNome == "") d.EmitNome = rec.EmissorNome;
        int.TryParse(Txt(ide, "serie"), out d.Serie);
        int.TryParse(Txt(ide, "nNF"),   out d.Numero);

        var dh = Txt(ide, "dhEmi"); if (dh == "") dh = Txt(ide, "dEmi");
        if (DateTimeOffset.TryParse(dh, Inv, DateTimeStyles.None, out var dto)) d.Emissao = dto.DateTime;   // hora local do emitente
        else if (DateTime.TryParse(rec.DataEmissao, Inv, DateTimeStyles.None, out var dt)) d.Emissao = dt;

        // destinatário
        var cpf = Txt(dest, "CPF"); var cnpj = Txt(dest, "CNPJ");
        d.DestDoc  = cnpj != "" ? cnpj : cpf;
        d.DestNome = Txt(dest, "xNome");

        // itens
        foreach (var det in inf.Elements().Where(e => e.Name.LocalName == "det"))
        {
            var prod = Filho(det, "prod");
            var it = new ItemFiscal
            {
                Codigo    = Txt(prod, "cProd"),
                Descricao = Txt(prod, "xProd"),
                Cfop      = Txt(prod, "CFOP"),
                Qtd       = Dec(prod, "qCom"),
                VUnit     = Dec(prod, "vUnCom"),
                VProd     = Dec(prod, "vProd"),
                VDesc     = Dec(prod, "vDesc"),
                VOutro    = Dec(prod, "vOutro"),
                VSeg      = Dec(prod, "vSeg"),
                VFrete    = Dec(prod, "vFrete"),
            };
            var icms = Desc(Filho(det, "imposto"), "ICMS");
            var grupo = icms?.Elements().FirstOrDefault();          // ICMS00 / ICMSSN102 ...
            it.Cst   = Txt(grupo, "CSOSN") != "" ? Txt(grupo, "CSOSN") : Txt(grupo, "CST");
            it.PIcms = Dec(grupo, "pICMS");
            d.Itens.Add(it);
        }

        // pagamentos (o troco sai do dinheiro)
        var pag = Filho(inf, "pag");
        if (pag != null)
        {
            foreach (var dp in pag.Elements().Where(e => e.Name.LocalName == "detPag"))
            {
                var t = Txt(dp, "tPag");
                var nome = t == "99" && Txt(dp, "xPag") != "" ? Txt(dp, "xPag") : NomeForma(t);
                d.Pagamentos.Add((nome, Dec(dp, "vPag")));
            }
            var troco = Dec(pag, "vTroco");
            if (troco > 0 && d.Pagamentos.Count > 0)
            {
                var i = d.Pagamentos.FindIndex(p => p.Forma == "Dinheiro");
                if (i < 0) i = 0;
                d.Pagamentos[i] = (d.Pagamentos[i].Forma, d.Pagamentos[i].Valor - troco);
            }
        }
        return d;
    }
}
