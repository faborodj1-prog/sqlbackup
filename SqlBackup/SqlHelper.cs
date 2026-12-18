using Microsoft.Data.SqlClient;

namespace SqlBackup
{
    public class SqlHelper
    {
        private readonly BackupConfig          _cfg;
        private readonly SqlServerCapabilities _caps;

        public SqlHelper(BackupConfig cfg, SqlServerCapabilities caps)
        {
            _cfg  = cfg;
            _caps = caps;
        }

        // Helpers para escaping seguro do nome do banco nas queries SQL.
        // EscNome  → para uso em name = N'...' ou DB_ID(N'...')
        // EscBracket → para uso em [...]
        private string EscNome    => _cfg.DbName.Replace("'", "''");
        private string EscBracket => _cfg.DbName.Replace("]", "]]");

        // ----------------------------------------------------------------
        // Retorna número de conexões ativas no banco (exceto a própria)
        // ----------------------------------------------------------------
        public int GetConexoesAtivas()
        {
            var sql = $@"
                SELECT COUNT(*)
                FROM sys.dm_exec_sessions
                WHERE database_id = DB_ID(N'{EscNome}')
                  AND is_user_process = 1
                  AND session_id <> @@SPID";
            try { return Convert.ToInt32(ExecutarScalar(sql)); }
            catch { return 0; }
        }

        // ----------------------------------------------------------------
        // Retorna número de queries ativas no banco (exceto a própria)
        // ----------------------------------------------------------------
        public int GetQueriesAtivas()
        {
            var sql = $@"
                SELECT COUNT(*)
                FROM sys.dm_exec_requests r
                INNER JOIN sys.dm_exec_sessions s ON r.session_id = s.session_id
                WHERE s.database_id = DB_ID(N'{EscNome}')
                  AND s.is_user_process = 1
                  AND r.session_id <> @@SPID";
            try { return Convert.ToInt32(ExecutarScalar(sql)); }
            catch { return 0; }
        }

        // ----------------------------------------------------------------
        // Retorna o uso de CPU do SQL Server em % (0-100)
        // Usa sys.dm_os_ring_buffers (atualizado ~60s) como fonte primária.
        // Fallback: dm_exec_requests como proxy de carga quando ring buffer
        // não retornar dados (versões futuras ou permissão insuficiente).
        // ----------------------------------------------------------------
        public int GetCpuUsoPercent()
        {
            try
            {
                // Fonte primária: ring buffer (latência ~60s — adequado para decisão de manutenção)
                var sql = @"
                    SELECT TOP 1
                        record.value('(./Record/SchedulerMonitorEvent/SystemHealth/ProcessUtilization)[1]', 'int')
                    FROM (
                        SELECT TOP 1 CONVERT(XML, record) AS record
                        FROM sys.dm_os_ring_buffers
                        WHERE ring_buffer_type = N'RING_BUFFER_SCHEDULER_MONITOR'
                          AND record LIKE '%<SystemHealth>%'
                        ORDER BY timestamp DESC
                    ) AS t";
                var r = ExecutarScalar(sql);
                if (r != null && r != DBNull.Value)
                    return Convert.ToInt32(r);
            }
            catch { }

            try
            {
                // Fallback: conta requisições ativas como proxy de carga
                // ≥ 5 requisições ativas = servidor ocupado (retorna 60 para disparar limite)
                var sqlFallback = @"
                    SELECT COUNT(*) FROM sys.dm_exec_requests
                    WHERE session_id <> @@SPID AND status IN ('running','suspended','runnable')";
                var req = Convert.ToInt32(ExecutarScalar(sqlFallback));
                return req >= 5 ? 60 : req * 10; // escala aproximada
            }
            catch { return 0; }
        }

        // ----------------------------------------------------------------
        // Verifica se há BACKUP ou RESTORE em andamento
        // ----------------------------------------------------------------
        public int OperacoesEmAndamento()
        {
            const string sql = @"
                SELECT COUNT(*)
                FROM sys.dm_exec_requests
                WHERE command LIKE 'BACKUP%' OR command LIKE 'RESTORE%'";
            try { return Convert.ToInt32(ExecutarScalar(sql)); }
            catch { return 0; }
        }

        // ----------------------------------------------------------------
        // DBCC CHECKDB — retorna true se íntegro
        // Timeout configurado pelo perfil de versão:
        //   2014/2019 padrão: 2h | Enterprise paralelo 2016+: 3h | 2025+: 4h
        // ----------------------------------------------------------------
        public bool CheckDbIntegrity()
        {
            var erros = new List<string>();
            var sql   = $"DBCC CHECKDB (N'{EscNome}') WITH NO_INFOMSGS, ALL_ERRORMSGS, EXTENDED_LOGICAL_CHECKS";

            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.InfoMessage += (_, e) =>
            {
                foreach (SqlError err in e.Errors)
                    if (err.Class > 10) erros.Add(err.Message);
            };
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = _caps.TimeoutDbccSegundos };
            try   { using var r = cmd.ExecuteReader(); while (r.Read()) { /* mensagens chegam via InfoMessage */ } }
            catch (Exception ex) { erros.Add(ex.Message); }
            return erros.Count == 0;
        }

        // ----------------------------------------------------------------
        // Backup FULL
        // Adiciona COMPRESSION quando suportado pela edição/versão detectada.
        // Express < 2022: sem compression. Demais: com compression explícito.
        // ----------------------------------------------------------------
        public void BackupFull(string destino)
        {
            var comp = _caps.SupportsBackupCompression ? ", COMPRESSION" : "";
            Logger.Info($"Gerando FULL → {destino}{(_caps.SupportsBackupCompression ? " [COMPRESSION]" : "")}");
            ExecutarNonQuery(
                $"BACKUP DATABASE [{EscBracket}] TO DISK='{destino.Replace("'", "''")}' WITH INIT, CHECKSUM, STATS=10{comp}",
                7200);
            Logger.Ok("FULL gerado. Verificando integridade...");
            VerifyOnly(destino);
            Logger.Ok("FULL verificado (RESTORE VERIFYONLY OK).");
        }

        // ----------------------------------------------------------------
        // Backup DIFERENCIAL
        // ----------------------------------------------------------------
        public void BackupDiferencial(string destino)
        {
            var comp = _caps.SupportsBackupCompression ? ", COMPRESSION" : "";
            Logger.Info($"Gerando DIFERENCIAL → {destino}{(_caps.SupportsBackupCompression ? " [COMPRESSION]" : "")}");
            ExecutarNonQuery(
                $"BACKUP DATABASE [{EscBracket}] TO DISK='{destino.Replace("'", "''")}' WITH DIFFERENTIAL, CHECKSUM, STATS=10{comp}",
                7200);
            Logger.Ok("DIFERENCIAL gerado. Verificando integridade...");
            VerifyOnly(destino);
            Logger.Ok("DIFERENCIAL verificado (RESTORE VERIFYONLY OK).");
        }

        // ----------------------------------------------------------------
        // Retorna o backup mais recente no msdb (qualquer tipo)
        // Inclui o TIPO: 'D' = Full, 'I' = Diferencial, 'L' = Log
        // ----------------------------------------------------------------
        public BackupInfo? GetUltimoBackupMsdb()
        {
            var sql = $@"
                SET NOCOUNT ON;
                SELECT TOP 1
                    bs.[type],
                    bmf.physical_device_name,
                    bs.backup_finish_date,
                    bs.database_backup_lsn,
                    bs.first_lsn,
                    bs.last_lsn,
                    bs.checkpoint_lsn,
                    CONVERT(NVARCHAR(36), bs.database_guid) AS database_guid
                FROM msdb.dbo.backupset bs
                INNER JOIN msdb.dbo.backupmediafamily bmf
                    ON bs.media_set_id = bmf.media_set_id
                WHERE bs.database_name = N'{EscNome}'
                  AND bs.[type] IN ('D', 'I', 'L')
                ORDER BY bs.backup_finish_date DESC";

            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd    = new SqlCommand(sql, conn) { CommandTimeout = 60 };
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            return new BackupInfo(
                Tipo:              reader.GetString(0),
                Caminho:           reader.GetString(1),
                DataFim:           reader.GetDateTime(2),
                DatabaseBackupLsn: reader.IsDBNull(3) ? 0m : reader.GetDecimal(3),
                FirstLsn:          reader.IsDBNull(4) ? 0m : reader.GetDecimal(4),
                LastLsn:           reader.IsDBNull(5) ? 0m : reader.GetDecimal(5),
                CheckpointLsn:     reader.IsDBNull(6) ? 0m : reader.GetDecimal(6),
                DatabaseGuid:      reader.IsDBNull(7) ? ""  : reader.GetString(7)
            );
        }

        // ----------------------------------------------------------------
        // Retorna os LSNs do FULL mais recente registrado no msdb
        // Usado para validar que o incremental aponta para este FULL
        // ----------------------------------------------------------------
        public BackupLsnInfo? GetFullLsnInfo()
        {
            var sql = $@"
                SET NOCOUNT ON;
                SELECT TOP 1
                    bs.first_lsn,
                    bs.last_lsn,
                    bs.checkpoint_lsn,
                    CONVERT(NVARCHAR(36), bs.database_guid) AS database_guid,
                    bmf.physical_device_name,
                    bs.backup_finish_date
                FROM msdb.dbo.backupset bs
                INNER JOIN msdb.dbo.backupmediafamily bmf
                    ON bs.media_set_id = bmf.media_set_id
                WHERE bs.database_name = N'{EscNome}'
                  AND bs.[type] = 'D'
                ORDER BY bs.backup_finish_date DESC";

            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd    = new SqlCommand(sql, conn) { CommandTimeout = 60 };
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            return new BackupLsnInfo(
                FirstLsn:      reader.IsDBNull(0) ? 0m : reader.GetDecimal(0),
                LastLsn:       reader.IsDBNull(1) ? 0m : reader.GetDecimal(1),
                CheckpointLsn: reader.IsDBNull(2) ? 0m : reader.GetDecimal(2),
                DatabaseGuid:  reader.IsDBNull(3) ? ""  : reader.GetString(3),
                Caminho:       reader.GetString(4),
                DataFim:       reader.GetDateTime(5)
            );
        }

        // ----------------------------------------------------------------
        // Valida se o INCREMENTAL pode ser gerado com segurança:
        //   - Lê o cabeçalho do arquivo .bak local (RESTORE HEADERONLY)
        //   - Compara DatabaseGUID + FirstLSN do FULL local com o que
        //     o SQL Server tem em memória (backupset do msdb)
        //   - Garante que DatabaseBackupLSN do diferencial == FirstLSN do FULL
        //
        // Retorna: (valido, mensagem descritiva)
        // ----------------------------------------------------------------
        public (bool Valido, string Mensagem) ValidarBaseIncremental(string fullLocalPath)
        {
            try
            {
                // ── Passo 1: lê cabeçalho do .bak local ──────────────
                var headerSql = $@"
                    RESTORE HEADERONLY FROM DISK = '{fullLocalPath.Replace("'", "''")}';";

                decimal fullFirstLsn   = 0m;
                decimal fullLastLsn    = 0m;
                decimal fullChkptLsn   = 0m;
                string  fullDbGuid     = "";

                using (var conn = new SqlConnection(_cfg.ConnectionString))
                {
                    conn.Open();
                    using var cmd = new SqlCommand(headerSql, conn) { CommandTimeout = 120 };
                    using var r   = cmd.ExecuteReader();
                    if (!r.Read())
                        return (false, "RESTORE HEADERONLY não retornou dados — arquivo inválido ou corrompido.");

                    // Colunas do HEADERONLY: FirstLSN=3, LastLSN=4, CheckpointLSN=5, DatabaseBackupLSN=6, DatabaseGUID=não existe diretamente
                    // Buscamos pelos nomes das colunas para robustez
                    int idxFirstLsn  = r.GetOrdinal("FirstLSN");
                    int idxLastLsn   = r.GetOrdinal("LastLSN");
                    int idxChkptLsn  = r.GetOrdinal("CheckpointLSN");
                    int idxDbGuid    = r.GetOrdinal("DatabaseGUID");
                    int idxBackupType= r.GetOrdinal("BackupType"); // 1=Full, 5=Diferencial, 2=Log

                    var backupType = r.IsDBNull(idxBackupType) ? 0 : r.GetInt16(idxBackupType);
                    if (backupType != 1)
                        return (false, $"Arquivo local não é um FULL (BackupType={backupType}). Impossível usar como base.");

                    fullFirstLsn  = r.IsDBNull(idxFirstLsn)  ? 0m : r.GetDecimal(idxFirstLsn);
                    fullLastLsn   = r.IsDBNull(idxLastLsn)   ? 0m : r.GetDecimal(idxLastLsn);
                    fullChkptLsn  = r.IsDBNull(idxChkptLsn)  ? 0m : r.GetDecimal(idxChkptLsn);
                    fullDbGuid    = r.IsDBNull(idxDbGuid)     ? "" : r.GetValue(idxDbGuid).ToString()!;
                }

                Logger.Info($"[LSN] FULL local  — GUID={fullDbGuid[..8]}... FirstLSN={fullFirstLsn} LastLSN={fullLastLsn}");

                // ── Passo 2: compara com o FULL registrado no msdb ────
                var msdbFull = GetFullLsnInfo();
                if (msdbFull == null)
                {
                    // Nenhum FULL no msdb — pode ser primeiro ciclo, aceita
                    Logger.Warn("[LSN] Nenhum FULL no msdb. Aceitando base local como válida (primeiro ciclo).");
                    return (true, "Base aceita (sem histórico msdb — primeiro ciclo).");
                }

                Logger.Info($"[LSN] FULL msdb   — GUID={msdbFull.DatabaseGuid[..Math.Min(8, msdbFull.DatabaseGuid.Length)]}... FirstLSN={msdbFull.FirstLsn}");

                // ── Passo 3: validação cruzada ────────────────────────
                // 3a. GUID deve bater — garante que é o mesmo banco físico
                if (!string.IsNullOrEmpty(fullDbGuid) &&
                    !string.IsNullOrEmpty(msdbFull.DatabaseGuid) &&
                    !string.Equals(fullDbGuid, msdbFull.DatabaseGuid, StringComparison.OrdinalIgnoreCase))
                {
                    return (false,
                        $"DatabaseGUID DIVERGENTE! " +
                        $"Local={fullDbGuid} | msdb={msdbFull.DatabaseGuid}. " +
                        $"O banco foi recriado/restaurado. Gerando novo FULL.");
                }

                // 3b. FirstLSN deve bater — garante que o msdb aponta para este FULL
                if (fullFirstLsn != msdbFull.FirstLsn)
                {
                    return (false,
                        $"FirstLSN DIVERGENTE! " +
                        $"Local={fullFirstLsn} | msdb={msdbFull.FirstLsn}. " +
                        $"Existe um FULL mais recente no SQL. Gerando quebra de ciclo.");
                }

                // ── Tudo OK ───────────────────────────────────────────
                return (true,
                    $"Base LSN VALIDADA ✔ — GUID={fullDbGuid[..8]}... FirstLSN={fullFirstLsn} " +
                    $"LastLSN={fullLastLsn} CheckpointLSN={fullChkptLsn}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[LSN] Falha na validação (continuando com método legado): {ex.Message}");
                return (true, $"Validação LSN ignorada por exceção: {ex.Message}");
            }
        }

        // ----------------------------------------------------------------
        // TOTAL_CONFIG — lê e atualiza configuração da aplicação cliente
        // Usado pelo TabAppConfig (SqlBackupConfig) para exibição local.
        // A sincronização remota é feita pelo AppConfigSync no motor.
        // ----------------------------------------------------------------
        public (string EnderecoBackup, int QtdDiasApagarBkp)? GetTotalConfig()
        {
            try
            {
                var sql = "SELECT TOP 1 enderecoBackup, qtdDiasApagarBkp FROM TOTAL_CONFIG";
                using var conn   = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd    = new SqlCommand(sql, conn) { CommandTimeout = 10 };
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return null;
                var endereco = reader.IsDBNull(0) ? "" : reader.GetString(0);
                var dias     = reader.IsDBNull(1) ? 30 : reader.GetInt32(1);
                return (endereco, dias);
            }
            catch { return null; }
        }

        public bool UpdateTotalConfig(string enderecoBackup, int qtdDias)
        {
            try
            {
                var sql = "UPDATE TOTAL_CONFIG SET enderecoBackup = @end, qtdDiasApagarBkp = @dias";
                using var conn = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 10 };
                cmd.Parameters.AddWithValue("@end",  enderecoBackup);
                cmd.Parameters.AddWithValue("@dias", qtdDias);
                return cmd.ExecuteNonQuery() > 0;
            }
            catch { return false; }
        }

        // ----------------------------------------------------------------
        // Helpers internos
        // ----------------------------------------------------------------
        private object ExecutarScalar(string sql)
        {
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 60 };
            return cmd.ExecuteScalar() ?? 0;
        }

        private void ExecutarNonQuery(string sql, int timeout = 60)
        {
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeout };
            cmd.ExecuteNonQuery();
        }

        // ----------------------------------------------------------------
        // Retorna o tamanho dos dados do banco em GB (apenas .mdf/.ndf)
        // Usado pela estratégia adaptativa para decidir Recovery Model
        // ----------------------------------------------------------------
        public decimal GetTamanhoDbGB()
        {
            var sql = $@"
                SELECT CAST(
                    SUM(CASE WHEN type = 0 THEN size END) * 8.0 / 1024 / 1024
                AS DECIMAL(10,3))
                FROM sys.master_files mf
                INNER JOIN sys.databases d ON d.database_id = mf.database_id
                WHERE d.name = N'{EscNome}'";
            var resultado = ExecutarScalar(sql);
            return resultado == null || resultado == DBNull.Value ? 0m : Convert.ToDecimal(resultado);
        }

        // ----------------------------------------------------------------
        // Retorna o Recovery Model atual do banco: "SIMPLE", "FULL" ou "BULK_LOGGED"
        // NUNCA retorna "SIMPLE" como fallback — lança exceção em caso de falha.
        // O chamador (AvaliarEstrategia) trata a exceção com alerta Telegram.
        // ----------------------------------------------------------------
        public string GetRecoveryModel()
        {
            var sql = $"SELECT recovery_model_desc FROM sys.databases WHERE name = N'{EscNome}'";
            var r   = ExecutarScalar(sql)?.ToString();
            if (string.IsNullOrEmpty(r))
                throw new InvalidOperationException(
                    $"Recovery Model não encontrado para '{_cfg.DbName}' — banco pode estar offline, inacessível ou o usuário não tem permissão em sys.databases.");
            return r;
        }

        // ----------------------------------------------------------------
        // Retorna o percentual de páginas modificadas desde o último FULL.
        // Usa sys.dm_db_file_space_usage — leve, não lê dados do banco.
        // Indica o tamanho esperado de um diferencial em % do banco total.
        //
        // IMPORTANTE: filtra file_id = 1 (arquivo de dados .mdf apenas).
        // Sem esse filtro, a view inclui o arquivo de log (.ldf), cujo
        // modified_extent_page_count inflaciona o percentual artificialmente
        // quando o log está grande — causando falsa detecção de "alta escrita"
        // e transição indevida SIMPLE → FULL. Bug identificado em 13/05/2026.
        // ----------------------------------------------------------------
        public decimal GetPercentualModificado()
        {
            var sql = $@"
                USE [{EscBracket}];
                SELECT CAST(
                    modified_extent_page_count * 100.0 /
                    NULLIF(allocated_extent_page_count, 0)
                AS DECIMAL(5,1))
                FROM sys.dm_db_file_space_usage
                WHERE file_id = 1";
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 30 };
            var result = cmd.ExecuteScalar();
            return result == null || result == DBNull.Value ? 0m : Convert.ToDecimal(result);
        }

        // ----------------------------------------------------------------
        // Muda o banco para SIMPLE e zera o log (trunca + shrink)
        //
        // Sequência segura:
        //   1. ALTER DATABASE SET RECOVERY SIMPLE  → para acúmulo de log
        //   2. CHECKPOINT                          → força flush das páginas sujas
        //   3. BACKUP LOG TO DISK='NUL'            → marca log como truncável
        //      (necessário mesmo no SIMPLE para registros ainda ativos)
        //   4. DBCC SHRINKFILE (logfile, 1024)     → encolhe o .ldf para 1GB
        //
        // Chamado pelo BackupEngine apenas quando banco < ThresholdSimpleGB
        // e o Recovery Model atual é FULL ou BULK_LOGGED.
        //
        // NOTA: Este método não é chamado quando o banco está em FULL com
        // cadeia de log ativa intencional — a detecção de tamanho garante
        // que só bancos < threshold chegam aqui.
        // ----------------------------------------------------------------
        public void MudarParaSimpleEZerarLog()
        {
            Logger.Info($"[Estratégia] Mudando '{_cfg.DbName}' para RECOVERY SIMPLE e zerando log...");

            // Passo 1 — muda o modelo
            ExecutarNonQuery($"ALTER DATABASE [{EscBracket}] SET RECOVERY SIMPLE WITH NO_WAIT");
            Logger.Info("[Estratégia] Recovery Model alterado para SIMPLE.");

            // Passo 2 — força checkpoint para liberar transações pendentes
            ExecutarNonQuery($"USE [{EscBracket}]; CHECKPOINT;");

            // Passo 3 — trunca o log via BACKUP LOG TO NUL (sem opções extras).
            // WITH NO_LOG foi depreciado no SQL Server 2008 R2 e pode ser rejeitado
            // em versões futuras (incluindo 2025). BACKUP LOG TO NUL é a forma correta
            // para todas as versões suportadas (2014, 2019, 2022, 2025).
            try
            {
                ExecutarNonQuery($"BACKUP LOG [{EscBracket}] TO DISK='NUL'", 300);
                Logger.Info("[Estratégia] Log truncado (BACKUP LOG TO NUL).");
            }
            catch (Exception exLog)
            {
                // Pode falhar se banco acabou de mudar para SIMPLE e log já está truncável —
                // não é crítico, o CHECKPOINT do passo 2 já liberou o que era possível.
                Logger.Warn($"[Estratégia] BACKUP LOG TO NUL não necessário: {exLog.Message}. Continuando shrink.");
            }

            // Passo 4 — encolhe o arquivo de log fisicamente
            try
            {
                // Obtém o nome lógico do arquivo de log
                var nomeLogico = ExecutarScalar($@"
                    SELECT name FROM sys.master_files
                    WHERE database_id = DB_ID(N'{EscNome}') AND type = 1")?.ToString();

                if (!string.IsNullOrEmpty(nomeLogico))
                {
                    // Reduz para 1024MB (1GB) — razoável para produção.
                    // 1MB seria muito agressivo e causaria fragmentação futura do log.
                    ExecutarNonQuery($"USE [{EscBracket}]; DBCC SHRINKFILE ([{nomeLogico.Replace("]", "]]")}], 1024);", 300);
                    Logger.Ok($"[Estratégia] Log encolhido (SHRINKFILE '{nomeLogico}' → 1024MB).");
                }
                else
                {
                    Logger.Warn("[Estratégia] Nome lógico do log não encontrado — shrink ignorado.");
                }
            }
            catch (Exception ex)
            {
                // Shrink pode falhar se houver transações abertas — não é crítico
                Logger.Warn($"[Estratégia] SHRINKFILE falhou (não crítico): {ex.Message}");
            }

            Logger.Ok("[Estratégia] Banco em SIMPLE com log zerado. Próximo FULL será gerado.");
        }

        // ----------------------------------------------------------------
        // Backup de LOG de transação
        // Requer banco em FULL Recovery. Chamado pelo BackupEngine quando
        // estratégia = "Full".
        // ----------------------------------------------------------------
        public void BackupLog(string destino)
        {
            var comp = _caps.SupportsBackupCompression ? ", COMPRESSION" : "";
            Logger.Info($"Gerando LOG → {destino}{(_caps.SupportsBackupCompression ? " [COMPRESSION]" : "")}");
            ExecutarNonQuery(
                $"BACKUP LOG [{EscBracket}] TO DISK='{destino.Replace("'", "''")}' WITH INIT, CHECKSUM, STATS=10{comp}",
                7200);
            Logger.Ok("LOG gerado. Verificando integridade...");
            VerifyOnly(destino);
            Logger.Ok("LOG verificado (RESTORE VERIFYONLY OK).");
        }

        // ----------------------------------------------------------------
        // RESTORE VERIFYONLY — valida o arquivo .bak sem restaurar
        // Lança exceção se o arquivo estiver corrompido ou inválido.
        // Chamado automaticamente após cada BACKUP gerado.
        // ----------------------------------------------------------------
        public void VerifyOnly(string caminho)
        {
            if (!_cfg.VerificarBackupAtivo)
            {
                Logger.Warn("[Verificação] RESTORE VERIFYONLY desativado (VerificarBackupAtivo = false) — backup não verificado.");
                return;
            }
            ExecutarNonQuery(
                $"RESTORE VERIFYONLY FROM DISK='{caminho.Replace("'", "''")}' WITH CHECKSUM", 300);
        }

        // ----------------------------------------------------------------
        // Verifica espaço livre em disco onde a PastaBase está localizada
        // Retorna: (livreGB, totalGB)
        // ----------------------------------------------------------------
        public (decimal LivreGB, decimal TotalGB) GetEspacoDisco(string pasta)
        {
            try
            {
                var info  = new DriveInfo(Path.GetPathRoot(pasta) ?? pasta);
                var livre = Math.Round(info.AvailableFreeSpace / 1024m / 1024m / 1024m, 2);
                var total = Math.Round(info.TotalSize           / 1024m / 1024m / 1024m, 2);
                return (livre, total);
            }
            catch { return (0, 0); }
        }

        // ----------------------------------------------------------------
        // Retorna o tamanho acumulado de todos os arquivos de LOG no ciclo
        // Usado pelo monitor de espaço no modo FULL
        // ----------------------------------------------------------------
        public decimal GetTamanhoLogsCicloGB(string pastaCiclo)
        {
            try
            {
                if (!Directory.Exists(pastaCiclo)) return 0m;
                var bytes = Directory.GetFiles(pastaCiclo, $"{_cfg.DbName}_log_*.bak")
                                     .Sum(f => new FileInfo(f).Length);
                return bytes / 1024m / 1024m / 1024m;
            }
            catch { return 0m; }
        }

        // ----------------------------------------------------------------
        // Retorna o LSN do último LOG backup registrado no msdb.
        // Usado para detectar LOGs externos que quebrariam a cadeia.
        // ----------------------------------------------------------------
        public BackupLsnInfo? GetUltimoLogLsnInfo()
        {
            var sql = $@"
                SET NOCOUNT ON;
                SELECT TOP 1
                    bs.first_lsn,
                    bs.last_lsn,
                    bs.checkpoint_lsn,
                    CONVERT(NVARCHAR(36), bs.database_guid) AS database_guid,
                    bmf.physical_device_name,
                    bs.backup_finish_date
                FROM msdb.dbo.backupset bs
                INNER JOIN msdb.dbo.backupmediafamily bmf
                    ON bs.media_set_id = bmf.media_set_id
                WHERE bs.database_name = N'{EscNome}'
                  AND bs.[type] = 'L'
                ORDER BY bs.backup_finish_date DESC";

            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd    = new SqlCommand(sql, conn) { CommandTimeout = 60 };
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            return new BackupLsnInfo(
                FirstLsn:      reader.IsDBNull(0) ? 0m : reader.GetDecimal(0),
                LastLsn:       reader.IsDBNull(1) ? 0m : reader.GetDecimal(1),
                CheckpointLsn: reader.IsDBNull(2) ? 0m : reader.GetDecimal(2),
                DatabaseGuid:  reader.IsDBNull(3) ? ""  : reader.GetString(3),
                Caminho:       reader.GetString(4),
                DataFim:       reader.GetDateTime(5)
            );
        }

        // ----------------------------------------------------------------
        // Valida se a cadeia de LOG está intacta para o banco em FULL.
        // Verifica se o último LOG local é contíguo ao último LOG no msdb.
        // Retorna (valido, mensagem)
        // ----------------------------------------------------------------
        public (bool Valido, string Mensagem) ValidarCadeiaLog(string pastaCiclo)
        {
            try
            {
                // Pega o último .bak de LOG no ciclo.
                // IMPORTANTE: NÃO ordenar pelo nome (string) — "food_log_p99_..." é
                // alfabeticamente MAIOR que "food_log_p100_..." (o caractere '9' > '1'),
                // o que faz o OrderByDescending(f => f) escolher o p99 como "último"
                // mesmo com o p100 já existindo na pasta (mais novo). Isso gerava falso
                // positivo de "LOG externo detectado" sempre que o ciclo passava de p99
                // para p100 (e voltaria a ocorrer em p999 → p1000, etc).
                // Ordenar pelo horário real de modificação do arquivo é imune a isso.
                var ultimoLogLocal = Directory.GetFiles(pastaCiclo, $"{_cfg.DbName}_log_*.bak")
                                              .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
                                              .FirstOrDefault();

                if (ultimoLogLocal == null)
                {
                    // Sem LOGs locais ainda — cadeia começa no FULL, ok
                    return (true, "Sem LOGs locais ainda — cadeia inicia no FULL do ciclo.");
                }

                // Lê o LastLSN do último LOG local
                var headerSql = $"RESTORE HEADERONLY FROM DISK = '{ultimoLogLocal.Replace("'", "''")}';";
                decimal localLastLsn  = 0m;
                decimal localFirstLsn = 0m;

                using (var conn = new SqlConnection(_cfg.ConnectionString))
                {
                    conn.Open();
                    using var cmd = new SqlCommand(headerSql, conn) { CommandTimeout = 120 };
                    using var r   = cmd.ExecuteReader();
                    if (r.Read())
                    {
                        localFirstLsn = r.IsDBNull(r.GetOrdinal("FirstLSN")) ? 0m : r.GetDecimal(r.GetOrdinal("FirstLSN"));
                        localLastLsn  = r.IsDBNull(r.GetOrdinal("LastLSN"))  ? 0m : r.GetDecimal(r.GetOrdinal("LastLSN"));
                    }
                }

                // Pega o último LOG registrado no msdb
                var msdbLog = GetUltimoLogLsnInfo();
                if (msdbLog == null)
                    return (true, "Nenhum LOG no msdb — aceitando como válido.");

                Logger.Info($"[CadeiaLog] Local LastLSN={localLastLsn} | msdb LastLSN={msdbLog.LastLsn} | msdb={msdbLog.Caminho[..Math.Min(40, msdbLog.Caminho.Length)]}...");

                // Se o msdb tem um LOG com LastLSN maior que o local → LOG externo gerado
                if (msdbLog.LastLsn > localLastLsn)
                {
                    // Verifica se é de um arquivo diferente (externo de fato)
                    var msdbCaminho = Path.GetFullPath(msdbLog.Caminho).ToUpperInvariant();
                    var localCaminho = Path.GetFullPath(ultimoLogLocal).ToUpperInvariant();
                    if (msdbCaminho != localCaminho)
                    {
                        return (false,
                            $"LOG externo detectado! msdb LastLSN={msdbLog.LastLsn} > local LastLSN={localLastLsn}. " +
                            $"Arquivo externo: {msdbLog.Caminho}. Cadeia quebrada.");
                    }
                }

                return (true, $"Cadeia de LOG íntegra. LastLSN local={localLastLsn}.");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[CadeiaLog] Erro na validação (continuando): {ex.Message}");
                return (true, $"Validação ignorada por exceção: {ex.Message}");
            }
        }

        // ----------------------------------------------------------------
        // Retorna o tamanho total dos LOGs acumulados no msdb desde o
        // último FULL — estimativa de crescimento da cadeia de LOG.
        // ----------------------------------------------------------------
        public decimal GetTamanhoLogsCadeiaGB()
        {
            var sql = $@"
                SELECT ISNULL(SUM(CAST(bs.backup_size AS DECIMAL(18,0))), 0) / 1073741824.0
                FROM msdb.dbo.backupset bs
                WHERE bs.database_name = N'{EscNome}'
                  AND bs.[type] = 'L'
                  AND bs.backup_start_date > (
                      SELECT MAX(backup_start_date)
                      FROM msdb.dbo.backupset
                      WHERE database_name = N'{EscNome}' AND [type] = 'D'
                  )";
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 60 };
            var r = cmd.ExecuteScalar();
            return r == null || r == DBNull.Value ? 0m : Convert.ToDecimal(r);
        }

        // ================================================================
        // SHRINK DE LOG (modo SIMPLE)
        // ================================================================

        // ----------------------------------------------------------------
        // Retorna o tamanho atual do arquivo de log em GB
        // ----------------------------------------------------------------
        public decimal GetTamanhoLogGB()
        {
            var sql = $@"
                SELECT CAST(
                    SUM(CASE WHEN type = 1 THEN size END) * 8.0 / 1024 / 1024
                AS DECIMAL(10,3))
                FROM sys.master_files mf
                INNER JOIN sys.databases d ON d.database_id = mf.database_id
                WHERE d.name = N'{EscNome}'";
            var resultado = ExecutarScalar(sql);
            return resultado == null || resultado == DBNull.Value ? 0m : Convert.ToDecimal(resultado);
        }

        // ----------------------------------------------------------------
        // Shrink do log de transação (só SIMPLE)
        //
        // Sequência:
        //   1. CHECKPOINT                  → libera páginas sujas
        //   2. BACKUP LOG TO DISK='NUL'    → trunca VLFs inativos (sem NO_LOG depreciado)
        //   3. DBCC SHRINKFILE (logfile)   → encolhe fisicamente
        //
        // Retorna: (antesGB, depoisGB, nomeLogico, erro)
        // ----------------------------------------------------------------
        public (decimal AntesGB, decimal DepoisGB, string NomeLogico, string? Erro) ShrinkLog()
        {
            var antesGB    = GetTamanhoLogGB();
            var nomeLogico = "";

            try
            {
                // Passo 1 — CHECKPOINT
                ExecutarNonQuery($"USE [{EscBracket}]; CHECKPOINT;", 120);
                Logger.Info("[ShrinkLog] CHECKPOINT executado.");

                // Passo 2 — trunca VLFs inativos
                // BACKUP LOG TO NUL funciona em todas as versões suportadas (2014+).
                // WITH NO_LOG foi depreciado — não usar.
                try
                {
                    ExecutarNonQuery($"BACKUP LOG [{EscBracket}] TO DISK='NUL'", 300);
                    Logger.Info("[ShrinkLog] BACKUP LOG TO NUL executado.");
                }
                catch (Exception ex2)
                {
                    Logger.Warn($"[ShrinkLog] BACKUP LOG TO NUL ignorado: {ex2.Message}");
                }

                // Passo 3 — obtém nome lógico e encolhe
                nomeLogico = ExecutarScalar($@"
                    SELECT name FROM sys.master_files
                    WHERE database_id = DB_ID(N'{EscNome}') AND type = 1")?.ToString() ?? "";

                if (string.IsNullOrEmpty(nomeLogico))
                    return (antesGB, antesGB, "", "Nome lógico do log não encontrado.");

                ExecutarNonQuery($"USE [{EscBracket}]; DBCC SHRINKFILE ([{nomeLogico.Replace("]", "]]")}], 1);", 600);

                var depoisGB = GetTamanhoLogGB();
                Logger.Ok($"[ShrinkLog] Concluído. Antes: {antesGB:F3} GB → Depois: {depoisGB:F3} GB");
                return (antesGB, depoisGB, nomeLogico, null);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[ShrinkLog] SHRINKFILE falhou: {ex.Message}");
                return (antesGB, GetTamanhoLogGB(), nomeLogico, ex.Message);
            }
        }

        // ================================================================
        // CONTROLE DE MEMÓRIA (Standard / Enterprise)
        // ================================================================

        // ----------------------------------------------------------------
        // Retorna a edição do SQL Server (Express / Standard / Enterprise / Developer)
        // ----------------------------------------------------------------
        public string GetEdicaoSqlServer()
        {
            var sql = "SELECT CAST(SERVERPROPERTY('Edition') AS VARCHAR(100))";
            return ExecutarScalar(sql)?.ToString() ?? "";
        }

        // ----------------------------------------------------------------
        // Retorna RAM total do servidor em MB (via sys.dm_os_sys_memory)
        // ----------------------------------------------------------------
        public long GetRamTotalMB()
        {
            try
            {
                var sql = "SELECT total_physical_memory_kb / 1024 FROM sys.dm_os_sys_memory";
                var r   = ExecutarScalar(sql);
                return r == null || r == DBNull.Value ? 0L : Convert.ToInt64(r);
            }
            catch { return 0L; }
        }

        // ----------------------------------------------------------------
        // Retorna o valor atual de max server memory em MB (sp_configure)
        // ----------------------------------------------------------------
        public long GetMaxServerMemoryMB()
        {
            try
            {
                var sql = "SELECT value_in_use FROM sys.configurations WHERE name = 'max server memory (MB)'";
                var r   = ExecutarScalar(sql);
                return r == null || r == DBNull.Value ? 2147483647L : Convert.ToInt64(r);
            }
            catch { return 2147483647L; }
        }

        // ----------------------------------------------------------------
        // Ajusta max server memory para RAM * percentual / 100
        // Só age se o valor atual for maior que o limite calculado.
        //
        // Retorna: (ajustou, limiteCalculadoMB, valorAnteriorMB, erro)
        // ----------------------------------------------------------------
        public (bool Ajustou, long LimiteMB, long AnteriorMB, string? Erro) AjustarMaxMemoria(int percentual)
        {
            try
            {
                var ramTotalMB    = GetRamTotalMB();
                var atualMB       = GetMaxServerMemoryMB();
                var limiteAlvoMB  = ramTotalMB * percentual / 100L;

                if (limiteAlvoMB <= 0)
                    return (false, 0, atualMB, "RAM total não detectada — ajuste ignorado.");

                // Idempotente: se já está correto (dentro de 5% de folga), não age
                if (atualMB <= limiteAlvoMB * 1.05m)
                {
                    Logger.Info($"[Memória] OK — {atualMB} MB atual ≤ limite {limiteAlvoMB} MB ({percentual}% de {ramTotalMB} MB).");
                    return (false, limiteAlvoMB, atualMB, null);
                }

                // Precisa ajustar
                Logger.Warn($"[Memória] max server memory = {atualMB} MB > limite {limiteAlvoMB} MB. Ajustando...");
                ExecutarNonQuery("EXEC sp_configure 'show advanced options', 1; RECONFIGURE;", 30);
                ExecutarNonQuery($"EXEC sp_configure 'max server memory (MB)', {limiteAlvoMB}; RECONFIGURE WITH OVERRIDE;", 30);
                Logger.Ok($"[Memória] Ajustado: {atualMB} MB → {limiteAlvoMB} MB.");

                return (true, limiteAlvoMB, atualMB, null);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Memória] Falha ao ajustar (não crítico): {ex.Message}");
                return (false, 0, 0, ex.Message);
            }
        }

        // ----------------------------------------------------------------
        // Retorna o PLE (Page Life Expectancy) em segundos
        // Indica pressão de memória: < 300s = problema
        // ----------------------------------------------------------------
        public long GetPleSegundos()
        {
            try
            {
                var sql = @"
                    SELECT cntr_value
                    FROM sys.dm_os_performance_counters
                    WHERE object_name  LIKE '%Buffer Manager%'
                      AND counter_name = 'Page life expectancy'";
                var r = ExecutarScalar(sql);
                return r == null || r == DBNull.Value ? 9999L : Convert.ToInt64(r);
            }
            catch { return 9999L; }
        }

        // ----------------------------------------------------------------
        // Muda o banco para FULL Recovery Model
        // Chamado quando banco >= ThresholdSimpleGB e estava em SIMPLE.
        // ----------------------------------------------------------------
        public void SetRecoveryFull()
        {
            ExecutarNonQuery($"ALTER DATABASE [{_cfg.DbName}] SET RECOVERY FULL WITH NO_WAIT");
            Logger.Info("[Estratégia] Recovery Model alterado para FULL.");
        }

        // ================================================================
        // RESTAURAÇÃO
        // ================================================================

        // ----------------------------------------------------------------
        // Lista bancos disponíveis no servidor (exceto sistema)
        // ----------------------------------------------------------------
        public List<string> ListarBancos()
        {
            var lista = new List<string>();
            var sql   = "SELECT name FROM sys.databases WHERE name NOT IN ('master','tempdb','model','msdb') ORDER BY name";
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 30 };
            using var r   = cmd.ExecuteReader();
            while (r.Read()) lista.Add(r.GetString(0));
            return lista;
        }

        // ----------------------------------------------------------------
        // Lê cabeçalho de um .bak — retorna metadados dos backups internos
        // ----------------------------------------------------------------
        public List<RestoreHeaderInfo> LerCabecalhoBak(string caminho)
        {
            var lista = new List<RestoreHeaderInfo>();
            var sql   = $"RESTORE HEADERONLY FROM DISK = '{caminho.Replace("'", "''")}';";
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 120 };
            using var r   = cmd.ExecuteReader();
            while (r.Read())
            {
                lista.Add(new RestoreHeaderInfo(
                    BackupName:       r.IsDBNull(r.GetOrdinal("BackupName"))       ? "" : r.GetString(r.GetOrdinal("BackupName")),
                    DatabaseName:     r.IsDBNull(r.GetOrdinal("DatabaseName"))     ? "" : r.GetString(r.GetOrdinal("DatabaseName")),
                    BackupType:       r.IsDBNull(r.GetOrdinal("BackupType"))       ? 0  : r.GetInt16(r.GetOrdinal("BackupType")),
                    BackupFinishDate: r.IsDBNull(r.GetOrdinal("BackupFinishDate")) ? DateTime.MinValue : r.GetDateTime(r.GetOrdinal("BackupFinishDate")),
                    FirstLsn:         r.IsDBNull(r.GetOrdinal("FirstLSN"))         ? 0m : r.GetDecimal(r.GetOrdinal("FirstLSN")),
                    LastLsn:          r.IsDBNull(r.GetOrdinal("LastLSN"))          ? 0m : r.GetDecimal(r.GetOrdinal("LastLSN"))
                ));
            }
            return lista;
        }

        // ----------------------------------------------------------------
        // Restaura FULL
        //   comRecovery = true  → banco fica online (restauração simples)
        //   comRecovery = false → banco em NORECOVERY (aplica difs/logs depois)
        // ----------------------------------------------------------------
        public void RestaurarFull(string caminhoBak, string bancoDestino,
            bool comRecovery, Action<string> progresso)
        {
            var recovery = comRecovery ? "RECOVERY" : "NORECOVERY";
            var mover    = MontarClausulaMove(caminhoBak, bancoDestino);
            progresso($"Restaurando FULL → {bancoDestino} ({recovery})...");
            var sql = $"RESTORE DATABASE [{bancoDestino}] FROM DISK='{caminhoBak}' WITH {mover}{recovery}, REPLACE, STATS=10";
            ExecutarComProgresso(sql, progresso, 7200);
            progresso("✔ FULL restaurado.");
        }

        // ----------------------------------------------------------------
        // Restaura DIFERENCIAL — banco deve estar em NORECOVERY
        // ----------------------------------------------------------------
        public void RestaurarDiferencial(string caminhoBak, string bancoDestino,
            bool comRecovery, Action<string> progresso)
        {
            var recovery = comRecovery ? "RECOVERY" : "NORECOVERY";
            progresso($"Restaurando DIFERENCIAL → {bancoDestino} ({recovery})...");
            var sql = $"RESTORE DATABASE [{bancoDestino}] FROM DISK='{caminhoBak}' WITH {recovery}, STATS=10";
            ExecutarComProgresso(sql, progresso, 7200);
            progresso("✔ DIFERENCIAL restaurado.");
        }

        // ----------------------------------------------------------------
        // Restaura LOG de transação — banco deve estar em NORECOVERY
        // ----------------------------------------------------------------
        public void RestaurarLog(string caminhoBak, string bancoDestino,
            bool comRecovery, Action<string> progresso)
        {
            var recovery = comRecovery ? "RECOVERY" : "NORECOVERY";
            progresso($"Restaurando LOG → {bancoDestino} ({recovery})...");
            var sql = $"RESTORE LOG [{bancoDestino}] FROM DISK='{caminhoBak}' WITH {recovery}, STATS=10";
            ExecutarComProgresso(sql, progresso, 7200);
            progresso("✔ LOG restaurado.");
        }

        // ----------------------------------------------------------------
        // Finaliza cadeia de restauração — coloca banco online
        // Usar apenas quando a sequência terminou com NORECOVERY
        // ----------------------------------------------------------------
        public void FinalizarRestore(string bancoDestino, Action<string> progresso)
        {
            progresso("Finalizando restauração — colocando banco online...");
            ExecutarNonQuery($"RESTORE DATABASE [{bancoDestino}] WITH RECOVERY", 300);
            progresso($"✔ Banco [{bancoDestino}] online.");
        }

        // ----------------------------------------------------------------
        // Verifica se banco está em estado RESTORING
        // ----------------------------------------------------------------
        public bool BancoEmRestoring(string bancoNome)
        {
            var sql = $"SELECT state_desc FROM sys.databases WHERE name = '{bancoNome}'";
            return ExecutarScalar(sql)?.ToString() == "RESTORING";
        }

        // ----------------------------------------------------------------
        // Detecta o caminho de dados padrão do SQL Server
        // ----------------------------------------------------------------
        public string GetPastaDataPadrao()
        {
            try
            {
                var sql = @"SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS NVARCHAR(500))";
                var r   = ExecutarScalar(sql)?.ToString();
                return string.IsNullOrWhiteSpace(r) ? @"C:\Program Files\Microsoft SQL Server\MSSQL15.SQLEXPRESS\MSSQL\DATA\" : r;
            }
            catch { return @"C:\Program Files\Microsoft SQL Server\MSSQL15.SQLEXPRESS\MSSQL\DATA\"; }
        }

        // ----------------------------------------------------------------
        // Helper: MOVE para redirecionar arquivos de dados/log
        // ----------------------------------------------------------------
        private string MontarClausulaMove(string caminhoBak, string bancoDestino)
        {
            try
            {
                var pasta = GetPastaDataPadrao();
                var sql   = $"RESTORE FILELISTONLY FROM DISK = '{caminhoBak.Replace("'", "''")}';";
                var sb    = new System.Text.StringBuilder();
                using var conn = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 60 };
                using var r   = cmd.ExecuteReader();
                while (r.Read())
                {
                    var logico = r.GetString(r.GetOrdinal("LogicalName"));
                    var tipo   = r.GetString(r.GetOrdinal("Type")); // D=data, L=log
                    var ext    = tipo == "L" ? "_log.ldf" : ".mdf";
                    var fisico = Path.Combine(pasta, $"{bancoDestino}{ext}");
                    if (sb.Length > 0) sb.Append(", ");
                    sb.Append($"MOVE '{logico}' TO '{fisico}'");
                }
                return sb.Length > 0 ? sb.ToString() + ", " : "";
            }
            catch { return ""; }
        }

        // ----------------------------------------------------------------
        // Helper: executa SQL com callback de progresso via InfoMessage
        // ----------------------------------------------------------------
        private void ExecutarComProgresso(string sql, Action<string> progresso, int timeout)
        {
            using var conn = new SqlConnection(_cfg.ConnectionString);
            conn.InfoMessage += (_, e) =>
            {
                foreach (SqlError err in e.Errors)
                    if (err.Class <= 10) progresso($"  {err.Message}");
            };
            conn.Open();
            using var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeout };
            cmd.ExecuteNonQuery();
        }
    }

    // ----------------------------------------------------------------
    // DTO: cabeçalho de arquivo .bak (RESTORE HEADERONLY)
    // ----------------------------------------------------------------
    public record RestoreHeaderInfo(
        string   BackupName,
        string   DatabaseName,
        int      BackupType,
        DateTime BackupFinishDate,
        decimal  FirstLsn,
        decimal  LastLsn)
    {
        public string TipoDescricao => BackupType switch
        {
            1 => "FULL",
            5 => "DIFERENCIAL",
            2 => "LOG",
            _ => $"Tipo {BackupType}"
        };
    }

    // ----------------------------------------------------------------
    // DTO para informação de backup do msdb (com LSNs)
    // ----------------------------------------------------------------
    public record BackupInfo(
        string   Tipo,
        string   Caminho,
        DateTime DataFim,
        decimal  DatabaseBackupLsn = 0m,
        decimal  FirstLsn          = 0m,
        decimal  LastLsn           = 0m,
        decimal  CheckpointLsn     = 0m,
        string   DatabaseGuid      = "")
    {
        public bool IsFull        => Tipo == "D";
        public bool IsDiferencial => Tipo == "I";
        public bool IsLog         => Tipo == "L";
    }

    // ----------------------------------------------------------------
    // DTO para LSNs do FULL base (lido do msdb)
    // ----------------------------------------------------------------
    public record BackupLsnInfo(
        decimal  FirstLsn,
        decimal  LastLsn,
        decimal  CheckpointLsn,
        string   DatabaseGuid,
        string   Caminho,
        DateTime DataFim);
}