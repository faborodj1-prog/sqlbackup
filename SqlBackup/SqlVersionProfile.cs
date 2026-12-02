using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace SqlBackup
{
    // Capacidades do SQL Server detectadas automaticamente.
    // Armazenadas em PastaBase\sqlserver_profile.json (atualizado mensalmente).
    // Cobre todas as edições suportadas: 2014/2019/2025 Express e Enterprise.
    public record SqlServerCapabilities
    {
        // ── Identificação ────────────────────────────────────────────────
        public int    MajorVersion           { get; init; }  // 12=2014, 13=2016, 14=2017, 15=2019, 16=2022, 17=2025
        public string VersaoCompleta         { get; init; } = "";
        public string Edicao                 { get; init; } = "";
        public int    EngineEdition          { get; init; }  // 2=Standard, 3=Enterprise/Developer, 4=Express

        // ── Flags derivados ──────────────────────────────────────────────
        public bool   IsExpress              { get; init; }
        public bool   IsEnterprise           { get; init; }

        // ── Backup ───────────────────────────────────────────────────────
        // Express < 2022 NÃO suporta compressão de backup.
        // Express 2022+ (v16) e todas as edições Standard/Enterprise suportam.
        public bool   SupportsBackupCompression { get; init; }
        // Valor configurado no servidor (sp_configure 'backup compression default')
        public bool   BackupCompressionAtivada  { get; init; }

        // ── Manutenção ───────────────────────────────────────────────────
        // REBUILD ONLINE: apenas Enterprise (qualquer versão suportada).
        // No SQL Server 2025 Enterprise, todas as tabelas suportam ONLINE=ON (incluindo LOB).
        public bool   SupportsOnlineRebuild  { get; init; }
        // DBCC paralelo: Enterprise 2016+ (MajorVersion >= 13)
        public bool   SupportsDbccParalelo   { get; init; }

        // ── Memória ──────────────────────────────────────────────────────
        // Express: 1024 MB (2014), 1434 MB (2019+), 0 = sem limite (não-Express)
        public int    LimiteMemoriaExpressMB { get; init; }
        // Intelligent Memory Management (Enterprise 2022+ / v16+)
        // Quando ativo, o SQL Server gerencia max_server_memory automaticamente —
        // o ajuste manual via ReservaMemoriaPercent deve ser ignorado.
        public bool   IntelligentMemory      { get; init; }

        // ── Timeouts recomendados (segundos) ─────────────────────────────
        // DBCC CHECKDB: 7200 padrão, 10800 Enterprise paralelo, 14400 para 2025+
        public int    TimeoutDbccSegundos    { get; init; }

        // ── Controle de cache ────────────────────────────────────────────
        public DateTime DataVerificacao      { get; init; }
        public DateTime ProximaVerificacao   { get; init; }

        // ── Fallback conservador (mínimo denominador: 2014 Express) ──────
        // Usado quando não é possível conectar ao SQL Server durante a detecção.
        public static SqlServerCapabilities Fallback() => new()
        {
            MajorVersion              = 12,
            VersaoCompleta            = "SQL Server 2014 Express (fallback — detecção falhou)",
            Edicao                    = "Express Edition",
            EngineEdition             = 4,
            IsExpress                 = true,
            IsEnterprise              = false,
            SupportsBackupCompression = false,
            BackupCompressionAtivada  = false,
            SupportsOnlineRebuild     = false,
            SupportsDbccParalelo      = false,
            LimiteMemoriaExpressMB    = 1024,
            IntelligentMemory         = false,
            TimeoutDbccSegundos       = 7200,
            DataVerificacao           = DateTime.Now,
            ProximaVerificacao        = DateTime.Now.AddDays(1), // retry amanhã (fallback não é confiável)
        };
    }

    public static class SqlVersionProfile
    {
        private const string NomeArquivo = "sqlserver_profile.json";

        private static readonly JsonSerializerOptions _jsonOpts = new() { WriteIndented = true };

        // Carrega o perfil do JSON (se existir e ainda válido) ou detecta do SQL Server.
        // Na primeira execução, cria o arquivo automaticamente.
        // Na renovação mensal, re-detecta e atualiza o arquivo.
        public static SqlServerCapabilities CarregarOuDetectar(BackupConfig cfg)
        {
            var caminho = Path.Combine(cfg.PastaBase, NomeArquivo);

            if (File.Exists(caminho))
            {
                try
                {
                    var cached = JsonSerializer.Deserialize<SqlServerCapabilities>(
                                     File.ReadAllText(caminho), _jsonOpts);
                    if (cached != null && DateTime.Now < cached.ProximaVerificacao)
                    {
                        Logger.Info($"[Profile] SQL Server: {cached.VersaoCompleta} | {cached.Edicao} " +
                                    $"(cache válido até {cached.ProximaVerificacao:dd/MM/yyyy})");
                        return cached;
                    }
                    Logger.Info("[Profile] Cache mensal expirado — redetectando versão do SQL Server...");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Profile] Falha ao ler cache: {ex.Message} — redetectando...");
                }
            }
            else
            {
                Logger.Info("[Profile] Primeira execução — detectando versão e capacidades do SQL Server...");
            }

            var caps = Detectar(cfg);

            try
            {
                Directory.CreateDirectory(cfg.PastaBase);
                File.WriteAllText(caminho, JsonSerializer.Serialize(caps, _jsonOpts));
                Logger.Ok($"[Profile] Perfil salvo: {NomeArquivo}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Profile] Não foi possível salvar perfil (não crítico): {ex.Message}");
            }

            return caps;
        }

        private static SqlServerCapabilities Detectar(BackupConfig cfg)
        {
            try
            {
                // Conexão com timeout curto — detecção não deve bloquear o motor
                var cs = cfg.ConnectionString.Replace("Connection Timeout=30", "Connection Timeout=15");
                using var conn = new SqlConnection(cs);
                conn.Open();

                // ── Versão, edição e engine edition ───────────────────────────
                int    majorVersion  = 0;
                string edicao        = "";
                int    engineEdition = 0;
                string versaoStr     = "";

                using (var cmd = new SqlCommand(@"
                    SELECT
                        CAST(SERVERPROPERTY('ProductMajorVersion') AS INT),
                        CAST(SERVERPROPERTY('Edition')             AS NVARCHAR(256)),
                        CAST(SERVERPROPERTY('EngineEdition')       AS INT),
                        CAST(@@VERSION AS NVARCHAR(512))", conn) { CommandTimeout = 15 })
                using (var r = cmd.ExecuteReader())
                {
                    if (r.Read())
                    {
                        majorVersion  = r.IsDBNull(0) ? 0  : r.GetInt32(0);
                        edicao        = r.IsDBNull(1) ? "" : r.GetString(1);
                        engineEdition = r.IsDBNull(2) ? 0  : r.GetInt32(2);
                        versaoStr     = r.IsDBNull(3) ? "" : r.GetString(3).Split('\n')[0].Trim();
                    }
                }

                // EngineEdition: 2=Standard, 3=Enterprise/Developer/Eval, 4=Express
                bool isExpress    = engineEdition == 4;
                bool isEnterprise = engineEdition == 3; // inclui Developer e Evaluation

                // ── Backup compression default ──────────────────────────────
                bool compressionAtivada = false;
                try
                {
                    using var cmd2 = new SqlCommand(
                        "SELECT CAST(value_in_use AS INT) FROM sys.configurations WHERE name = 'backup compression default'",
                        conn) { CommandTimeout = 10 };
                    var r2 = cmd2.ExecuteScalar();
                    compressionAtivada = r2 != null && r2 != DBNull.Value && Convert.ToInt32(r2) == 1;
                }
                catch { /* Versão muito antiga ou permissão insuficiente — ignora */ }

                // ── Derivar capacidades ──────────────────────────────────────
                //
                // Express backup compression:
                //   < v16 (2022): NÃO suporta
                //   >= v16 (2022/2025): suporta
                // Standard/Enterprise: sempre suporta (desde 2008)
                bool supportsCompression = !isExpress || majorVersion >= 16;

                // REBUILD ONLINE: Enterprise em qualquer versão suportada.
                // 2025 Enterprise suporta ONLINE=ON para todos os tipos (inclusive LOB).
                bool supportsOnlineRebuild = isEnterprise;

                // DBCC paralelo: Enterprise 2016+ (MajorVersion 13+)
                bool supportsDbccParalelo = isEnterprise && majorVersion >= 13;

                // Intelligent Memory Management: Enterprise 2022+ (v16+)
                // SQL Server 2022+ gerencia max server memory dinamicamente.
                // Ajuste manual via ReservaMemoriaPercent deve ser ignorado neste modo.
                bool intelligentMemory = isEnterprise && majorVersion >= 16;

                // Limite de memória Express
                // 2014 Express: 1 GB
                // 2019+ Express: 1.4 GB (1434 MB)
                int limiteExpressMB = 0;
                if (isExpress)
                    limiteExpressMB = majorVersion >= 15 ? 1434 : 1024;

                // Timeout DBCC recomendado
                // Enterprise paralelo 2016+: 3h (maior throughput)
                // 2025 (qualquer edição): 4h (bases maiores são esperadas)
                // Padrão: 2h
                int timeoutDbcc = supportsDbccParalelo ? 10800 : 7200;
                if (majorVersion >= 17) timeoutDbcc = 14400;

                var caps = new SqlServerCapabilities
                {
                    MajorVersion              = majorVersion,
                    VersaoCompleta            = versaoStr,
                    Edicao                    = edicao,
                    EngineEdition             = engineEdition,
                    IsExpress                 = isExpress,
                    IsEnterprise              = isEnterprise,
                    SupportsBackupCompression = supportsCompression,
                    BackupCompressionAtivada  = compressionAtivada,
                    SupportsOnlineRebuild     = supportsOnlineRebuild,
                    SupportsDbccParalelo      = supportsDbccParalelo,
                    LimiteMemoriaExpressMB    = limiteExpressMB,
                    IntelligentMemory         = intelligentMemory,
                    TimeoutDbccSegundos       = timeoutDbcc,
                    DataVerificacao           = DateTime.Now,
                    // Próxima verificação: primeiro dia do mês seguinte
                    ProximaVerificacao        = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1)
                                                    .AddMonths(1),
                };

                Logger.Ok($"[Profile] Detectado: {versaoStr} | Edição: {edicao} | " +
                          $"Express={isExpress} Enterprise={isEnterprise} | " +
                          $"Compression={supportsCompression} OnlineRebuild={supportsOnlineRebuild} | " +
                          $"IntelligentMemory={intelligentMemory}");
                return caps;
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Profile] Falha ao detectar versão SQL: {ex.Message}");
                Logger.Warn("[Profile] Usando fallback conservador (2014 Express) — retentativa amanhã.");
                return SqlServerCapabilities.Fallback();
            }
        }
    }
}
