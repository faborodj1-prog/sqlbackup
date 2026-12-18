namespace SqlXmlColetor.Relatorios;

internal sealed record RelFiltro(
    DateTime Ini, DateTime Fim,
    string? Cliente,            // CNPJ (dígitos) do cliente do sistema
    string? Busca,              // pesquisa livre: nome/CNPJ de cliente ou emissor
    string  Modelo,             // "" = todos | "NFC-e" | "NF-e"
    int? NfceDe, int? NfceAte, string? EmitNfce,
    int? NfeDe,  int? NfeAte,  string? EmitNfe,
    string? Destinatario,
    string  Tipo);              // analitico | sintetico | diaadia | diaadiasintetico | agrupado

/// <summary>Monta os 5 relatórios contábeis (modelo do sistema Infototal) a partir dos XMLs coletados.</summary>
internal static class RelatorioBuilder
{
    public static readonly string[] Tipos = { "analitico", "sintetico", "diaadia", "diaadiasintetico", "agrupado" };

    private static string Titulo(string tipo) => tipo switch
    {
        "sintetico"        => "RELATÓRIO CONTÁBIL SINTÉTICO",
        "diaadia"          => "RELATÓRIO CONTÁBIL DIA A DIA",
        "diaadiasintetico" => "RELATÓRIO CONTÁBIL DIA A DIA SINTÉTICO",
        "agrupado"         => "RELATÓRIO CONTÁBIL — AGRUPADO POR ITEM",
        _                  => "RELATÓRIO CONTÁBIL",
    };

    // ── Entrada: filtra e agrupa por emitente ─────────────────────────────────
    public static Relatorio Gerar(ColetorDb db, RelFiltro f)
    {
        var tipo = Tipos.Contains(f.Tipo) ? f.Tipo : "analitico";
        var rel  = new Relatorio { Titulo = Titulo(tipo) };

        var regs = db.BuscarXmls(string.IsNullOrWhiteSpace(f.Cliente) ? null : f.Cliente,
                                 string.IsNullOrWhiteSpace(f.Modelo) ? null : f.Modelo, null, null, null,
                                 1_000_000, null, f.Busca,
                                 f.Ini.ToString("yyyy-MM-dd"), f.Fim.ToString("yyyy-MM-dd"));
        var docs = new List<DocFiscal>();
        foreach (var r in regs)
        {
            if (string.Equals(r.Status, "Inutilizada", StringComparison.OrdinalIgnoreCase)) continue;
            var d = NfeParser.Ler(r);
            if (d == null) { rel.SemXml++; continue; }
            docs.Add(d);
        }

        var dest = string.IsNullOrWhiteSpace(f.Destinatario) ? null : ColetorDb.Normalizar(f.Destinatario);
        var destDig = ColetorDb.Digitos(f.Destinatario);
        docs = docs.Where(d =>
        {
            var dia = d.Emissao.Date;
            if (dia < f.Ini.Date || dia > f.Fim.Date) return false;
            if (f.Modelo != "" && d.Modelo != f.Modelo) return false;
            if (d.Modelo == "NFC-e")
            {
                if (f.NfceDe  is { } a && d.Numero < a) return false;
                if (f.NfceAte is { } b && d.Numero > b) return false;
                if (!string.IsNullOrEmpty(f.EmitNfce) && d.EmitCnpj != ColetorDb.Digitos(f.EmitNfce)) return false;
            }
            else
            {
                if (f.NfeDe  is { } a && d.Numero < a) return false;
                if (f.NfeAte is { } b && d.Numero > b) return false;
                if (!string.IsNullOrEmpty(f.EmitNfe) && d.EmitCnpj != ColetorDb.Digitos(f.EmitNfe)) return false;
            }
            if (dest != null &&
                !ColetorDb.Normalizar(d.DestNome).Contains(dest) &&
                !(destDig.Length >= 3 && d.DestDoc.Contains(destDig))) return false;
            return true;
        }).ToList();
        rel.Documentos = docs.Count;

        var periodo = $"Período: {f.Ini:dd/MM/yyyy} a {f.Fim:dd/MM/yyyy}";
        if (docs.Count == 0)
        {
            rel.Blocos.Add(new RCabecalho(rel.Titulo, "", periodo));
            rel.Blocos.Add(new RNota("Nenhum documento encontrado para os filtros informados."));
        }
        foreach (var g in docs.GroupBy(d => d.EmitCnpj).OrderBy(g => g.First().EmitNome))
        {
            var emitente = $"{g.First().EmitNome} — CNPJ {Fmt.Cnpj(g.Key)}";
            rel.Blocos.Add(new RCabecalho(rel.Titulo + (tipo == "agrupado" ? "" : ""), emitente, periodo));
            var lista = g.OrderBy(d => d.Emissao).ThenBy(d => d.Modelo).ThenBy(d => d.Serie).ThenBy(d => d.Numero).ToList();
            switch (tipo)
            {
                case "sintetico":        Sintetico(rel.Blocos, lista); break;
                case "diaadia":          DiaADia(rel.Blocos, lista, detalhado: true); break;
                case "diaadiasintetico": DiaADia(rel.Blocos, lista, detalhado: false); break;
                case "agrupado":         Agrupado(rel.Blocos, lista); break;
                default:                 Analitico(rel.Blocos, lista); break;
            }
        }
        if (rel.SemXml > 0)
            rel.Blocos.Add(new RNota($"ATENÇÃO: {rel.SemXml} documento(s) do período não têm XML no banco local e ficaram fora deste relatório."));
        return rel;
    }

    // ── Utilitários ───────────────────────────────────────────────────────────
    private static IEnumerable<IGrouping<string, DocFiscal>> PorModelo(IEnumerable<DocFiscal> docs) =>
        docs.GroupBy(d => d.Modelo).OrderBy(g => g.Key == "NFC-e" ? 0 : 1);

    private static decimal Normal(IEnumerable<DocFiscal> d)    => d.Where(x => !x.Cancelada).Sum(x => x.Total);
    private static decimal Cancelado(IEnumerable<DocFiscal> d) => d.Where(x => x.Cancelada).Sum(x => x.Total);
    private static decimal Geral(IEnumerable<DocFiscal> d)     => d.Sum(x => x.Total);
    private static object? Z(decimal v) => v == 0 ? null : v;     // zero em branco, como nos modelos
    private static string Op(DocFiscal d) => d.Cancelada ? "cancelamento" : "normal";
    private static string NomeDest(DocFiscal d) => string.IsNullOrWhiteSpace(d.DestNome) ? "CONSUMIDOR NÃO IDENTIFICADO" : d.DestNome;

    private static RTabela Tabela(string[] cols, Alinha[] al, double[] larg, IEnumerable<RLinha> linhas, bool cab = true) =>
        new(cols, al, larg, linhas.ToList(), cab);

    private static readonly Alinha[] A4 = { Alinha.Esq, Alinha.Dir, Alinha.Dir, Alinha.Dir };

    private static RTabela TabTotais(string rotulo, IEnumerable<DocFiscal> d, string rotNormal = "Total Normal") =>
        Tabela(new[] { "", "Total Geral", rotNormal, "Total Cancelado" }, A4, new[] { 34d, 22, 22, 22 },
               new[] { new RLinha(new object?[] { rotulo, Geral(d), Normal(d), Cancelado(d) }, Estilo.Destaque) });

    private static RBloco[] TabFormas(IEnumerable<DocFiscal> docs, string titulo, string colModelo)
    {
        // como no sistema: só NFC-e válidas (não canceladas) têm "forma de pagamento"
        var pagos = docs.Where(d => d.Modelo == "NFC-e" && !d.Cancelada)
                        .SelectMany(d => d.Pagamentos.Select(p => (d.Modelo, p.Forma, p.Valor))).ToList();
        if (pagos.Count == 0) return Array.Empty<RBloco>();
        var linhas = pagos.GroupBy(p => (p.Modelo, p.Forma)).OrderBy(g => g.Key.Modelo).ThenBy(g => g.Key.Forma)
                          .Select(g => new RLinha(new object?[] { g.Key.Modelo, g.Key.Forma, g.Sum(p => p.Valor) })).ToList();
        linhas.Add(new RLinha(new object?[] { "Total Geral", "", pagos.Sum(p => p.Valor) }, Estilo.Total));
        return new RBloco[]
        {
            new RSecao(titulo, 3),
            Tabela(new[] { colModelo, "Forma de Pagamento", "Valor Total" }, new[] { Alinha.Esq, Alinha.Esq, Alinha.Dir },
                   new[] { 20d, 55, 25 }, linhas),
        };
    }

    // ── 1) Analítico ──────────────────────────────────────────────────────────
    private static readonly string[] ColItens = { "Código", "Produto", "CFOP", "Qtde", "Vlr. Unitário", "Desconto", "Outros", "Seguro", "Frete", "Total", "Operação" };
    private static readonly Alinha[] AlItens   = { Alinha.Esq, Alinha.Esq, Alinha.Esq, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Esq };
    private static readonly double[] LgItens   = { 8, 25, 5, 6.5, 8.5, 6.5, 6, 6, 6, 9, 11.5 };

    private static RTabela TabItens(DocFiscal d) =>
        Tabela(ColItens, AlItens, LgItens, d.Itens.Select(i => new RLinha(new object?[]
            { i.Codigo, i.Descricao, i.Cfop, i.Qtd, i.VUnit, Z(i.VDesc), Z(i.VOutro), Z(i.VSeg), Z(i.VFrete), i.Total, Op(d) })), cab: false);

    private static void Analitico(List<RBloco> b, List<DocFiscal> docs)
    {
        b.Add(Tabela(ColItens, AlItens, LgItens, Array.Empty<RLinha>()));      // cabeçalho de colunas
        foreach (var m in PorModelo(docs))
        {
            b.Add(new RSecao(m.Key, 2));
            foreach (var s in m.GroupBy(d => d.Serie).OrderBy(g => g.Key))
            {
                b.Add(new RPares(new() { ("Série do Documento Fiscal", s.Key.ToString()) }));
                foreach (var d in s.OrderBy(x => x.Numero))
                {
                    b.Add(new RPares(new()
                    {
                        ("Número", d.Numero.ToString()), ("Data", d.Emissao.ToString("dd/MM/yyyy HH:mm:ss")),
                        ("Cliente", NomeDest(d)), ("CPF/CNPJ", Fmt.Cnpj(d.DestDoc)),
                    }));
                    b.Add(new RPares(new() { ("Tipo Operação", d.TipoOperacao) }));
                    b.Add(TabItens(d));
                }
            }
            b.Add(TabTotais("Total " + m.Key, m, "Total Saída"));
        }
        b.Add(TabTotais("Total Geral:", docs, "Total Saída"));
        b.AddRange(TabFormas(docs, "Formas de Pagamento", "Modelo"));

        var cfop = docs.Where(d => !d.Cancelada).SelectMany(d => d.Itens.Select(i => (d.Modelo, i)))
                       .GroupBy(x => (x.Modelo, x.i.Cfop, x.i.Cst, x.i.PIcms))
                       .OrderBy(g => g.Key.Modelo == "NFC-e" ? 0 : 1).ThenBy(g => g.Key.Cfop).ThenBy(g => g.Key.Cst)
                       .Select(g => new RLinha(new object?[] { g.Key.Modelo, g.Key.Cfop, g.Key.Cst, g.Key.PIcms, g.Sum(x => x.i.Total) })).ToList();
        if (cfop.Count > 0)
        {
            b.Add(new RSecao("TOTAL GERAL POR CFOP", 3));
            b.Add(Tabela(new[] { "Modelo", "CFOP", "CST/CSOSN", "Alíquota", "Valor Total" },
                         new[] { Alinha.Esq, Alinha.Esq, Alinha.Esq, Alinha.Dir, Alinha.Dir }, new[] { 20d, 20, 20, 15, 25 }, cfop));
        }
        if (docs.Any(d => d.Modelo == "NFC-e"))
            b.Add(new RNota("Empresas optantes pelo Simples Nacional não destacam a alíquota de ICMS na NFC-e."));
    }

    // ── 2) Sintético ──────────────────────────────────────────────────────────
    private static readonly string[] ColSint = { "CFOP", "CSOSN/CST", "Qtde Total", "Total Desconto", "Total Outros", "Total Frete", "Total Seguro", "Total Geral" };
    private static readonly Alinha[] AlSint   = { Alinha.Esq, Alinha.Esq, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir };
    private static readonly double[] LgSint   = { 8, 12, 12, 14, 13, 13, 13, 15 };

    private static RTabela TabResumo(string rotulo, IEnumerable<DocFiscal> d)
    {
        var it = d.SelectMany(x => x.Itens).ToList();
        return Tabela(new[] { "", "Qtde", "Descontos", "Outros", "Frete", "Seguro", "Total Geral", "Total Normal", "Total Cancelado" },
            new[] { Alinha.Esq, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir },
            new[] { 13d, 8, 10, 8, 8, 8, 13, 13, 13 },
            new[] { new RLinha(new object?[] { rotulo, it.Sum(i => i.Qtd), it.Sum(i => i.VDesc), it.Sum(i => i.VOutro), it.Sum(i => i.VFrete), it.Sum(i => i.VSeg),
                                                Geral(d), Normal(d), Cancelado(d) }, Estilo.Destaque) });
    }

    private static void Sintetico(List<RBloco> b, List<DocFiscal> docs)
    {
        foreach (var dia in docs.GroupBy(d => d.Emissao.Date).OrderBy(g => g.Key))
        {
            b.Add(new RSecao(dia.Key.ToString("dd/MM/yyyy"), 1));
            foreach (var m in PorModelo(dia))
            {
                b.Add(new RSecao(m.Key, 2));
                foreach (var s in m.GroupBy(d => d.Serie).OrderBy(g => g.Key))
                {
                    b.Add(new RPares(new() { ("Série Doc.", s.Key.ToString()),
                                             ("Numeração Inicial", s.Min(d => d.Numero).ToString()),
                                             ("Numeração Final", s.Max(d => d.Numero).ToString()) }));
                    foreach (var (rot, cancel) in new[] { ("Cancelados", true), ("Enviados", false) })
                    {
                        var grupo = s.Where(d => d.Cancelada == cancel).ToList();
                        if (grupo.Count == 0) continue;
                        b.Add(new RPares(new() { ("Status", rot) }));
                        b.Add(Tabela(ColSint, AlSint, LgSint,
                            grupo.SelectMany(d => d.Itens).GroupBy(i => (i.Cfop, i.Cst)).OrderBy(g => g.Key.Cfop).ThenBy(g => g.Key.Cst)
                                 .Select(g => new RLinha(new object?[] { g.Key.Cfop, g.Key.Cst, g.Sum(i => i.Qtd), g.Sum(i => i.VDesc),
                                                                         g.Sum(i => i.VOutro), g.Sum(i => i.VFrete), g.Sum(i => i.VSeg), g.Sum(i => i.Total) }))));
                    }
                    b.Add(TabResumo("Subtotal:", s));
                }
            }
            b.Add(TabResumo("Total do Dia:", dia));
        }
        b.Add(TabResumo("Total Geral:", docs));
        b.AddRange(TabFormas(docs, "Formas de Pagamento", "Modelo"));
        b.Add(new RSecao("Total geral por CFOP", 3));
        b.Add(Tabela(new[] { "CFOP", "Valor Total" }, new[] { Alinha.Esq, Alinha.Dir }, new[] { 30d, 25 },
            docs.Where(d => !d.Cancelada).SelectMany(d => d.Itens).GroupBy(i => i.Cfop).OrderBy(g => g.Key)
                .Select(g => new RLinha(new object?[] { g.Key, g.Sum(i => i.Total) }))));
    }

    // ── 3 e 4) Dia a dia (detalhado e sintético) ──────────────────────────────
    private static void DiaADia(List<RBloco> b, List<DocFiscal> docs, bool detalhado)
    {
        if (detalhado) b.Add(Tabela(ColItens, AlItens, LgItens, Array.Empty<RLinha>()));
        foreach (var dia in docs.GroupBy(d => d.Emissao.Date).OrderBy(g => g.Key))
        {
            b.Add(new RSecao(dia.Key.ToString("dd/MM/yyyy"), 1));
            foreach (var m in PorModelo(dia))
            {
                if (detalhado)
                {
                    b.Add(new RSecao(m.Key, 2));
                    foreach (var s in m.GroupBy(d => d.Serie).OrderBy(g => g.Key))
                    {
                        b.Add(new RPares(new() { ("Série do Documento Fiscal", s.Key.ToString()) }));
                        foreach (var d in s.OrderBy(x => x.Numero))
                        {
                            b.Add(new RPares(new() { ("Número", d.Numero.ToString()), ("Cliente", NomeDest(d)), ("CPF/CNPJ", Fmt.Cnpj(d.DestDoc)) }));
                            b.Add(TabItens(d));
                            b.Add(Tabela(new[] { "", "" }, new[] { Alinha.Dir, Alinha.Dir }, new[] { 80d, 20 },
                                new[] { new RLinha(new object?[] { "Total Nota:" + (d.Cancelada ? " (cancelada)" : ""), d.Total }, Estilo.Destaque) }, cab: false));
                        }
                    }
                }
                b.Add(TabTotais("Total " + m.Key, m));
            }
            b.AddRange(TabFormas(dia, "Formas de Pagamento — " + dia.Key.ToString("dd/MM/yyyy"), "Doc."));
            b.Add(TabTotais("Total " + dia.Key.ToString("dd/MM/yyyy"), dia));
        }
        b.AddRange(TabFormas(docs, "Formas de Pagamento Geral", "Doc."));
        b.Add(TabTotais("Total Geral:", docs));
    }

    // ── 5) Agrupado por item ──────────────────────────────────────────────────
    private static int PrefixoNumerico(string s)
    {
        var n = new string(s.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(n, out var v) ? v : int.MaxValue;
    }

    private static void Agrupado(List<RBloco> b, List<DocFiscal> docs)
    {
        var cols = new[] { "Código", "Produto", "CFOP", "Qtde", "Vlr Unitário", "Desc.", "Frete", "Seg", "Outro", "Total", "Operação" };
        var lg   = new[] { 8d, 25, 5, 6.5, 8.5, 6.5, 6, 6, 6, 9, 11.5 };
        var al   = new[] { Alinha.Esq, Alinha.Esq, Alinha.Esq, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Dir, Alinha.Esq };
        foreach (var m in PorModelo(docs))
        {
            b.Add(new RSecao(m.Key, 2));
            var linhas = m.SelectMany(d => d.Itens.Select(i => (Op: Op(d), i)))
                .GroupBy(x => (x.i.Codigo, x.i.Cfop, x.Op))
                .OrderBy(g => PrefixoNumerico(g.Key.Codigo)).ThenBy(g => g.Key.Codigo, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.Key.Op == "cancelamento" ? 0 : 1)
                .Select(g =>
                {
                    var qtd = g.Sum(x => x.i.Qtd);
                    var bruto = g.Sum(x => x.i.VProd);
                    return new RLinha(new object?[] { g.Key.Codigo, g.First().i.Descricao, g.Key.Cfop, qtd, qtd != 0 ? bruto / qtd : 0m,
                        Z(g.Sum(x => x.i.VDesc)), Z(g.Sum(x => x.i.VFrete)), Z(g.Sum(x => x.i.VSeg)), Z(g.Sum(x => x.i.VOutro)),
                        g.Sum(x => x.i.Total), g.Key.Op });
                });
            b.Add(Tabela(cols, al, lg, linhas));
            b.Add(TabTotais("Total " + m.Key, m));
        }
        b.Add(TabTotais("Total Geral:", docs));
    }
}
