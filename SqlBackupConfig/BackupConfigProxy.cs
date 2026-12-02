namespace SqlBackupConfig
{
    /// <summary>
    /// Espelho do BackupConfig do motor de backup, usado pelo painel de teste
    /// para não criar dependência direta no SqlBackup.csproj.
    /// </summary>
    public class BackupConfigProxy
    {
        public string DbName              { get; set; } = "";
        public string Instance            { get; set; } = "";
        public int    Porta               { get; set; } = 1433;
        public string Usuario             { get; set; } = "";
        public string Senha               { get; set; } = "";
        public string PastaBase           { get; set; } = "";
        public List<string> DiasIncremental { get; set; } = new();
        public int    IntervalHoras       { get; set; } = 2;
        public List<string> DiasFull      { get; set; } = new();
        public string HoraFull            { get; set; } = "01:00";
        public string DiaSemanaDbcc       { get; set; } = "Sábado";
        public string HoraDbcc            { get; set; } = "23:00";
        public string HoraInicioCiclo { get; set; } = "08:00";
        public int    MaxDiasAnteriores    { get; set; } = 10;
        public int    MaxDiasZip          { get; set; } = 5;
        public int    MaxDiasRecente      { get; set; } = 7;
        public int    MaxDiasBusca        { get; set; } = 10;
        public int    MaxCopias           { get; set; } = 2;
        public string TaskName            { get; set; } = "SqlBackup-Rotina";
        public string DiaSemanaIndices     { get; set; } = "Domingo";
        public string HoraIndices          { get; set; } = "02:00";
        public int    ThresholdFragmentacao { get; set; } = 20;
        public int    ThresholdRebuild      { get; set; } = 30;
        public string ModoExecucao         { get; set; } = "Agendador";

        // Pastas derivadas
        public string PastaZip     => Path.Combine(PastaBase, "zip");
        public string PastaDestino => Path.Combine(PastaBase, "backup_salvo");
        public string PastaLogs    => Path.Combine(PastaBase, "logs");

        public TimeSpan HoraCorte =>
            TimeSpan.TryParse(HoraInicioCiclo, out var t) ? t : new TimeSpan(8, 0, 0);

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
    }
}
