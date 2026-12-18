namespace SqlBackup
{
    public class BackupConfig
    {
        // Conexão
        public string DbName   { get; set; } = "food";
        public string Instance { get; set; } = @"localhost\sqlexpress";
        public int    Porta    { get; set; } = 1433;
        public string Usuario  { get; set; } = "";
        public string Senha    { get; set; } = "";

        // Pastas
        public string PastaBase { get; set; } = @"C:\Infototal\Backup";

        // Agendamento incremental
        // Mesmo motivo de DiasFull — lista vazia como default para evitar acúmulo no Bind()
        public List<string> DiasIncremental { get; set; } = new();
        public int          IntervalHoras   { get; set; } = 2;

        // Backup FULL — múltiplos dias + hora
        // NOTA: valor padrão DEVE ser lista vazia. Microsoft.Extensions.Configuration.Bind()
        // ACUMULA itens ao invés de substituir quando a lista tem valores default — isso
        // gerava duplicatas (ex: ["Terça","Quinta"] + ["Quarta"] = ["Terça","Quinta","Quarta"]).
        public List<string> DiasFull { get; set; } = new();
        public string       HoraFull { get; set; } = "01:00";

        // Janela segura para FULL de emergência (ex: cadeia de LOG quebrada sem FULL no msdb).
        // Se null ou vazio, usa HoraFull ± 2h como janela padrão.
        // Formato: "HH:mm". Exemplo: "00:00" a "06:00" = só permite FULL na madrugada.
        public string? JanelaFullInicio { get; set; } = null;
        public string? JanelaFullFim    { get; set; } = null;

        // DBCC CHECKDB
        public string DiaSemanaDbcc { get; set; } = "Sábado";
        public string HoraDbcc      { get; set; } = "23:00";

        // Reorganização de índices
        public string DiaSemanaIndices      { get; set; } = "Domingo";
        public string HoraIndices           { get; set; } = "02:00";
        public int    ThresholdFragmentacao { get; set; } = 20;
        public int    ThresholdRebuild      { get; set; } = 40;

        // ── Índices inteligentes — detecção de momento livre ─────────
        //
        // REORGANIZE: nunca bloqueia — roda sempre que houver fragmentação
        //   e conexões ativas ≤ MaxConexoesParaReorganize
        //
        // REBUILD: bloqueia tabela (Express/Standard) — só executa quando:
        //   conexões ativas ≤ MaxConexoesParaRebuild AND
        //   queries ativas  = 0                       AND
        //   CPU servidor    ≤ MaxCpuParaIndices %
        //
        // No Enterprise, REBUILD usa ONLINE=ON e ignora os limites de conexão.
        // Use 0 em MaxConexoesParaRebuild para exigir servidor completamente ocioso.
        public int MaxConexoesParaReorganize { get; set; } = 10;
        public int MaxConexoesParaRebuild    { get; set; } = 1;
        public int MaxCpuParaIndices         { get; set; } = 30;
        public int TentativasIndices         { get; set; } = 3;  // tenta até N vezes por execução aguardando janela livre

        // Modo de execução
        public string ModoExecucao { get; set; } = "Agendador";
        public string ServiceName  { get; set; } = "SqlBackupService";

        // Modo de manutenção: false = Tradicional (roda na hora exata), true = Inteligente (verifica carga)
        public bool ManutencaoInteligente { get; set; } = false;

        // ── Manutenção inteligente ───────────────────────────────────────
        //
        // Antes de iniciar DBCC ou reorganização de índices, o motor verifica
        // a carga do servidor. Se exceder os limites abaixo, adia para o próximo
        // slot incremental e tenta novamente. Após MaxHorasAguardarManutencao
        // horas de espera, executa mesmo assim com alerta.
        //
        // Use 0 nos limites para desativar a verificação de carga.
        public int LimiteConexoesManutencao   { get; set; } = 5;   // máx conexões ativas no banco
        public int LimiteCpuManutencao        { get; set; } = 50;  // máx CPU% do servidor
        public int MaxHorasAguardarManutencao { get; set; } = 24;  // horas antes de forçar execução

        // ── Início do Ciclo (v20) ────────────────────────────────────
        // O dia lógico agora é determinado por DiasFull + HoraFull.
        // HoraInicioCiclo foi mantido apenas para compatibilidade de
        // deserialização do appsettings.json antigo — NÃO é mais usado
        // pelo BackupEngine para calcular o dia lógico.
        // O HoraCorte foi substituído por lógica baseada no calendário de FULLs.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public string HoraInicioCiclo { get; set; } = ""; // obsoleto — mantido para compatibilidade

        // ══════════════════════════════════════════════════════════════
        // CHAVES DE FUNCIONALIDADE (Sim/Não) — todas ligadas por padrão.
        // O técnico escolhe o que cada servidor faz: ex. só XML, só manutenção,
        // manutenção + XML sem backup, etc. Também podem vir do painel remoto
        // (ConfigSync), exceto ConfigRemotaAtiva (sempre local).
        // DBCC e Índices continuam ligados/desligados pelo dia vazio
        // (DiaSemanaDbcc / DiaSemanaIndices) — mantido por compatibilidade.
        // ══════════════════════════════════════════════════════════════
        public bool BackupAtivo         { get; set; } = true;   // FULL / diferencial / LOG
        public bool CompactarCicloAtivo { get; set; } = true;   // fecha o ciclo anterior em ZIP
        public bool LimpezaZipAtiva     { get; set; } = true;   // apaga ZIPs além da retenção
        public bool VerificarBackupAtivo{ get; set; } = true;   // RESTORE VERIFYONLY após cada backup
        public bool VerificarEspacoAtivo{ get; set; } = true;   // aborta backup se faltar espaço em disco
        public bool ManutencaoAtiva     { get; set; } = true;   // mestre: DBCC + índices + shrink + memória
        public bool ShrinkLogAtivo      { get; set; } = true;   // encolhe log inflado (modo SIMPLE)
        public bool MemoriaAtiva        { get; set; } = true;   // ajusta max server memory
        public bool AlertasAtivo        { get; set; } = true;   // alertas de tamanho/escrita/disco/logs
        public bool ConfigRemotaAtiva   { get; set; } = true;   // aplica config vinda do monitor (ConfigSync)
        public bool AppConfigSyncAtivo  { get; set; } = true;   // sincroniza TOTAL_CONFIG com o monitor
        public bool AutoUpdateAtivo     { get; set; } = true;   // Worker baixa novas versões (1x/dia)

        // Retenção
        public int MaxDiasAnteriores { get; set; } = 10; // T-1..T-N busca ciclo anterior para compactar
        public int MaxDiasZip        { get; set; } = 5;  // ciclos normais (zip\) a manter
        public int MaxQuebrasZip     { get; set; } = 5;  // ciclos quebrados (zip\quebras\) a manter
        public int MaxDiasBusca      { get; set; } = 10; // dias atrás para buscar em caso de corrupção
        public int MaxCopias         { get; set; } = 2;  // cópias salvas em caso de corrupção

        // Task Scheduler
        public string TaskName { get; set; } = "SqlBackup-Rotina";

        // ── Estratégia adaptativa de Recovery Model ──────────────────
        //
        // O sistema avalia DUAS condições independentes para decidir a estratégia:
        //
        //   CONDIÇÃO 1 — Tamanho do banco:
        //     TamanhoDadosGB >= ThresholdSimpleGB → FULL + LOG
        //
        //   CONDIÇÃO 2 — Percentual de páginas modificadas (alta escrita):
        //     PercentualModificado >= ThresholdModificadoPercent → FULL + LOG
        //     (detecta bancos pequenos mas com muito volume de escrita)
        //
        //   Qualquer condição verdadeira → muda para FULL + LOG
        //   Ambas falsas → mantém SIMPLE + diferencial
        //
        // IMPORTANTE (v3): os thresholds abaixo NÃO causam mudança automática de
        // estratégia. Quando ultrapassados, o motor envia APENAS UM ALERTA via
        // Telegram e Monitor para que o administrador decida manualmente.
        // Para colocar um banco em FULL+LOG: ALTER DATABASE [banco] SET RECOVERY FULL
        // Use 0 para desativar o alerta por tamanho / por escrita.
        public int ThresholdSimpleGB { get; set; } = 30;

        // Percentual de páginas modificadas desde o último FULL que dispara
        // a mudança para estratégia FULL + LOG.
        // Padrão: 60% — se mais de 60% do banco mudou, diferencial é ineficiente.
        // Use 0 para desativar esta avaliação.
        public int ThresholdModificadoPercent { get; set; } = 60;

        // ── Shrink automático do log (modo SIMPLE) ───────────────────
        // Se TamanhoLogGB > TamanhoDadosGB * ThresholdLogPercent / 100
        //   → executa CHECKPOINT + SHRINKFILE no dia do FULL
        // Use 0 para desativar.
        public int ThresholdLogPercent { get; set; } = 30;

        // ── Controle de memória (Standard / Enterprise) ──────────────
        // max server memory = RAM total * ReservaMemoriaPercent / 100
        // Use 0 para desativar o ajuste automático.
        public int ReservaMemoriaPercent { get; set; } = 50;

        // ── Monitoramento de espaço em disco ─────────────────────────
        // Alerta quando espaço livre no disco da PastaBase cair abaixo deste GB.
        // Use 0 para desativar.
        public int AlertaEspacoLivreGB { get; set; } = 20;

        // ── Monitoramento de crescimento de LOGs (modo FULL) ─────────
        // Alerta quando o total de LOGs acumulados no ciclo ultrapassar este GB.
        // Importante: no modo FULL o log cresce indefinidamente até o próximo FULL.
        // Use 0 para desativar.
        public int AlertaLogsCicloGB { get; set; } = 10;

        // ── Tamanho mínimo do disco para iniciar backup (GB) ─────────
        // Aborta o backup se o espaço livre for menor que este valor.
        // Evita corrupção por disco cheio durante a gravação.
        // Use 0 para desativar.
        public int EspacoMinimoGB { get; set; } = 5;

        // ── Pastas derivadas ─────────────────────────────────────────
        public string PastaZip        => Path.Combine(PastaBase, "zip");
        public string PastaZipQuebras => Path.Combine(PastaBase, "zip", "quebras");
        public string PastaDestino    => Path.Combine(PastaBase, "backup_salvo");
        public string PastaLogs       => Path.Combine(PastaBase, "logs");

        // ── HoraCorte (obsoleto — mantido para não quebrar código existente) ──
        // A partir da v20 o BackupEngine usa CalcularDiaLogico() baseado
        // em DiasFull+HoraFull. Esta propriedade não é mais consultada
        // pelo motor, mas pode ser usada por código legado externo.
        [Obsolete("Use DiasFull + HoraFull. HoraCorte não é mais usado pelo BackupEngine (v20).")]
        public TimeSpan HoraCorte =>
            TimeSpan.TryParse(HoraFull, out var t) ? t : new TimeSpan(1, 0, 0);

        // ── Connection String — SQL Auth ─────────────────────────────
        public string ConnectionString
        {
            get
            {
                var servidor = Porta == 1433 ? Instance : $"{Instance},{Porta}";
                return $"Server={servidor};Database={DbName};" +
                       $"User Id={Usuario};Password={Senha};" +
                       $"TrustServerCertificate=True;Connection Timeout=30;";
            }
        }

        // Monitor via Telegram Bot
        public bool   TelegramAtivo   { get; set; } = true;
        public string TelegramToken   { get; set; } = "";   // Token do BotFather
        public string TelegramChatId  { get; set; } = "";   // chat_id do destinatário

        // Monitor de XMLs (NF-e / NFC-e)
        public string XmlMonitorUrl             { get; set; } = "";
        public string XmlMonitorApiKey          { get; set; } = "";
        public bool   XmlSyncAtivo              { get; set; } = true;
        public int    XmlSyncIntervalMinutos    { get; set; } = 15;
        public string XmlSyncDataInicio         { get; set; } = "";   // "yyyy-MM-dd"; vazio = últimos 3 meses
        public int    XmlSyncLimitePorRodada    { get; set; } = 500;  // máx XMLs capturados/enviados por rodada
        public int    XmlSyncRetencaoDias       { get; set; } = 15;   // dias que XMLs ficam no monitor

        // ── Compatibilidade: Monitor remoto antigo (mantido para não quebrar configs antigas) ──
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool   MonitorAtivo   { get; set; } = false;
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public string MonitorUrl     { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public string MonitorApiKey  { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public string MonitorCliente { get; set; } = "";

        // Computed: agrupa os campos para o MonitorClient (legado)
        public MonitorConfig Monitor => new()
        {
            Ativo   = MonitorAtivo,
            Url     = MonitorUrl,
            ApiKey  = MonitorApiKey,
            Cliente = MonitorCliente,
        };
    }
}