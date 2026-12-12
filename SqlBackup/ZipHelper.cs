using System.IO.Compression;

namespace SqlBackup
{
    public static class ZipHelper
    {
        // ----------------------------------------------------------------
        // Compacta toda uma pasta em um único ZIP
        // ----------------------------------------------------------------
        public static void CompactarPasta(string pastaOrigem, string zipDestino)
        {
            Logger.Info($"Compactando '{pastaOrigem}' -> '{zipDestino}'");

            Directory.CreateDirectory(Path.GetDirectoryName(zipDestino)!);

            if (File.Exists(zipDestino))
            {
                File.Delete(zipDestino);
                Logger.Info("ZIP anterior removido.");
            }

            ZipFile.CreateFromDirectory(pastaOrigem, zipDestino, CompressionLevel.Optimal, false);
            Logger.Ok($"ZIP criado: {Path.GetFileName(zipDestino)}");
        }

        // ----------------------------------------------------------------
        // Compacta um único arquivo em um ZIP
        // Se o ZIP já existe, sobrescreve (útil para ultimobpkfull.zip)
        // ----------------------------------------------------------------
        public static void CompactarArquivo(string arquivoOrigem, string zipDestino)
        {
            Logger.Info($"Compactando '{Path.GetFileName(arquivoOrigem)}' -> '{Path.GetFileName(zipDestino)}'");

            Directory.CreateDirectory(Path.GetDirectoryName(zipDestino)!);

            if (File.Exists(zipDestino))
            {
                File.Delete(zipDestino);
                Logger.Info("ZIP anterior removido (será substituído).");
            }

            using var zip = ZipFile.Open(zipDestino, ZipArchiveMode.Create);
            zip.CreateEntryFromFile(arquivoOrigem, Path.GetFileName(arquivoOrigem), CompressionLevel.Optimal);
            Logger.Ok($"ZIP criado: {Path.GetFileName(zipDestino)} ({new FileInfo(zipDestino).Length / 1_048_576.0:F1} MB)");
        }
        // ----------------------------------------------------------------
        // LimparAntigos — mantém os N ZIPs mais recentes, apaga o resto.
        //
        // LÓGICA CORRETA: baseada em QUANTIDADE, não em idade.
        //
        // Por quê não usar data de corte (DateTime.Now - N dias)?
        //   Se o servidor ficou desligado vários dias, todos os ZIPs
        //   existentes podem ser "antigos" pela data de hoje — e seriam
        //   apagados mesmo sendo os únicos backups disponíveis.
        //
        // Com a lógica por quantidade:
        //   - Ordena os ZIPs por nome DESC (nome = ddMMyyyy — data do ciclo)
        //   - Mantém os N primeiros (mais recentes)
        //   - Apaga o restante
        //   - Se total <= N: não apaga nada
        //
        // maxZips = valor de MaxDiasZip (parâmetro reaproveitado — mesma config)
        // ----------------------------------------------------------------
        // excluirQuebras: quando true, ignora arquivos com prefixo "quebra_" (compatibilidade
        // com clientes que ainda têm quebras antigas na pasta zip\ principal).
        public static void LimparAntigos(string pastaZip, int maxZips, bool excluirQuebras = false)
        {
            Logger.Sep();
            Logger.Info($"Limpeza de ZIPs: mantendo os {maxZips} ciclos mais recentes em: {pastaZip}");

            if (!Directory.Exists(pastaZip))
            {
                Logger.Warn("Pasta de ZIPs não existe. Limpeza ignorada.");
                return;
            }

            // Ordena por DATA EXTRAÍDA do nome DESC — ddMMyyyy.zip ou quebra_ddMMyyyy.zip.
            // NÃO usa ordenação por string: 'q' > qualquer dígito, então quebra_10052026.zip
            // viria antes de 22052026.zip e o arquivo antigo seria mantido em lugar do recente.
            // Extrai a parte ddMMyyyy do nome (ignora prefixo "quebra_" se presente) e
            // converte para DateTime para comparação correta por data real do ciclo.
            static DateTime ExtrairDataZip(string path)
            {
                var nome = Path.GetFileNameWithoutExtension(path); // ex: "22052026" ou "quebra_10052026_1321"
                // Remove prefixo "quebra_" se existir
                var dataPart = nome.StartsWith("quebra_", StringComparison.OrdinalIgnoreCase)
                    ? nome["quebra_".Length..]
                    : nome;
                // Extrai apenas os primeiros 8 chars (ddMMyyyy), ignorando sufixo _HHMM de quebras
                if (dataPart.Length > 8) dataPart = dataPart[..8];
                return DateTime.TryParseExact(dataPart, "ddMMyyyy",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var d) ? d : DateTime.MinValue;
            }

            var todos = Directory.GetFiles(pastaZip, "*.zip")
                                 .Where(f => !excluirQuebras ||
                                             !Path.GetFileName(f).StartsWith("quebra_", StringComparison.OrdinalIgnoreCase))
                                 .OrderByDescending(ExtrairDataZip)
                                 .ToList();

            if (todos.Count <= maxZips)
            {
                Logger.Ok($"Total de ZIPs ({todos.Count}) ≤ limite ({maxZips}). Nenhum arquivo removido.");
                return;
            }

            var manter  = todos.Take(maxZips).ToHashSet();
            int removidos = 0;

            foreach (var arq in todos)
            {
                if (manter.Contains(arq)) continue;
                var info = new FileInfo(arq);
                Logger.Info($"Removendo: {info.Name}");
                try   { info.Delete(); removidos++; }
                catch (Exception ex) { Logger.Warn($"Não foi possível remover {info.Name}: {ex.Message}"); }
            }

            Logger.Ok($"Limpeza concluída. {removidos} removido(s), {manter.Count} mantido(s).");
        }
    
        /// <summary>
        /// Extrai o primeiro .bak encontrado dentro de um ZIP para uma pasta temporária.
        /// Retorna o caminho do .bak extraído, ou null se não encontrar.
        /// </summary>
        public static string? ExtrairBak(string caminhoZip, string pastaDestino)
        {
            Logger.Info($"Descompactando '{caminhoZip}' -> '{pastaDestino}'");
            Directory.CreateDirectory(pastaDestino);

            using var archive = System.IO.Compression.ZipFile.OpenRead(caminhoZip);
            var bakEntry = archive.Entries
                .FirstOrDefault(e => e.Name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase));

            if (bakEntry == null)
            {
                Logger.Error("Nenhum .bak encontrado dentro do ZIP.");
                return null;
            }

            var destino = Path.Combine(pastaDestino, bakEntry.Name);
            bakEntry.ExtractToFile(destino, overwrite: true);
            Logger.Ok($"Extraído: {destino}");
            return destino;
        }

    }
}

// Adicionado para suporte à sincronização de FULL manual
