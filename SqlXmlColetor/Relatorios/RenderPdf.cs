using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace SqlXmlColetor.Relatorios;

/// <summary>PDF A4 retrato desenhado direto com PDFsharp (paginação própria, cabeçalho de colunas repetido).</summary>
internal sealed class RenderPdf
{
    private const double PageW = 595, PageH = 842, ML = 28, MR = 28, MT = 28, MB = 36;
    private const double W = PageW - ML - MR;
    private const double RowH = 10.4;

    private readonly PdfDocument _doc = new();
    private PdfPage? _page;
    private XGraphics? _g;
    private double _y;
    private int _pagina;
    private RCabecalho? _cab;
    private RTabela? _colHeader;

    private readonly XFont _fReg   = new("Arial", 7.6, XFontStyleEx.Regular);
    private readonly XFont _fBold  = new("Arial", 7.6, XFontStyleEx.Bold);
    private readonly XFont _fSmall = new("Arial", 7.0, XFontStyleEx.Regular);
    private readonly XFont _fHead  = new("Arial", 7.0, XFontStyleEx.Regular);
    private readonly XFont _fSec   = new("Arial", 9.0, XFontStyleEx.Bold);
    private readonly XFont _fTit   = new("Arial", 13, XFontStyleEx.Bold);
    private readonly XFont _fEmit  = new("Arial", 9, XFontStyleEx.Bold);
    private readonly XFont _fNota  = new("Arial", 7.6, XFontStyleEx.Italic);
    private static readonly XBrush Azul = new XSolidBrush(XColor.FromArgb(26, 35, 126));
    private static readonly XBrush Cinza = new XSolidBrush(XColor.FromArgb(240, 240, 240));

    public static byte[] Gerar(Relatorio rel)
    {
        var r = new RenderPdf();
        r._doc.Info.Title   = rel.Titulo;
        r._doc.Info.Creator = "XML Coletor";
        foreach (var b in rel.Blocos) r.Desenhar(b);
        r.FecharPagina();
        using var ms = new MemoryStream();
        r._doc.Save(ms, false);
        return ms.ToArray();
    }

    // ── Página ────────────────────────────────────────────────────────────────
    private void FecharPagina()
    {
        if (_g == null) return;
        var rod = $"Página {_pagina}";
        _g.DrawString(rod, _fSmall, XBrushes.Black, PageW - MR - _g.MeasureString(rod, _fSmall).Width, PageH - 24);
        _g.DrawString("XML Coletor", _fSmall, XBrushes.Gray, ML, PageH - 24);
        _g.Dispose(); _g = null;
    }

    private void NovaPagina()
    {
        FecharPagina();
        _page = _doc.AddPage();
        _page.Size = PdfSharp.PageSize.A4;
        _g = XGraphics.FromPdfPage(_page);
        _pagina++;
        _y = MT;
        if (_cab != null)
        {
            Centro(_cab.Titulo, _fTit, _y); _y += 17;
            if (_cab.Emitente != "") { Centro(_cab.Emitente, _fEmit, _y); _y += 12; }
            _g.DrawString($"Emitido em {DateTime.Now:dd/MM/yyyy HH:mm}   ·   {_cab.Periodo}", _fSmall, XBrushes.Black, ML, _y);
            _y += 10;
            _g.DrawLine(new XPen(XColors.Black, 1.4), ML, _y, PageW - MR, _y);
            _y += 4;
        }
        if (_colHeader != null) CabecalhoColunas(_colHeader, null);
    }

    private void Garantir(double h) { if (_g == null || _y + h > PageH - MB) NovaPagina(); }

    private void Centro(string txt, XFont f, double y)
    {
        var w = _g!.MeasureString(txt, f).Width;
        _g.DrawString(txt, f, XBrushes.Black, (PageW - w) / 2, y);
    }

    private string Cabe(string s, XFont f, double max)
    {
        if (s == "" || _g!.MeasureString(s, f).Width <= max) return s;
        int lo = 0, hi = s.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_g.MeasureString(s[..mid] + "…", f).Width <= max) lo = mid; else hi = mid - 1;
        }
        return lo == 0 ? "" : s[..lo] + "…";
    }

    // ── Blocos ────────────────────────────────────────────────────────────────
    private void Desenhar(RBloco b)
    {
        switch (b)
        {
            case RCabecalho c:
                _cab = c; _colHeader = null; NovaPagina(); break;

            case RSecao s:
                if (_g == null) NovaPagina();
                if (s.Nivel == 1)
                {
                    Garantir(34);
                    var w = _g!.MeasureString(s.Texto, _fSec).Width + 14;
                    _y += 4;
                    _g.DrawRectangle(XBrushes.Black, ML + 1.8, _y + 1.8, w, 15);     // sombra
                    _g.DrawRectangle(XPens.Black, XBrushes.White, ML, _y, w, 15);
                    _g.DrawString(s.Texto, _fSec, XBrushes.Black, ML + 7, _y + 11);
                    _y += 22;
                }
                else
                {
                    Garantir(34);
                    _y += s.Nivel == 2 ? 3 : 7;
                    _g!.DrawString(s.Texto, _fSec, s.Nivel == 2 ? Azul : XBrushes.Black, ML, _y + 8);
                    _y += 13;
                }
                break;

            case RPares p:
                if (_g == null) NovaPagina();
                Garantir(40);                               // evita cabeçalho de nota sozinho no fim da página
                {
                    double x = ML; _y += 3;
                    foreach (var (rot, val) in p.Itens)
                    {
                        var r = rot + ": ";
                        var v = val;
                        var wr = _g!.MeasureString(r, _fBold).Width;
                        var maxV = W - wr;
                        v = Cabe(v, _fReg, Math.Min(maxV, 190));
                        var wv = _g.MeasureString(v, _fReg).Width;
                        if (x + wr + wv > ML + W && x > ML) { x = ML; _y += RowH; }
                        _g.DrawString(r, _fBold, XBrushes.Black, x, _y + 8);
                        _g.DrawString(v, _fReg, XBrushes.Black, x + wr, _y + 8);
                        x += wr + wv + 18;
                    }
                    _y += RowH + 1;
                }
                break;

            case RTabela t: Tabela(t); break;

            case RNota n:
                if (_g == null) NovaPagina();
                _y += 5;
                foreach (var linha in Quebrar(n.Texto, _fNota, W))
                {
                    Garantir(RowH + 2);
                    _g!.DrawString(linha, _fNota, XBrushes.Black, ML, _y + 8);
                    _y += RowH;
                }
                break;

            case RQuebra: NovaPagina(); break;
        }
    }

    private IEnumerable<string> Quebrar(string txt, XFont f, double largura)
    {
        var atual = "";
        foreach (var palavra in txt.Split(' '))
        {
            var teste = atual == "" ? palavra : atual + " " + palavra;
            if (_g!.MeasureString(teste, f).Width > largura && atual != "") { yield return atual; atual = palavra; }
            else atual = teste;
        }
        if (atual != "") yield return atual;
    }

    private static double[] Xs(RTabela t, out double[] ws)
    {
        var soma = t.Larguras.Sum();
        ws = t.Larguras.Select(l => l * W / soma).ToArray();
        var xs = new double[ws.Length];
        double x = ML;
        for (int i = 0; i < ws.Length; i++) { xs[i] = x; x += ws[i]; }
        return xs;
    }

    private void Celula(string txt, XFont f, XBrush br, double x, double w, Alinha a, double y)
    {
        txt = Cabe(txt, f, w - 3);
        if (txt == "") return;
        var tw = _g!.MeasureString(txt, f).Width;
        var px = a == Alinha.Dir ? x + w - tw - 1.5 : a == Alinha.Centro ? x + (w - tw) / 2 : x + 1.5;
        _g.DrawString(txt, f, br, px, y + 7.6);
    }

    private void CabecalhoColunas(RTabela t, object? _)
    {
        var xs = Xs(t, out var ws);
        for (int i = 0; i < t.Colunas.Length; i++)
        {
            Celula(t.Colunas[i], _fHead, XBrushes.Black, xs[i], ws[i], t.Alinhamento[i], _y);
            var tw = Math.Min(ws[i] - 3, _g!.MeasureString(t.Colunas[i], _fHead).Width);
            if (t.Colunas[i] != "")
            {
                var lx = t.Alinhamento[i] == Alinha.Dir ? xs[i] + ws[i] - tw - 1.5 : xs[i] + 1.5;
                _g.DrawLine(XPens.Black, lx, _y + 9.2, lx + tw, _y + 9.2);
            }
        }
        _y += RowH + 1.5;
    }

    private void Tabela(RTabela t)
    {
        if (_g == null) NovaPagina();
        var temCab = t.Cabecalho && t.Colunas.Any(c => c != "");

        // tabela só com cabeçalho no início do relatório = cabeçalho de colunas repetido em cada página
        if (t.Linhas.Count == 0)
        {
            if (temCab) { _colHeader = t; Garantir(RowH * 2); CabecalhoColunas(t, null); }
            return;
        }

        Garantir(RowH * (temCab ? 3 : 2) + 2);
        if (temCab) CabecalhoColunas(t, null);

        var xs = Xs(t, out var ws);
        foreach (var l in t.Linhas)
        {
            if (_y + RowH + 2 > PageH - MB)
            {
                NovaPagina();
                if (temCab && _colHeader != t) CabecalhoColunas(t, null);
            }
            var bold = l.Estilo != Estilo.Normal;
            var f = bold ? _fBold : _fReg;
            if (l.Estilo == Estilo.Destaque)
            {
                _g!.DrawRectangle(new XPen(XColors.Black, 0.8), Cinza, ML, _y, W, RowH + 1);
            }
            else if (l.Estilo == Estilo.Total)
                _g!.DrawLine(XPens.Black, ML, _y, ML + W, _y);

            for (int i = 0; i < t.Colunas.Length; i++)
                Celula(Fmt.Texto(i < l.Celulas.Length ? l.Celulas[i] : null), f, XBrushes.Black, xs[i], ws[i], t.Alinhamento[i], _y);
            _y += l.Estilo == Estilo.Destaque ? RowH + 3 : RowH;
        }
        _y += 4;
    }
}
