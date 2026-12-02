using Microsoft.Data.SqlClient;
using System.IO.Compression;

namespace SqlBackupConfig
{
    /// <summary>
    /// Espelho exato do BackupEngine.cs — usado pela aba de Teste.
    /// Toda alteração no motor deve ser replicada aqui.
    /// </summary>
    public class BackupEngineProxy
    {
        private readonly BackupConfigProxy _cfg;
        private string _hoje      = "";
        private string _diaSemana = "";

        public BackupEngineProxy(BackupConfigProxy cfg) => _cfg = cfg;

        // ================================================================
        // ENTRY POINT
        // ================================================================
        public void Executar()
        {
            Sep(); Info($"=== INÍCIO — Banco: {_cfg.DbName} ===");

            _hoje      = CalcularDiaLogico();
            _diaSemana = DiaSemanaAtual();
            Info($"Ciclo: {_hoje} ({_diaSemana}) | Hora: {DateTime.Now:HH:mm}");

            AguardarOperacoes();

            // DBCC apenas no dia/hora configurado
            if (DeveRodarDbcc())
                if (!VerificarIntegridade()) { RotinaCorrupcao(); return; }

            // Compacta o dia anterior (busca T-1 até T-MAX)
            CompactarDiaAnterior();

            // Rotina do dia de hoje
            BackupHoje();

            // Índices no dia/hora configurado
            if (DeveRodarIndices())
                ReorganizarIndices();

            ZipHelper2.LimparAntigos(_cfg.PastaZip, _cfg.MaxDiasZip);

            Sep(); Ok("=== FIM DA ROTINA ===");
        }

        // ================================================================
        // DIA LÓGICO (v20 — idêntico ao BackupEngine.cs)
        //
        // O ciclo começa no momento em que um FULL é executado:
        //   dia ∈ DiasFull  AND  hora >= HoraFull
        //
        // Varre para trás (até 60 dias) procurando o último dia de FULL
        // cuja HoraFull já passou. O dia lógico SÓ muda quando um novo
        // FULL é executado, independente de quantos dias corridos se passaram.
        // ================================================================
        private string CalcularDiaLogico()
        {
            var agora = DateTime.Now;

            if (!TimeSpan.TryParse(_cfg.HoraFull, out var horaFull))
                horaFull = new TimeSpan(1, 0, 0); // fallback 01:00

            var diasFull = _cfg.DiasFull;

            for (int i = 0; i <= 60; i++)
            {
                var data    = agora.Date.AddDays(-i);
                var nomeDia = DiaNomePt(data.DayOfWeek);

                if (!diasFull.Contains(nomeDia)) continue;

                var fullPlanejado = data.Add(horaFull);
                if (agora >= fullPlanejado)
                {
                    Info($"Início do ciclo detectado: {data:dd/MM/yyyy} ({nomeDia}) às {horaFull:hh\\:mm}");
                    return data.ToString("ddMMyyyy");
                }
            }

            Warn("Não foi possível determinar o início do ciclo. Usando data atual como fallback.");
            return agora.Date.ToString("ddMMyyyy");
        }

        private static string DiaNomePt(DayOfWeek dow) => dow switch
        {
            DayOfWeek.Sunday    => "Domingo",
            DayOfWeek.Monday    => "Segunda",
            DayOfWeek.Tuesday   => "Terça",
            DayOfWeek.Wednesday => "Quarta",
            DayOfWeek.Thursday  => "Quinta",
            DayOfWeek.Friday    => "Sexta",
            DayOfWeek.Saturday  => "Sábado",
            _                   => ""
        };

        private static string DiaSemanaAtual() => DiaNomePt(DateTime.Now.DayOfWeek);

        // ================================================================
        // AGUARDAR OPERAÇÕES
        // ================================================================
        private void AguardarOperacoes()
        {
            Sep(); Info("Verificando operações BACKUP/RESTORE em andamento...");
            while (true)
            {
                int ops = Convert.ToInt32(Scalar(
                    "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE command LIKE 'BACKUP%' OR command LIKE 'RESTORE%'"));
                if (ops == 0) { Ok("Livre para prosseguir."); break; }
                Warn($"{ops} operação(ões) em andamento. Aguardando 30s...");
                Thread.Sleep(30_000);
            }
        }

        // ================================================================
        // COMPACTAR DIA ANTERIOR
        // Busca T-1, T-2 ... T-MAX até achar pasta com _full.bak
        // ================================================================
        private void CompactarDiaAnterior()
        {
            Sep(); Info($"Buscando ciclo anterior para compactar (máx {_cfg.MaxDiasAnteriores} ciclos)...");

            var baseDate = DateTime.ParseExact(_hoje, "ddMMyyyy", null);
            string? diaAnterior   = null;
            string? pastaAnterior = null;

            for (int i = 1; i <= _cfg.MaxDiasAnteriores; i++)
            {
                var data  = baseDate.AddDays(-i).ToString("ddMMyyyy");
                var pasta = Path.Combine(_cfg.PastaBase, $"ciclo_{data}");

                if (!Directory.Exists(pasta)) continue;

                var full = Directory.GetFiles(pasta, $"{_cfg.DbName}_full_*.bak")
                                    .FirstOrDefault();
                if (full == null) continue;

                diaAnterior   = data;
                pastaAnterior = pasta;
                Info($"Ciclo anterior encontrado: ciclo_{data} (T-{i})");
                break;
            }

            if (diaAnterior == null)
            {
                Info("Nenhum ciclo anterior encontrado. Nada a compactar.");
                return;
            }

            var fullRef   = Directory.GetFiles(pastaAnterior!, $"{_cfg.DbName}_full_*.bak")
                                     .OrderByDescending(f => f).First();
            var infoMsdb  = GetUltimoBackupMsdb();
            var dataLocal = new FileInfo(fullRef).LastWriteTime;

            if (infoMsdb != null && infoMsdb.IsFull && infoMsdb.DataFim > dataLocal)
            {
                Alert($"Rotina quebrada detectada no ciclo anterior ({diaAnterior})!");
                CompactarCicloQuebrado(pastaAnterior!, diaAnterior!, infoMsdb, fullRef, dataLocal);
            }
            else
            {
                CompactarCicloNormal(pastaAnterior!, diaAnterior!);
            }
        }

        private void CompactarPastaDia(string pasta, string data, bool quebra = false)
        {
            Directory.CreateDirectory(_cfg.PastaZip);

            var nomeZip = quebra ? $"quebra_{data}.zip" : $"{data}.zip";
            var zipPath = Path.Combine(_cfg.PastaZip, nomeZip);

            Info($"Compactando {data} → {nomeZip}");
            ZipHelper2.CompactarPasta(pasta, zipPath);
            Ok($"Compactado: {nomeZip}");

            Directory.Delete(pasta, recursive: true);
            Info($"Pasta removida: ciclo_{data}");
        }

        // ================================================================
        // BACKUP DE HOJE
        // ================================================================
        private void BackupHoje()
        {
            Sep(); Info($"Iniciando rotina do ciclo: ciclo_{_hoje}");

            var pastaHoje = Path.Combine(_cfg.PastaBase, $"ciclo_{_hoje}");
            Directory.CreateDirectory(pastaHoje);

            // Procura qualquer _full_*.bak já existente na pasta do ciclo
            var fullExistente = Directory.GetFiles(pastaHoje, $"{_cfg.DbName}_full_*.bak")
                                         .OrderByDescending(f => f)
                                         .FirstOrDefault();

            // Sem nenhum full → cria FULL com nome do ciclo atual
            if (fullExistente == null)
            {
                var fullNome = Path.Combine(pastaHoje, $"{_cfg.DbName}_full_{_hoje}.bak");
                Info("FULL do ciclo não encontrado. Criando...");
                CriarNovoFull(fullNome);
                return;
            }

            var fullHoje  = fullExistente;
            var infoMsdb  = GetUltimoBackupMsdb();
            var dataLocal = new FileInfo(fullHoje).LastWriteTime;

            if (infoMsdb == null)
            {
                Info("Sem registro no msdb. Gerando incremental.");
                CriarIncremental(pastaHoje);
                return;
            }

            var caminhoMsdb  = Path.GetFullPath(infoMsdb.Caminho).ToUpperInvariant();
            var caminhoLocal = Path.GetFullPath(fullHoje).ToUpperInvariant();

            Info($"msdb  → [{infoMsdb.Tipo}] {infoMsdb.DataFim:dd/MM/yyyy HH:mm} | {caminhoMsdb}");
            Info($"Local → {dataLocal:dd/MM/yyyy HH:mm} | {caminhoLocal}");

            // Mesmo arquivo → sincronizado
            if (caminhoMsdb == caminhoLocal)
            {
                Ok("msdb aponta para o arquivo local. Sincronizado. Gerando incremental.");
                CriarIncremental(pastaHoje);
                return;
            }

            // Diferencial externo → base local ainda válida
            if (infoMsdb.IsDiferencial)
            {
                Info("Backup externo é DIFERENCIAL. Base local ainda válida. Gerando incremental.");
                CriarIncremental(pastaHoje);
                return;
            }

            // msdb não é mais recente → incremental
            if (infoMsdb.DataFim <= dataLocal)
            {
                Ok("Local está atualizado. Gerando incremental.");
                CriarIncremental(pastaHoje);
                return;
            }

            // ── FULL externo mais recente → QUEBRA DE ROTINA ─────────
            Alert("FULL externo mais recente detectado — QUEBRA DE ROTINA!");
            Info($"SQL: {infoMsdb.DataFim:dd/MM/yyyy HH:mm} > Local: {dataLocal:dd/MM/yyyy HH:mm}");
            QuebrarCiclo(infoMsdb, pastaHoje, _hoje);
        }

        // ================================================================
        // QUEBRAR CICLO (proxy)
        //
        // Diferencial final NÃO é gerado: o SQL Server já apontou para o
        // FULL externo. Um diferencial gerado agora seria baseado nele,
        // não no FULL do ciclo, ficando inconsistente dentro do ZIP.
        // ================================================================
        private void QuebrarCiclo(BackupInfoProxy infoMsdb, string pastaHoje, string diaHoje)
        {
            Sep();
            Alert("QUEBRA DE CICLO — FULL externo detectado");

            // Passo 1: Marca e compacta como quebrado (sem diferencial final)
            Info("Passo 1/3 — Compactando ciclo quebrado...");
            File.WriteAllText(Path.Combine(pastaHoje, "rotinaquebrada.txt"),
                $"FULL externo detectado em {DateTime.Now:dd/MM/yyyy HH:mm}\r\n" +
                $"msdb  : {infoMsdb.DataFim:dd/MM/yyyy HH:mm} | {infoMsdb.Caminho}\r\n" +
                $"Ciclo : {diaHoje}\r\n" +
                $"Obs   : diferencial final nao gerado — SQL Server ja aponta para FULL externo.\r\n" +
                $"        Os arquivos deste ZIP (FULL + incrementais) sao restauraveis entre si.\r\n");
            CompactarPastaDia(pastaHoje, diaHoje, quebra: true);

            // Passo 2: Recria pasta
            Info("Passo 2/3 — Recriando pasta para novo ciclo...");
            Directory.CreateDirectory(pastaHoje);

            // Passo 3: Sincroniza FULL externo
            Info("Passo 3/3 — Sincronizando FULL externo...");
            var fullNovo = Path.Combine(pastaHoje, $"{_cfg.DbName}_full_{diaHoje}.bak");
            SincronizarFullExterno(infoMsdb, pastaHoje, fullNovo);
            Alert("Quebra de ciclo concluída. Novo ciclo iniciado.");
        }

        private void CompactarCicloNormal(string pasta, string data)
        {
            Info("Gerando diferencial final antes de compactar...");
            var stamp    = DateTime.Now.ToString("ddMMyy_HHmm");
            var finalBak = Path.Combine(pasta, $"{_cfg.DbName}_final_{stamp}.bak");
            try   { BackupDiferencial(finalBak); Ok($"Diferencial final: {Path.GetFileName(finalBak)}"); }
            catch (Exception ex) { Warn($"Diferencial final falhou: {ex.Message}"); }
            CompactarPastaDia(pasta, data);
        }

        private void CompactarCicloQuebrado(string pasta, string data,
            BackupInfoProxy infoMsdb, string fullRef, DateTime dataLocal)
        {
            // Diferencial final NÃO é gerado — SQL Server já aponta para FULL externo.
            // ZIP conterá apenas o que é restaurável: FULL original + incrementais do ciclo.
            Info("Compactando ciclo quebrado (sem diferencial final — SQL Server ja aponta para FULL externo)...");

            File.WriteAllText(Path.Combine(pasta, "rotinaquebrada.txt"),
                $"FULL externo detectado em {DateTime.Now:dd/MM/yyyy HH:mm}\r\n" +
                $"msdb  : {infoMsdb.DataFim:dd/MM/yyyy HH:mm} | {infoMsdb.Caminho}\r\n" +
                $"Local : {dataLocal:dd/MM/yyyy HH:mm} | {fullRef}\r\n" +
                $"Obs   : diferencial final nao gerado — SQL Server ja aponta para FULL externo.\r\n" +
                $"        Os arquivos deste ZIP (FULL + incrementais) sao restauraveis entre si.\r\n");

            CompactarPastaDia(pasta, data, quebra: true);
        }

        // SINCRONIZAR FULL EXTERNO
        // ================================================================
        private void SincronizarFullExterno(BackupInfoProxy info, string pastaHoje, string fullDestino)
        {
            Info($"Caminho registrado no msdb: {info.Caminho}");

            string? fonte = null;
            string? temp  = null;

            if (File.Exists(info.Caminho))
            {
                fonte = info.Caminho;
                Ok($".bak encontrado: {fonte}");
            }
            else
            {
                var zip = Path.ChangeExtension(info.Caminho, ".zip");
                if (File.Exists(zip))
                {
                    Info($".zip encontrado: {zip}. Descompactando...");
                    temp  = Path.Combine(Path.GetTempPath(), $"sqlbk_{Guid.NewGuid():N}");
                    fonte = ZipHelper2.ExtrairBak(zip, temp);
                }
            }

            try
            {
                if (fonte == null)
                {
                    // FULL externo não encontrado → gera novo FULL local
                    Warn("FULL externo não encontrado (.bak/.zip inexistentes).");
                    Info("Iniciando novo ciclo com FULL gerado localmente...");
                    try
                    {
                        CriarNovoFull(fullDestino);
                        Ok("Novo ciclo iniciado com FULL local.");
                    }
                    catch (Exception exFull)
                    {
                        Warn($"[ERRO] Falha crítica ao gerar FULL após quebra: {exFull.Message}");
                        Warn("Pasta do ciclo está vazia. Verifique o SQL Server.");
                    }
                    return;
                }

                // FULL externo encontrado → copia como base do novo ciclo
                Info($"Copiando FULL externo → {Path.GetFileName(fullDestino)}");
                File.Copy(fonte, fullDestino, overwrite: true);
                Ok("FULL externo sincronizado. Novo ciclo iniciado.");
            }
            finally
            {
                if (temp != null && Directory.Exists(temp))
                    Directory.Delete(temp, recursive: true);
            }
        }

        // ================================================================
        // FULL / INCREMENTAL
        // ================================================================
        private void CriarNovoFull(string destino)
        {
            Info($"BACKUP FULL → {destino}");
            NonQuery($"BACKUP DATABASE [{_cfg.DbName}] TO DISK='{destino}' WITH INIT, STATS=10", 7200);
            Ok("FULL concluído.");
        }

        private void CriarIncremental(string pasta)
        {
            var dest = Path.Combine(pasta, $"{_cfg.DbName}_inc_{DateTime.Now:ddMMyy_HHmm}.bak");
            Info($"BACKUP DIFERENCIAL → {Path.GetFileName(dest)}");
            NonQuery($"BACKUP DATABASE [{_cfg.DbName}] TO DISK='{dest}' WITH DIFFERENTIAL, STATS=10", 7200);
            Ok("Incremental concluído.");
        }

        // Diferencial com destino fixo — usado nos finais de ciclo
        private void BackupDiferencial(string destino)
        {
            Info($"BACKUP DIFERENCIAL FINAL → {Path.GetFileName(destino)}");
            NonQuery($"BACKUP DATABASE [{_cfg.DbName}] TO DISK='{destino}' WITH DIFFERENTIAL, STATS=10", 7200);
            Ok("Diferencial final concluído.");
        }

        // ================================================================
        // DBCC
        // ================================================================
        private bool DeveRodarDbcc()
        {
            if (_diaSemana != _cfg.DiaSemanaDbcc) return false;
            if (!TimeSpan.TryParse(_cfg.HoraDbcc, out var h)) return false;
            var agora = DateTime.Now.TimeOfDay;
            return agora >= h && agora < h.Add(TimeSpan.FromHours(_cfg.IntervalHoras));
        }

        private bool VerificarIntegridade()
        {
            Sep(); Info($"DBCC CHECKDB — {_cfg.DbName}");
            var erros = new List<string>();
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.InfoMessage += (_, e) => { foreach (SqlError err in e.Errors) if (err.Class > 10) erros.Add(err.Message); };
            conn.Open();
            using var cmd = new SqlCommand($"DBCC CHECKDB ('{_cfg.DbName}') WITH NO_INFOMSGS, ALL_ERRORMSGS", conn) { CommandTimeout = 7200 };
            try { using var r = cmd.ExecuteReader(); while (r.Read()) erros.Add(r.GetString(0)); }
            catch (Exception ex) { erros.Add(ex.Message); }
            if (erros.Count == 0) { Ok("Banco ÍNTEGRO."); return true; }
            Alert($"BANCO CORROMPIDO! {erros.Count} erro(s)."); return false;
        }

        // ================================================================
        // ROTINA DE CORRUPÇÃO
        // ================================================================
        private void RotinaCorrupcao()
        {
            Sep(); Info($"Copiando até {_cfg.MaxCopias} ZIPs para backup_salvo\\...");
            Directory.CreateDirectory(_cfg.PastaDestino);
            int n = 0;
            if (!Directory.Exists(_cfg.PastaZip)) return;
            var base2 = DateTime.ParseExact(_hoje, "ddMMyyyy", null);
            for (int i = 0; i < _cfg.MaxDiasBusca && n < _cfg.MaxCopias; i++)
            {
                var zip = Path.Combine(_cfg.PastaZip, $"{base2.AddDays(-i):ddMMyyyy}.zip");
                if (!File.Exists(zip)) continue;
                File.Copy(zip, Path.Combine(_cfg.PastaDestino, Path.GetFileName(zip)), true);
                n++; Ok($"Copiado ({n}/{_cfg.MaxCopias}): {Path.GetFileName(zip)}");
            }
            Info($"Corrupção tratada. {n} arquivo(s) copiado(s).");
        }

        // ================================================================
        // ÍNDICES
        // ================================================================
        private bool DeveRodarIndices()
        {
            if (_diaSemana != _cfg.DiaSemanaIndices) return false;
            if (!TimeSpan.TryParse(_cfg.HoraIndices, out var h)) return false;
            var agora = DateTime.Now.TimeOfDay;
            return agora >= h && agora < h.Add(TimeSpan.FromHours(_cfg.IntervalHoras));
        }

        private void ReorganizarIndices()
        {
            Sep(); Info($"Reorganização de índices — Mín: {_cfg.ThresholdFragmentacao}% | Rebuild: {_cfg.ThresholdRebuild}%");

            // OBJECT_SCHEMA_NAME garante o schema correto — não assume dbo fixo
            var sql = $@"SELECT
                    OBJECT_SCHEMA_NAME(ips.object_id) AS schema_name,
                    OBJECT_NAME(ips.object_id)        AS table_name,
                    i.name                            AS index_name,
                    ips.avg_fragmentation_in_percent
                FROM sys.dm_db_index_physical_stats(DB_ID('{_cfg.DbName}'),NULL,NULL,NULL,'LIMITED') ips
                INNER JOIN sys.indexes i ON ips.object_id=i.object_id AND ips.index_id=i.index_id
                WHERE ips.index_id>0 AND ips.avg_fragmentation_in_percent>={_cfg.ThresholdFragmentacao}
                ORDER BY ips.avg_fragmentation_in_percent DESC";

            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            var indices = new List<(string S, string T, string I, double F)>();
            using (var cmd = new SqlCommand(sql, conn) { CommandTimeout = 300 })
            using (var r   = cmd.ExecuteReader())
                while (r.Read()) indices.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetDouble(3)));

            if (indices.Count == 0) { Ok($"Nenhum índice com fragmentação ≥ {_cfg.ThresholdFragmentacao}%."); return; }
            Info($"{indices.Count} índice(s) a tratar.");

            foreach (var (schema, tabela, indice, frag) in indices)
            {
                var op = frag >= _cfg.ThresholdRebuild ? "REBUILD" : "REORGANIZE";
                Info($"  [{frag:F1}%] [{schema}].[{tabela}].[{indice}] → {op}");
                try
                {
                    new SqlCommand($"ALTER INDEX [{indice}] ON [{_cfg.DbName}].[{schema}].[{tabela}] {op}", conn)
                        { CommandTimeout = 3600 }.ExecuteNonQuery();
                    Ok($"  ✔ [{schema}].[{tabela}].[{indice}]");
                }
                catch (Exception ex) { Warn($"  ⚠ [{schema}].[{tabela}].[{indice}]: {ex.Message}"); }
            }
            Ok("Reorganização concluída.");
        }

        // ================================================================
        // SQL HELPERS
        // ================================================================
        private object Scalar(string sql)
        {
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 60 };
            return cmd.ExecuteScalar() ?? 0;
        }

        private void NonQuery(string sql, int timeout = 60)
        {
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeout };
            cmd.ExecuteNonQuery();
        }

        private BackupInfoProxy? GetUltimoBackupMsdb()
        {
            var sql = $@"SELECT TOP 1 bs.[type], bmf.physical_device_name, bs.backup_finish_date
                FROM msdb.dbo.backupset bs
                INNER JOIN msdb.dbo.backupmediafamily bmf ON bs.media_set_id=bmf.media_set_id
                WHERE bs.database_name='{_cfg.DbName}' AND bs.[type] IN ('D','I')
                ORDER BY bs.backup_finish_date DESC";
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 60 };
            using var r   = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new BackupInfoProxy(r.GetString(0), r.GetString(1), r.GetDateTime(2));
        }

        // ── LOG ──────────────────────────────────────────────────────
        private void Info(string m)  => LoggerProxy.Escrever($"  {DateTime.Now:HH:mm:ss}  {m}", "INFO");
        private void Ok(string m)    => LoggerProxy.Escrever($"  {DateTime.Now:HH:mm:ss}  ✔ {m}", "OK");
        private void Warn(string m)  => LoggerProxy.Escrever($"  {DateTime.Now:HH:mm:ss}  ⚠ {m}", "WARN");
        private void Alert(string m) => LoggerProxy.Escrever($"  {DateTime.Now:HH:mm:ss}  ⚡ {m}", "ALERT");
        private void Sep()           => LoggerProxy.Escrever($"  {"─",56}", "SEP");
    }

    // ── DTOs ─────────────────────────────────────────────────────────
    public record BackupInfoProxy(string Tipo, string Caminho, DateTime DataFim)
    {
        public bool IsFull        => Tipo == "D";
        public bool IsDiferencial => Tipo == "I";
    }

    // ── ZipHelper inline (sem dependência do projeto SqlBackup) ──────
    public static class ZipHelper2
    {
        public static void CompactarPasta(string pasta, string zipDestino)
        {
            if (File.Exists(zipDestino)) File.Delete(zipDestino);
            ZipFile.CreateFromDirectory(pasta, zipDestino);
        }

        public static string? ExtrairBak(string zip, string destino)
        {
            Directory.CreateDirectory(destino);
            using var a = ZipFile.OpenRead(zip);
            var entry = a.Entries.FirstOrDefault(e => e.Name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;
            var path = Path.Combine(destino, entry.Name);
            entry.ExtractToFile(path, overwrite: true);
            return path;
        }

        // Mantém os N ZIPs mais recentes — mesma lógica do ZipHelper.cs do motor
        // (por quantidade, não por data de corte — evita apagar backups
        //  quando o servidor fica desligado vários dias)
        public static void LimparAntigos(string pastaZip, int maxZips)
        {
            if (!Directory.Exists(pastaZip)) return;
            var todos = Directory.GetFiles(pastaZip, "*.zip")
                                 .OrderByDescending(f => Path.GetFileName(f))
                                 .ToList();
            if (todos.Count <= maxZips) return;
            var manter = todos.Take(maxZips).ToHashSet();
            foreach (var f in todos)
            {
                if (manter.Contains(f)) continue;
                try { File.Delete(f); } catch { }
            }
        }
    }
}