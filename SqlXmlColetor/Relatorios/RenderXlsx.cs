using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace SqlXmlColetor.Relatorios;

/// <summary>Gera .xlsx (OOXML) sem dependências externas: números ficam numéricos no Excel.</summary>
internal static class RenderXlsx
{
    // estilos (xl/styles.xml): 0 normal | 1 negrito | 2 número | 3 número negrito | 4 título | 5 caixa/cinza negrito | 6 número cinza negrito | 7 nota itálico
    private sealed class Linha { public List<(object? V, int S)> C = new(); }

    public static byte[] Gerar(Relatorio rel)
    {
        var linhas = new List<Linha>();
        var larg   = new List<int>();
        void Add(params (object? V, int S)[] cel)
        {
            var l = new Linha(); l.C.AddRange(cel); linhas.Add(l);
            for (int i = 0; i < cel.Length; i++)
            {
                var len = Math.Min(60, (cel[i].V is decimal || cel[i].V is double ? Fmt.Texto(cel[i].V) : cel[i].V?.ToString() ?? "").Length);
                while (larg.Count <= i) larg.Add(8);
                if (len > larg[i]) larg[i] = len;
            }
        }
        void Vazia() => linhas.Add(new Linha());

        bool primeiro = true;
        foreach (var b in rel.Blocos)
        {
            switch (b)
            {
                case RCabecalho c:
                    if (!primeiro) { Vazia(); Vazia(); }
                    primeiro = false;
                    Add((c.Titulo, 4));
                    if (c.Emitente != "") Add((c.Emitente, 1));
                    Add((c.Periodo + "   ·   Emitido em " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"), 0));
                    Vazia();
                    break;
                case RSecao s:
                    Vazia(); Add((s.Texto, s.Nivel == 1 ? 5 : 1));
                    break;
                case RPares p:
                {
                    var cel = new List<(object?, int)>();
                    foreach (var (r, v) in p.Itens) { cel.Add((r + ":", 1)); cel.Add((v, 0)); }
                    Add(cel.ToArray());
                    break;
                }
                case RTabela t:
                    if (t.Cabecalho && t.Colunas.Any(c => c != "")) Add(t.Colunas.Select(c => ((object?)c, 1)).ToArray());
                    foreach (var l in t.Linhas)
                    {
                        var neg = l.Estilo != Estilo.Normal;
                        Add(l.Celulas.Select(v => (v, v is decimal or double or int or long ? (neg ? 3 : 2) : (neg ? 1 : 0))).ToArray());
                    }
                    break;
                case RNota n: Vazia(); Add((n.Texto, 7)); break;
                case RQuebra: Vazia(); break;
            }
        }
        return Empacotar(linhas.Select(l => l.C).ToList(), larg);
    }

    private static string Col(int i)
    {
        var s = ""; i++;
        while (i > 0) { var r = (i - 1) % 26; s = (char)('A' + r) + s; i = (i - 1) / 26; }
        return s;
    }

    private static byte[] Empacotar(List<List<(object? V, int S)>> linhas, List<int> larg)
    {
        var sheet = new StringBuilder();
        sheet.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")
             .Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><cols>");
        for (int i = 0; i < larg.Count; i++)
            sheet.Append($"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{Math.Min(60, larg[i] + 2).ToString(CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
        sheet.Append("</cols><sheetData>");
        for (int r = 0; r < linhas.Count; r++)
        {
            sheet.Append($"<row r=\"{r + 1}\">");
            for (int c = 0; c < linhas[r].Count; c++)
            {
                var (v, s) = linhas[r][c];
                var @ref = Col(c) + (r + 1);
                switch (v)
                {
                    case null: break;
                    case decimal d: sheet.Append($"<c r=\"{@ref}\" s=\"{s}\"><v>{d.ToString(CultureInfo.InvariantCulture)}</v></c>"); break;
                    case double d:  sheet.Append($"<c r=\"{@ref}\" s=\"{s}\"><v>{d.ToString(CultureInfo.InvariantCulture)}</v></c>"); break;
                    case int i:     sheet.Append($"<c r=\"{@ref}\" s=\"{s}\"><v>{i}</v></c>"); break;
                    case long l:    sheet.Append($"<c r=\"{@ref}\" s=\"{s}\"><v>{l}</v></c>"); break;
                    default:
                        var txt = SecurityElement.Escape(v.ToString() ?? "") ?? "";
                        if (txt != "") sheet.Append($"<c r=\"{@ref}\" s=\"{s}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{txt}</t></is></c>");
                        break;
                }
            }
            sheet.Append("</row>");
        }
        sheet.Append("</sheetData><pageSetup orientation=\"landscape\"/></worksheet>");

        const string styles = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<fonts count=\"4\"><font><sz val=\"10\"/><name val=\"Arial\"/></font><font><b/><sz val=\"10\"/><name val=\"Arial\"/></font>" +
            "<font><b/><sz val=\"14\"/><name val=\"Arial\"/></font><font><i/><sz val=\"9\"/><name val=\"Arial\"/></font></fonts>" +
            "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFEDEDED\"/></patternFill></fill></fills>" +
            "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"8\">" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
            "<xf numFmtId=\"4\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
            "<xf numFmtId=\"4\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
            "<xf numFmtId=\"4\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
            "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Put(string nome, string conteudo)
            {
                var e = zip.CreateEntry(nome, CompressionLevel.Optimal);
                using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
                w.Write(conteudo);
            }
            Put("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>");
            Put("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Put("xl/workbook.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Relatório\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Put("xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
            Put("xl/styles.xml", styles);
            Put("xl/worksheets/sheet1.xml", sheet.ToString());
        }
        return ms.ToArray();
    }
}
