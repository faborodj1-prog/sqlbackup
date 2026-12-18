using System.Globalization;

namespace SqlXmlColetor.Relatorios;

// Modelo neutro de relatório: os 5 relatórios são montados UMA vez nestes blocos
// e depois desenhados em HTML (tela/impressão), PDF e Excel.

internal enum Alinha { Esq, Dir, Centro }
internal enum Estilo { Normal, Negrito, Total, Destaque }

internal abstract record RBloco;

/// <summary>Cabeçalho que se repete em todas as páginas (até o próximo RCabecalho).</summary>
internal sealed record RCabecalho(string Titulo, string Emitente, string Periodo) : RBloco;

/// <summary>Nível 1 = caixa da data; 2 = modelo (NFC-e / NF-e); 3 = subtítulo em negrito.</summary>
internal sealed record RSecao(string Texto, int Nivel) : RBloco;

/// <summary>Linha de pares rótulo/valor (ex.: Número, Data, Cliente).</summary>
internal sealed record RPares(List<(string Rotulo, string Valor)> Itens) : RBloco;

internal sealed record RLinha(object?[] Celulas, Estilo Estilo = Estilo.Normal);

internal sealed record RTabela(string[] Colunas, Alinha[] Alinhamento, double[] Larguras, List<RLinha> Linhas,
                               bool Cabecalho = true) : RBloco;

internal sealed record RNota(string Texto) : RBloco;
internal sealed record RQuebra() : RBloco;

internal sealed class Relatorio
{
    public string Titulo = "";
    public List<RBloco> Blocos = new();
    /// <summary>Documentos do filtro que não têm XML no banco local (não entram nos totais).</summary>
    public int SemXml;
    public int Documentos;
    public string Nome => Titulo.Replace(' ', '_').Replace("Á", "A").Replace("É", "E").Replace("Í", "I").Replace("Ã", "A").Replace("Ç", "C");
}

internal static class Fmt
{
    public static readonly CultureInfo Br = new("pt-BR");

    public static string Texto(object? v) => v switch
    {
        null       => "",
        decimal d  => d.ToString("#,##0.00", Br),
        double d   => d.ToString("#,##0.00", Br),
        int i      => i.ToString(Br),
        long l     => l.ToString(Br),
        DateTime t => t.ToString("dd/MM/yyyy HH:mm:ss", Br),
        _          => v.ToString() ?? "",
    };

    public static string Cnpj(string? s)
    {
        var d = ColetorDb.Digitos(s);
        return d.Length == 14 ? Convert.ToUInt64(d).ToString(@"00\.000\.000\/0000\-00")
             : d.Length == 11 ? Convert.ToUInt64(d).ToString(@"000\.000\.000\-00")
             : s ?? "";
    }
}
