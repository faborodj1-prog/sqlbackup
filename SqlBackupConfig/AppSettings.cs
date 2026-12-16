namespace SqlBackupConfig
{
    public class AppSettings
    {
        public BackupSection Backup { get; set; } = new();
    }

    public class BackupSection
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
        public List<string> DiasIncremental { get; set; } = new() { "Segunda","Terça","Quarta","Quinta","Sexta","Sábado","Domingo" };
        public int          IntervalHoras   { get; set; } = 2;

        // Backup FULL
        public List<string> DiasFull { get; set; } = new() { "Terça", "Quinta" };
        public string       HoraFull { get; set; } = "01:00";
        public string?      JanelaFullInicio { get; set; } = null;
        public string?      JanelaFullFim    { get; set; } = null;

        // Dia lógico
        public string HoraInicioCiclo { get; set; } = "08:00";

        // Modo de manutenção: false = Tradicional (hora exata), true = Inteligente (verifica carga)
        public bool ManutencaoInteligente { get; set; } = false;

        // DBCC CHECKDB
        public string DiaSemanaDbcc { get; set; } = "Sábado";
        public string HoraDbcc      { get; set; } = "23:00";

        // Reorganização de Índices
        public string DiaSemanaIndices     { get; set; } = "Domingo";
        public string HoraIndices          { get; set; } = "02:00";
        public int    ThresholdFragmentacao { get; set; } = 20;  // % mínimo para agir
        public int    ThresholdRebuild      { get; set; } = 30;  // % para usar REBUILD

        // Retenção
        public int MaxDiasAnteriores { get; set; } = 10;
        public int MaxDiasZip        { get; set; } = 5;
        public int MaxQuebrasZip     { get; set; } = 5;
        public int MaxDiasRecente    { get; set; } = 7;
        public int MaxDiasBusca      { get; set; } = 10;
        public int MaxCopias         { get; set; } = 2;

        // Modo de execução: "Agendador" ou "Servico"
        public string ModoExecucao { get; set; } = "Agendador";
        public string TaskName     { get; set; } = "SqlBackup-Rotina";
        public string ServiceName  { get; set; } = "SqlBackupService";
        // Monitor via Telegram Bot
        public bool   TelegramAtivo  { get; set; } = false;
        public string TelegramToken  { get; set; } = "";
        public string TelegramChatId { get; set; } = "";

        // Monitor de XMLs (NF-e / NFC-e)
        public string XmlMonitorUrl             { get; set; } = "";
        public string XmlMonitorApiKey          { get; set; } = "";
        public bool   XmlSyncAtivo              { get; set; } = false;
        public int    XmlSyncIntervalMinutos    { get; set; } = 15;
        public string XmlSyncDataInicio         { get; set; } = "";   // "yyyy-MM-dd"; vazio = últimos 3 meses
        public int    XmlSyncLimitePorRodada    { get; set; } = 500;
        public int    XmlSyncRetencaoDias       { get; set; } = 15;

        // Monitor remoto legado (mantido para compatibilidade de configs antigas)
        public bool   MonitorAtivo   { get; set; } = false;
        public string MonitorUrl     { get; set; } = "";
        public string MonitorApiKey  { get; set; } = "";
        public string MonitorCliente { get; set; } = "";

        // ── Estratégia adaptativa de Recovery Model ──────────────────
        // Bancos < ThresholdSimpleGB  → SIMPLE + diferencial
        // Bancos >= ThresholdSimpleGB → FULL + backup de LOG
        // Use 0 para desativar a avaliação automática.
        public int ThresholdSimpleGB { get; set; } = 30;

        // Percentual de páginas modificadas que dispara FULL+LOG (alta escrita). Use 0 para desativar.
        public int ThresholdModificadoPercent { get; set; } = 60;

        // Shrink automático do log no dia do FULL (só modo SIMPLE)
        // Age se TamanhoLogGB > TamanhoDadosGB * ThresholdLogPercent / 100
        // Use 0 para desativar.
        public int ThresholdLogPercent { get; set; } = 30;

        // Controle de memória (Standard/Enterprise): RAM * X% = max server memory
        // Use 0 para desativar.
        public int ReservaMemoriaPercent { get; set; } = 50;
    }
}
